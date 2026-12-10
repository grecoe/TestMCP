namespace TestMcp.Server.Tools;

public sealed record ServiceInfo(string ServiceId, string DisplayName, string Description);

public sealed record ServiceHealth(
    string ServiceId,
    string Status,
    int RequestCount,
    int FailedRequestCount,
    double P95LatencyMs);

public sealed record DeploymentInfo(
    string DeploymentId,
    string ServiceId,
    string Version,
    string Status,
    DateTimeOffset DeployedAtUtc);

public sealed record ServiceListResult(
    bool IsMock,
    DateTimeOffset DataAsOfUtc,
    IReadOnlyList<ServiceInfo> Services);

public sealed record HealthResult(
    bool IsMock,
    DateTimeOffset DataAsOfUtc,
    int WindowMinutes,
    ServiceHealth Health);

public sealed record DeploymentListResult(
    bool IsMock,
    DateTimeOffset DataAsOfUtc,
    string ServiceId,
    IReadOnlyList<DeploymentInfo> Deployments);
