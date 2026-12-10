using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace TestMcp.Server.Tests;

public sealed class McpHttpTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> factory;

    public McpHttpTests(WebApplicationFactory<Program> factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task McpClient_DiscoversAndCallsAllThreeToolsOverHttp()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var http = factory.CreateClient();
        await using var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "mcp"),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Equal(
            new[] { "get_recent_deployments", "get_service_health", "list_services" },
            tools.Select(tool => tool.Name).Order().ToArray());
        Assert.All(tools, tool =>
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
            Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.NotNull(tool.ProtocolTool.OutputSchema);
        });

        var services = await client.CallToolAsync("list_services", cancellationToken: timeout.Token);
        var serviceData = ReadSuccess(services);
        Assert.Equal(3, serviceData.GetProperty("services").GetArrayLength());

        var health = await client.CallToolAsync(
            "get_service_health",
            new Dictionary<string, object?> { ["serviceId"] = "catalog" },
            cancellationToken: timeout.Token);
        Assert.Equal("degraded", ReadSuccess(health).GetProperty("health").GetProperty("status").GetString());

        var deployments = await client.CallToolAsync(
            "get_recent_deployments",
            new Dictionary<string, object?> { ["serviceId"] = "payments", ["limit"] = 1 },
            cancellationToken: timeout.Token);
        Assert.Equal(1, ReadSuccess(deployments).GetProperty("deployments").GetArrayLength());

        var defaults = await client.CallToolAsync(
            "get_recent_deployments",
            new Dictionary<string, object?> { ["serviceId"] = "payments" },
            cancellationToken: timeout.Token);
        Assert.Equal(3, ReadSuccess(defaults).GetProperty("deployments").GetArrayLength());
    }

    [Theory]
    [InlineData("get_service_health", """{"serviceId":"unknown"}""")]
    [InlineData("get_service_health", """{"serviceId":""}""")]
    [InlineData("get_service_health", "{}")]
    [InlineData("get_service_health", """{"serviceId":42}""")]
    [InlineData("get_recent_deployments", """{"serviceId":"payments","limit":0}""")]
    [InlineData("get_recent_deployments", """{"serviceId":"payments","limit":21}""")]
    [InlineData("get_recent_deployments", """{"serviceId":"payments","limit":"invalid"}""")]
    public async Task McpClient_InvalidArgumentsReturnToolErrors(string toolName, string argumentsJson)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var http = factory.CreateClient();
        await using var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "mcp"),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var arguments = JsonSerializer.Deserialize<Dictionary<string, object?>>(argumentsJson)!;

        var result = await client.CallToolAsync(toolName, arguments, cancellationToken: timeout.Token);

        Assert.True(result.IsError);
        Assert.Contains(result.Content.OfType<TextContentBlock>(), block => !string.IsNullOrWhiteSpace(block.Text));
    }

    [Fact]
    public async Task HealthEndpoint_ReportsMockMode()
    {
        using var http = factory.CreateClient();
        using var response = await http.GetAsync("/healthz");

        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("mock", body.RootElement.GetProperty("dataSource").GetString());
    }

    [Fact]
    public async Task HostFiltering_RejectsUnexpectedHost()
    {
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/healthz");
        request.Headers.Host = "untrusted.example";

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task McpEndpoint_RejectsBrowserOrigin()
    {
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
        request.Headers.Add("Origin", "https://untrusted.example");
        request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static JsonElement ReadSuccess(CallToolResult result)
    {
        Assert.False(result.IsError ?? false);
        Assert.NotNull(result.StructuredContent);
        var data = JsonSerializer.SerializeToElement(result.StructuredContent);
        Assert.True(data.GetProperty("isMock").GetBoolean());
        Assert.Equal(
            DateTimeOffset.Parse("2026-12-01T12:00:00+00:00"),
            data.GetProperty("dataAsOfUtc").GetDateTimeOffset());
        return data;
    }
}
