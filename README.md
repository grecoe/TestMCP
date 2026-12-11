# TestMCP

A small, runnable C# Model Context Protocol (MCP) server for experimenting with
GitHub Copilot. It exposes three read-only tools over Streamable HTTP using the
official MCP C# SDK and ASP.NET Core on .NET 10.

**All tool data is synthetic.** No Azure, Kusto, SafeFly, or other backend is
contacted. Snapshots are fixed at **2026-12-01 12:00 UTC**, not current health.
The server has no authentication and is intended for trusted local development.

## Requirements

- A .NET **10 SDK**, not just the runtime. `global.json` selects an installed
  stable 10.0 feature band and does not roll forward to .NET 11.
- Access to NuGet.org, or your organization's approved mirror of the public
  packages. No private packages are required.
- Optional: GitHub Copilot CLI with workspace HTTP MCP configuration support.
  Running the server and tests does not require Copilot or an AI subscription.

No Docker, Kubernetes, Azure CLI, credentials, Node.js, or Kusto setup is needed
for local development.

## Run locally (without Docker)

In PowerShell, from the repository root:

```powershell
Set-Location C:\gitrepogrecoe\TestMCP
dotnet --version
dotnet restore TestMCP.slnx
dotnet build TestMCP.slnx --configuration Release --no-restore
dotnet test TestMCP.slnx --configuration Release --no-build
dotnet run --project src\TestMcp.Server --configuration Release --no-build --no-launch-profile
```

The last command stays running. The listener defaults to
`http://127.0.0.1:5180`; MCP is at `/mcp`. In another PowerShell terminal:

```powershell
Invoke-RestMethod http://127.0.0.1:5180/healthz
```

Expected fields: `status = ok`, `dataSource = mock`. This checks the process,
not any external service. Stop the server with **Ctrl+C**.

If a corporate proxy intercepts loopback requests, check directly with
`curl.exe --noproxy "*" http://127.0.0.1:5180/healthz`. In PowerShell 7,
`Invoke-RestMethod` also supports `-NoProxy`.

For iterative development, use this instead of the last run command:

```powershell
dotnet watch --project src\TestMcp.Server run --no-launch-profile
```

To select another loopback port:

```powershell
dotnet run --project src\TestMcp.Server --no-launch-profile -- --urls http://127.0.0.1:5181
```

Update the URL in `.mcp.json` as well. If a port is already in use, choose a
different port rather than stopping unrelated processes.

## Connect plain GitHub Copilot

The repository includes:

| File | Purpose |
| --- | --- |
| `AGENTS.md` | Contributor guidance, project boundaries, and check commands |
| `.github\copilot-instructions.md` | GitHub Copilot repository instructions |
| `.mcp.json` | Copilot CLI workspace connection to the local HTTP server |

These are plain Copilot files. There is no Agency plugin, agent workflow, or
remote automation dependency. `AGENTS.md` provides instructions; it does not
create a background agent.

1. Start the server with the local run command above.
2. Open another terminal in this repository and start `copilot`.
3. Trust the repository only after reviewing its instructions and `.mcp.json`.
   Supported Copilot CLI builds discover workspace `.mcp.json` after trust.
4. Run `/mcp` to inspect the `testmcp` connection. If the CLI was already open,
   use `/mcp reload` after starting the server or changing the configuration.
5. Try: **"Using testmcp, list the demo services, get catalog health, and show
   the latest two payments deployments. Explicitly label the results as mock."**

The HTTP configuration connects to an already-running process; it does **not**
start `dotnet run`. It allows only the three named tools. Review normal Copilot
tool approvals rather than enabling blanket auto-approval.

For an older CLI without workspace discovery, register the endpoint explicitly:

```powershell
copilot mcp add --transport http testmcp http://127.0.0.1:5180/mcp
```

That command changes user-level Copilot configuration; it is not run by this
project. Prefer workspace configuration when supported. VS Code uses its own
MCP settings format; `.mcp.json` here is specifically the Copilot CLI format,
not a claim that VS Code automatically discovers it.

## Tool reference

| Tool | Arguments | Behavior |
| --- | --- | --- |
| `list_services` | None | Returns `payments`, `catalog`, and `notifications` with display names and descriptions |
| `get_service_health` | Required `serviceId` string | Returns a synthetic 15-minute snapshot: health status, request count, failed request count, and p95 latency in milliseconds |
| `get_recent_deployments` | Required `serviceId`; optional integer `limit` (default 5, allowed 1..20) | Returns deployments for that service, newest first; fewer than `limit` may exist |

Service IDs are case-insensitive, ignore surrounding whitespace, and must be
nonblank and at most 64 characters before trimming. Discover supported IDs with
`list_services`. Blank, oversized, and unknown IDs and out-of-range limits
produce MCP tool errors (`isError: true`), not successful empty responses.
Missing required arguments and wrong JSON types are rejected by the SDK.
`notifications` is a valid service with no deployments, so its successful list
is empty.

Each tool advertises descriptions, input/output schemas, and read-only,
non-destructive, idempotent, closed-world annotations. Annotations describe
behavior; they are not an authorization boundary. Successful responses include
typed `structuredContent` and the SDK's text representation for compatibility.
JSON property names use camelCase. Every successful result contains `isMock`
and `dataAsOfUtc`.

Example arguments for `get_recent_deployments`:

```json
{ "serviceId": "payments", "limit": 1 }
```

Example structured response:

```json
{
  "isMock": true,
  "dataAsOfUtc": "2026-12-01T12:00:00+00:00",
  "serviceId": "payments",
  "deployments": [
    {
      "deploymentId": "dep-pay-003",
      "serviceId": "payments",
      "version": "1.2.0",
      "status": "succeeded",
      "deployedAtUtc": "2026-12-01T11:00:00+00:00"
    }
  ]
}
```

This is MCP, not a REST API with a route per tool. Clients use MCP discovery
and `tools/call` through `/mcp`; a browser GET to `/mcp` is not a functional test.
The server is stateless: there are no persistent sessions, unsolicited
notifications, sampling, resources, prompts, or legacy SSE endpoints.

## Code and real-data extension points

```text
src\TestMcp.Server\
  Program.cs             HTTP MCP registration, origin policy, health route
  appsettings.json       Loopback URL, host allowlist, log levels
  Tools\DemoTools.cs     Three tools, fixture data, validation, Kusto design comments
  Tools\ToolResults.cs   Typed response records
tests\TestMcp.Server.Tests\
  DemoToolsTests.cs      Filtering, ordering, bounds, errors, empty results
  McpHttpTests.cs        Official MCP client against the in-memory HTTP host
Dockerfile               Multi-stage Linux container build
Questions.md             Chosen defaults, alternatives, review decisions
```

`DemoTools.cs` contains detailed XML comments behind **each tool** explaining a
possible Kusto implementation, including illustrative parameterized KQL. Those
table and column names are hypothetical. Method/parameter `[Description]`
attributes are what the model sees; XML remarks are developer documentation.

`DemoTools` receives `ILogger<DemoTools>` through constructor injection. Each tool
method logs its start and completion at `Information`, including elapsed
milliseconds and a success flag, to the server console through ASP.NET Core's
default logging providers. Failed calls are timed too, without changing their
errors. Timing covers validation and result creation, not MCP serialization or
HTTP transport. Arguments, result payloads, and exception details are not logged
by these tool messages. SDK argument-binding failures occur before the method
runs and do not produce these messages.

For a real integration, replace fixture lookups with a small injected query
service and make the tool methods async. Add the Kusto client/identity packages
only when that integration is in scope. Use a configured cluster and database,
local developer identity during development, and AKS Workload Identity with
least-privilege data access when hosted. Bind query parameters instead of
interpolating arguments into KQL. Use fixed query templates, explicit time
windows, row/byte limits, timeouts, and cancellation.

Authenticate the MCP caller and authorize each requested service separately
from the backend identity. Sanitize provider errors and telemetry, return
explicit no-data states, and never fall back to demo data on a query failure.
Only label real results `isMock: false` after real data was actually obtained.
External records remain untrusted data even when retrieved by an approved tool.

## Tests and formatting

```powershell
dotnet test TestMCP.slnx --configuration Release
dotnet format TestMCP.slnx --verify-no-changes --no-restore
dotnet publish src\TestMcp.Server --configuration Release --no-restore --output .\src\TestMcp.Server\bin\publish
```

The tests cover the tool logic and exercise discovery, schemas, successful
calls, default arguments, and tool errors over the actual MCP HTTP transport in
an in-memory ASP.NET Core host. Host filtering, origin rejection, and the health
route are also covered. No live cloud queries or container deployment tests
are involved.

On a managed machine with a restricted NuGet source, supply your approved mirror
with `dotnet restore TestMCP.slnx --source <approved-feed-url>`. Avoid committing
machine-specific feed credentials or changing global NuGet configuration.

## Configuration and security boundaries

ASP.NET Core configuration supports normal environment and command-line
overrides. The defaults are intentionally local:

| Setting | Default | Use |
| --- | --- | --- |
| `Urls` / environment `URLS` / `--urls` | `http://127.0.0.1:5180` | Listening address; command-line configuration takes precedence |
| `AllowedHosts` | `localhost;127.0.0.1;[::1]` | HTTP Host header allowlist, not client authentication |
| `Logging:LogLevel:Default` | `Information` | Standard host and MCP logs |
| `Logging:LogLevel:Microsoft.AspNetCore` | `Warning` | Reduce routine HTTP log noise |

The server rejects **all** requests carrying an `Origin` header with HTTP 403:
browser-based cross-origin access is deliberately unsupported. It does not
enable CORS. An unexpected Host header receives HTTP 400. Neither check replaces
authentication, and native clients can choose these headers.

No API key, OAuth flow, TLS listener, rate limiter, or real-data connection is
implemented in this POC. Do not expose its unauthenticated endpoint to the
internet or untrusted networks. Avoid protocol trace logging with real data.

## Container and AKS readiness (packaging only)

`Dockerfile` builds the server with the .NET 10 SDK and copies only published
output into a Linux ASP.NET Core runtime image. It runs as the image's non-root
`APP_UID`, listens on **8080**, and starts with
`dotnet TestMcp.Server.dll`. Docker build paths use Linux syntax; local commands
above use Windows syntax.

The packaging command, for later use from the repository root, is:

```powershell
docker build --tag testmcp:poc .
```

**Container build/run and AKS deployment have not been tested or performed.**
The local workflow intentionally does not use Docker.

For a future AKS deployment, use this container contract:

- Route the internal Service target port to 8080 and preserve the `/mcp` path.
  Stateless requests do not need sticky sessions.
- Use `/healthz` for process readiness/liveness. Because the default host
  allowlist rejects pod-IP Host headers, configure the probe's HTTP `Host`
  header as `localhost`. This endpoint checks no real dependencies.
- Set `AllowedHosts` to the exact approved Service/ingress DNS names, retaining
  `localhost` for probes; never replace the allowlist with `*` for convenience.
- Keep the Service internal and restrict network access. Add and verify caller
  authentication/authorization and TLS termination before broader access or
  real data. A host allowlist alone is insufficient.
- Configure CPU/memory requests and limits, graceful termination, and a
  non-root security context. Pin approved base-image digests for a real release.
- Add Workload Identity and Kusto permissions only if implementing a real
  source. The current mock server needs neither credentials nor Azure roles.

No Kubernetes manifests, cluster changes, registry publishing, or deployment
automation are included. Those environment-specific choices remain separate
from this proof of concept.

## References

- [Official MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk)
- [SDK v2 getting started and HTTP hosting](https://csharp.sdk.modelcontextprotocol.io/v2/concepts/getting-started.html)
- [Pinned server SDK package](https://www.nuget.org/packages/ModelContextProtocol.AspNetCore/2.4.0)

The root `LICENSE` remains unchanged.
