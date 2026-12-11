using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using TestMcp.Server.Tools;

namespace TestMcp.Server.Tests;

public sealed class DemoToolsTests
{
    private readonly DemoTools tools = new(NullLogger<DemoTools>.Instance);

    [Fact]
    public void ListServices_ReturnsResolvableMockServices()
    {
        var result = tools.ListServices();

        Assert.True(result.IsMock);
        Assert.Equal(3, result.Services.Select(service => service.ServiceId).Distinct().Count());
        Assert.All(result.Services, service =>
        {
            var health = tools.GetServiceHealth(service.ServiceId);
            Assert.True(health.IsMock);
            Assert.Equal(result.DataAsOfUtc, health.DataAsOfUtc);
            Assert.Equal(service.ServiceId, health.Health.ServiceId);
        });
    }

    [Fact]
    public void GetServiceHealth_NormalizesIdAndPreservesDegradedSnapshot()
    {
        var result = tools.GetServiceHealth("  CATALOG  ");

        Assert.Equal("catalog", result.Health.ServiceId);
        Assert.Equal("degraded", result.Health.Status);
        Assert.True(result.Health.FailedRequestCount > 0);
        Assert.Equal(15, result.WindowMinutes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("unknown")]
    public void ServiceTools_RejectInvalidIds(string? serviceId)
    {
        Assert.Throws<McpException>(() => tools.GetServiceHealth(serviceId!));
        Assert.Throws<McpException>(() => tools.GetRecentDeployments(serviceId!));
    }

    [Fact]
    public void ServiceTools_RejectOversizedIds()
    {
        var serviceId = new string('a', 65);

        Assert.Throws<McpException>(() => tools.GetServiceHealth(serviceId));
        Assert.Throws<McpException>(() => tools.GetRecentDeployments(serviceId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(21)]
    [InlineData(int.MaxValue)]
    public void GetRecentDeployments_RejectsOutOfRangeLimits(int limit)
    {
        Assert.Throws<McpException>(() => tools.GetRecentDeployments("payments", limit));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(20, 3)]
    public void GetRecentDeployments_FiltersSortsAndBoundsResults(int limit, int expectedCount)
    {
        var result = tools.GetRecentDeployments(" PAYMENTS ", limit);

        Assert.True(result.IsMock);
        Assert.Equal(expectedCount, result.Deployments.Count);
        Assert.All(result.Deployments, item => Assert.Equal("payments", item.ServiceId));
        Assert.Equal(
            result.Deployments.OrderByDescending(item => item.DeployedAtUtc),
            result.Deployments);
        Assert.Equal("dep-pay-003", result.Deployments[0].DeploymentId);
    }

    [Fact]
    public void GetRecentDeployments_KnownServiceWithoutEventsReturnsEmptyMockResult()
    {
        var result = tools.GetRecentDeployments("notifications");

        Assert.True(result.IsMock);
        Assert.Equal("notifications", result.ServiceId);
        Assert.Empty(result.Deployments);
    }

    [Theory]
    [InlineData("list_services", true)]
    [InlineData("get_service_health", true)]
    [InlineData("get_recent_deployments", true)]
    [InlineData("get_service_health", false)]
    [InlineData("get_recent_deployments", false)]
    public void ToolCalls_LogStartAndElapsedTimeWithoutArgumentsOrPayloads(string toolName, bool succeeds)
    {
        var logger = new RecordingLogger();
        var loggedTools = new DemoTools(logger);
        var serviceId = succeeds ? "payments" : "private-test-value";
        Action invoke = toolName switch
        {
            "list_services" => () => loggedTools.ListServices(),
            "get_service_health" => () => loggedTools.GetServiceHealth(serviceId),
            "get_recent_deployments" => () => loggedTools.GetRecentDeployments(serviceId),
            _ => throw new ArgumentOutOfRangeException(nameof(toolName))
        };

        if (succeeds)
        {
            invoke();
        }
        else
        {
            Assert.Throws<McpException>(invoke);
        }

        Assert.Collection(logger.Entries,
            entry =>
            {
                Assert.Contains("started", entry.Message);
                Assert.Equal(new[] { "ToolName", "{OriginalFormat}" }, entry.Properties.Keys.Order(StringComparer.Ordinal).ToArray());
            },
            entry =>
            {
                Assert.Contains("finished", entry.Message);
                Assert.Equal(
                    new[] { "ElapsedMilliseconds", "Succeeded", "ToolName", "{OriginalFormat}" },
                    entry.Properties.Keys.Order(StringComparer.Ordinal).ToArray());
                Assert.Equal(succeeds, Assert.IsType<bool>(entry.Properties["Succeeded"]));
                var elapsed = Assert.IsType<double>(entry.Properties["ElapsedMilliseconds"]);
                Assert.True(double.IsFinite(elapsed) && elapsed >= 0);
            });
        Assert.All(logger.Entries, entry =>
        {
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.Equal(toolName, entry.Properties["ToolName"]);
            Assert.Null(entry.Exception);
            Assert.DoesNotContain(serviceId, entry.Message);
        });
    }

    private sealed class RecordingLogger : ILogger<DemoTools>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var properties = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(state);
            Entries.Add(new(logLevel, formatter(state, exception), exception, properties.ToDictionary()));
        }
    }

    private sealed record LogEntry(
        LogLevel Level, string Message, Exception? Exception, Dictionary<string, object?> Properties);
}
