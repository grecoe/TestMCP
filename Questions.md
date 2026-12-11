# Decisions and questions for review

Work proceeded autonomously using the recommendations below. These are reviewable
choices, not requests blocking the proof of concept. Nothing authorizes a commit,
push, deployment, or real-data access.

| Decision point | Chosen recommendation and reason | Other options |
| --- | --- | --- |
| Runtime | .NET 10 with installed stable feature-band roll-forward; it is an LTS baseline suitable for this small server. | .NET 11; pin one exact SDK patch if the team needs a stricter build environment. |
| Transport | Stateless Streamable HTTP at `/mcp`, usable by local Copilot and a container without changing tool code. | Stdio-only is simpler for process launching but not an AKS network endpoint; stateful HTTP adds session concerns not needed here. |
| SDK | Official `ModelContextProtocol.AspNetCore` 2.4.0, available on the approved feed used on this machine. | A newer stable patch after mirror availability and validation; avoid hand-writing MCP protocol plumbing. |
| Example domain | Three read-only tools: service catalog, health snapshot, recent deployments. Fixed synthetic records make behavior and tests deterministic. | Echo/math tools are smaller but less representative of a future Kusto-backed MCP. |
| Real sources | No Kusto SDK, credentials, or live calls. Detailed tool comments show parameterized-query extension points. | Implement a real adapter later against an agreed schema and caller-authorization policy. |
| AI setup | Root `AGENTS.md`, `.github\copilot-instructions.md`, and CLI workspace `.mcp.json`. No Agency setup or custom specialist agents. | Add VS Code-specific MCP configuration later if that client is needed; user-level CLI registration is documented as an alternative. |
| Local process | Start the HTTP host explicitly with `dotnet run`; Copilot connects to it. | A stdio transport could let Copilot own process startup, but adds another transport path. |
| Local safety | Loopback listener, known Host headers, no CORS, reject requests carrying Origin. No authentication in the mock-only POC. | Add OAuth and browser-origin support when the audience and hosting identity provider are known; never expose this demo publicly as-is. |
| Tool contract | Normalize service IDs, reject unknown IDs and invalid limits, label every successful result as mock, and use fixed UTC timestamps. | Real observation times and explicit no-data states belong in the future real-source implementation. |
| Tests | xUnit plus in-memory ASP.NET Core tests using the official MCP client. | MSTest/NUnit are viable but add no benefit to this standalone POC; no cluster-dependent tests. |
| Tool logging | Constructor-injected `ILogger<DemoTools>` with Information-level start and completion messages. Use a monotonic timer for validation/result creation and record the outcome even on failure without arguments, payloads, or exception details. | HTTP-level timing includes transport/serialization but does not isolate tool work; external telemetry infrastructure is unnecessary for this POC. |
| Container scope | Non-root multi-stage Dockerfile on port 8080; document AKS requirements without building/deploying a container. | Add environment-specific Kubernetes manifests or Helm only when a target cluster, identity, and exposure policy are agreed. |
| Repository workflow | Leave all work uncommitted and unpushed. Preserve the existing license. | Commit/push only after explicit user instruction. |

## Open before any shared or real-data deployment

- Which caller identity provider and per-service authorization policy should apply?
  Recommendation: decide these before exposing the endpoint beyond trusted local use.
- Which Kusto cluster, database, schema, retention window, and data classification
  are appropriate? Recommendation: use fixed read-only queries with managed identity;
  never accept arbitrary queries from tool callers.
- Which internal DNS names, ingress/TLS policy, resource limits, and image registry
  should the AKS workload use? Recommendation: supply those in a separate,
  environment-owned deployment change.

## Review outcome

Two rubber-duck review passes found no critical, high, or substantive medium
issues. A first-pass question about the Dockerfile's `URLS` environment override
was resolved by running the published DLL locally with a different loopback
port and confirming that it honored the override. No container was needed.

Release build, all 26 tests, formatting verification, and local publish passed.
The documented non-Docker startup command also served `/healthz` and completed an
MCP initialization handshake. Docker build/run and AKS deployment remain untested
by design. No commits or pushes were made.
