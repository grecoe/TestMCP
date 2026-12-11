using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace TestMcp.Server.Tools;

/// <summary>Read-only MCP tools backed exclusively by deterministic synthetic data.</summary>
/// <remarks>
/// Each tool's Description is published to MCP clients; XML remarks explain the future
/// implementation to developers. These methods intentionally perform no network calls.
/// A real adapter should be injected here, use async I/O and a CancellationToken, and
/// retain the explicit response contracts rather than returning raw provider records.
/// </remarks>
[McpServerToolType]
public sealed class DemoTools(ILogger<DemoTools> logger)
{
    private static readonly DateTimeOffset DataAsOfUtc = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly ServiceInfo[] Services =
    [
        new("payments", "Payments API", "Demo payment processing"),
        new("catalog", "Product Catalog", "Demo product lookup"),
        new("notifications", "Notifications Worker", "Demo notification delivery")
    ];

    private static readonly ServiceHealth[] Health =
    [
        new("payments", "healthy", 1200, 2, 145),
        new("catalog", "degraded", 800, 40, 420),
        new("notifications", "healthy", 450, 0, 95)
    ];

    private static readonly DeploymentInfo[] Deployments =
    [
        new("dep-pay-003", "payments", "1.2.0", "succeeded", DataAsOfUtc.AddHours(-1)),
        new("dep-pay-002", "payments", "1.1.0", "failed", DataAsOfUtc.AddHours(-3)),
        new("dep-pay-001", "payments", "1.0.0", "succeeded", DataAsOfUtc.AddDays(-1)),
        new("dep-cat-001", "catalog", "2.0.0", "succeeded", DataAsOfUtc.AddHours(-2))
    ];

    /// <summary>Lists the small synthetic service catalog.</summary>
    /// <remarks>
    /// A real implementation could query a curated ServiceCatalog table in Kusto:
    /// <code>
    /// ServiceCatalog
    /// | where Timestamp &gt; ago(1d)
    /// | summarize arg_max(Timestamp, DisplayName, Description) by ServiceId
    /// | project ServiceId, DisplayName, Description
    /// | take 100
    /// </code>
    /// Use a configured cluster/database, a reused query client, managed identity in AKS,
    /// and database-viewer permissions. Authorize the caller's service scope before querying;
    /// a backend managed identity is not authorization for the end user. Add bounded paging
    /// if the catalog grows, and project only approved fields. Never accept a cluster URL,
    /// database name, or arbitrary query text from the model. These illustrative table
    /// and column names are hypothetical, not a claim about an existing data source.
    /// </remarks>
    [McpServerTool(Name = "list_services", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("List the three synthetic demo services and their IDs. Mock data only; no live source is queried. Use an ID with the health or deployment tools.")]
    public ServiceListResult ListServices() =>
        ExecuteTool("list_services", () => new ServiceListResult(true, DataAsOfUtc, [.. Services]));

    /// <summary>Returns a synthetic 15-minute health snapshot for one known service.</summary>
    /// <remarks>
    /// Replace the fixture lookup with a fixed, parameterized Kusto query, for example:
    /// <code>
    /// declare query_parameters(serviceId:string);
    /// ServiceRequests
    /// | where Timestamp &gt; ago(15m)
    /// | where ServiceId == serviceId
    /// | summarize RequestCount=count(), FailedRequestCount=countif(Success == false),
    ///     P95LatencyMs=percentile(DurationMs, 95)
    /// </code>
    /// Bind serviceId through ClientRequestProperties.SetParameter instead of string
    /// interpolation. Validate the ID and authorize its scope first. Apply server-side
    /// timeouts, result-size limits, and cancellation; derive health using an agreed
    /// policy rather than an LLM guess. Map no samples to an explicit no-data status,
    /// not healthy. Use the actual observation time, set IsMock=false only for real
    /// data, and report provider failure as an error without leaking raw exceptions.
    /// A provider outage must never silently return these fixtures.
    /// </remarks>
    [McpServerTool(Name = "get_service_health", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Get a synthetic health snapshot over a fixed 15-minute window for a demo service. Mock data only; not current operational health. Unknown or blank IDs are errors.")]
    public HealthResult GetServiceHealth(
        [Description("Service ID from list_services, such as payments. Case-insensitive; surrounding whitespace is ignored.")]
        string serviceId) => ExecuteTool("get_service_health", () =>
    {
        var service = FindService(serviceId);
        var health = Health.Single(item => item.ServiceId == service.ServiceId);
        return new HealthResult(true, DataAsOfUtc, 15, health);
    });

    /// <summary>Returns a bounded, newest-first list of synthetic deployments for one service.</summary>
    /// <remarks>
    /// A future query might read a DeploymentEvents table rather than a real-time API:
    /// <code>
    /// declare query_parameters(serviceId:string, resultLimit:long);
    /// DeploymentEvents
    /// | where Timestamp &gt; ago(7d)
    /// | where ServiceId == serviceId
    /// | top resultLimit by Timestamp desc
    /// | project DeploymentId, ServiceId, Version, Status, Timestamp
    /// </code>
    /// Bind both parameters through the Kusto SDK, retain the 1..20 limit in code, and
    /// enforce caller authorization and a fixed maximum lookback before issuing I/O.
    /// Request only approved columns; do not return deployment payloads, secrets, or
    /// raw logs. Pass the MCP cancellation token through async query execution, and
    /// bound query time and bytes returned. Preserve an empty list for a known service
    /// with no events, distinguish it from provider failure, and use stable IDs for paging
    /// if paging is later needed. No Kusto package or credentials are needed for this POC.
    /// </remarks>
    [McpServerTool(Name = "get_recent_deployments", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Get synthetic deployments for a demo service, newest first. limit defaults to 5 and must be 1..20. A known service may have no deployments. Mock data only; timestamps are fixed, not relative to now.")]
    public DeploymentListResult GetRecentDeployments(
        [Description("Service ID from list_services. Case-insensitive; surrounding whitespace is ignored.")]
        string serviceId,
        [Description("Maximum deployments to return, from 1 through 20 inclusive; defaults to 5.")]
        int limit = 5) => ExecuteTool("get_recent_deployments", () =>
    {
        var service = FindService(serviceId);
        if (limit is < 1 or > 20)
        {
            throw new McpException("limit must be between 1 and 20 inclusive.");
        }

        var deployments = Deployments
            .Where(item => item.ServiceId == service.ServiceId)
            .OrderByDescending(item => item.DeployedAtUtc)
            .Take(limit)
            .ToArray();

        return new DeploymentListResult(true, DataAsOfUtc, service.ServiceId, deployments);
    });

    private T ExecuteTool<T>(string toolName, Func<T> action)
    {
        logger.LogInformation("Mock tool {ToolName} started", toolName);
        var started = Stopwatch.GetTimestamp();
        var succeeded = false;
        try
        {
            var result = action();
            succeeded = true;
            return result;
        }
        finally
        {
            var elapsedMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            logger.LogInformation(
                "Mock tool {ToolName} finished in {ElapsedMilliseconds} ms. Succeeded: {Succeeded}",
                toolName, elapsedMilliseconds, succeeded);
        }
    }

    private static ServiceInfo FindService(string serviceId)
    {
        if (string.IsNullOrWhiteSpace(serviceId) || serviceId.Length > 64)
        {
            throw new McpException("serviceId must be a nonblank demo service ID of at most 64 characters.");
        }

        return Services.FirstOrDefault(item =>
            string.Equals(item.ServiceId, serviceId.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException("Unknown serviceId. Call list_services for supported demo IDs.");
    }
}
