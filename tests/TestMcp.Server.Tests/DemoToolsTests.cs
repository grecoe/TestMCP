using ModelContextProtocol;
using TestMcp.Server.Tools;

namespace TestMcp.Server.Tests;

public sealed class DemoToolsTests
{
    [Fact]
    public void ListServices_ReturnsResolvableMockServices()
    {
        var result = DemoTools.ListServices();

        Assert.True(result.IsMock);
        Assert.Equal(3, result.Services.Select(service => service.ServiceId).Distinct().Count());
        Assert.All(result.Services, service =>
        {
            var health = DemoTools.GetServiceHealth(service.ServiceId);
            Assert.True(health.IsMock);
            Assert.Equal(result.DataAsOfUtc, health.DataAsOfUtc);
            Assert.Equal(service.ServiceId, health.Health.ServiceId);
        });
    }

    [Fact]
    public void GetServiceHealth_NormalizesIdAndPreservesDegradedSnapshot()
    {
        var result = DemoTools.GetServiceHealth("  CATALOG  ");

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
        Assert.Throws<McpException>(() => DemoTools.GetServiceHealth(serviceId!));
        Assert.Throws<McpException>(() => DemoTools.GetRecentDeployments(serviceId!));
    }

    [Fact]
    public void ServiceTools_RejectOversizedIds()
    {
        var serviceId = new string('a', 65);

        Assert.Throws<McpException>(() => DemoTools.GetServiceHealth(serviceId));
        Assert.Throws<McpException>(() => DemoTools.GetRecentDeployments(serviceId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(21)]
    [InlineData(int.MaxValue)]
    public void GetRecentDeployments_RejectsOutOfRangeLimits(int limit)
    {
        Assert.Throws<McpException>(() => DemoTools.GetRecentDeployments("payments", limit));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(20, 3)]
    public void GetRecentDeployments_FiltersSortsAndBoundsResults(int limit, int expectedCount)
    {
        var result = DemoTools.GetRecentDeployments(" PAYMENTS ", limit);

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
        var result = DemoTools.GetRecentDeployments("notifications");

        Assert.True(result.IsMock);
        Assert.Equal("notifications", result.ServiceId);
        Assert.Empty(result.Deployments);
    }
}
