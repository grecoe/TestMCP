<!-- safefly-copilot: manual:mcp-authorization-guide v1 -->
<!-- safefly-copilot-run-id: 6d6bca6a-0f25-4791-8ee0-f13106b7fff0 -->

<!-- safefly-copilot: manual:mcp-authorization-guide v1 -->
<!-- safefly-copilot-run-id: 1bda6c27-8612-4880-a039-9c0a253a0126 -->

# Authentication and authorization for an Azure-hosted MCP server

An MCP server must answer two separate questions: **who is calling**, and **what
that caller may do**. Access to the underlying database is a third, separate
permission boundary. A user can be authorized to invoke a tool without ever
receiving database credentials or database roles.

This guide describes a tenant-neutral design using public Azure and .NET
capabilities. It is not a deployment manifest or a claim that an existing tenant
has particular role assignments. Examples use placeholders, not real identities.

## 1. The identities and permission boundaries

| Identity or object | Purpose | Where permission is configured |
| --- | --- | --- |
| MCP client application | A desktop client, CLI, or agent that requests access tokens | Entra app registration, API permissions, consent, and redirect URIs |
| Human caller | The person using the client | Delegated API permissions plus application-specific access rules |
| Automated caller | An application calling without a signed-in user | API application permissions/app roles, or an explicitly implemented application allowlist |
| MCP resource application | Identifies the protected MCP API and its token audience | API app registration, exposed scopes, app roles, and server token-validation settings |
| Backend workload identity | Authenticates the process that actually accesses storage | Managed identity or federated workload identity, plus database data-plane grants |

An **app registration** describes an application. A **service principal** is its
tenant-local identity, visible under Enterprise applications. A managed identity
also has a service principal, with credentials managed by Azure.

These are not interchangeable identifiers:

- **Application/client ID:** identifies the application; also used when selecting
  a user-assigned managed identity.
- **Object/principal ID:** identifies a particular service principal in a tenant;
  use this identity's principal ID for database role assignments.
- **Tenant ID:** identifies the directory issuing the token.

A service principal calling the MCP API and the service principal used by the
backend to reach the database can, and usually should, be different identities.

## 2. How an HTTP MCP request is authenticated

1. The client discovers the MCP resource's authorization metadata.
2. The client obtains an **access token intended for the MCP resource** from
   Microsoft Entra ID. For an interactive public client, use authorization code
   flow with PKCE and a supported redirect URI.
3. The client sends `Authorization: Bearer <access-token>` over HTTPS.
4. Authentication middleware validates the signature using the issuer's published
   signing keys, issuer, intended audience, and token lifetime.
5. Authorization policies check tenant admission, delegated scopes or application
   permissions, and any application-specific restrictions.
6. The tool checks permission for the requested operation and target resource
   before performing work.

Decoding a JWT is not validation. Do not accept an ID token, a token for an
unrelated API, or an unsigned/unvalidated collection of claims.

An absent or invalid token normally produces HTTP `401`. A valid identity with
insufficient permissions normally produces `403`. Tool and backend protocols may
also return structured authorization errors; transport success is not proof that
the operation was permitted.

### OAuth discovery is guidance, not an access grant

A protected HTTP MCP server publishes OAuth Protected Resource Metadata and
advertises its authorization server. A `401` challenge can point clients to the
metadata.

In the examples below, `<mcp-api-client-id>` is the **Application (client) ID**
shown in the Microsoft Entra admin center under **Entra ID > App registrations >
your MCP API registration > Overview**. Copy that value from the destination
tenant's API registration, not the MCP client's registration or an Enterprise
application's Object ID. If the API registration does not exist yet, create it
as described in section 7.1; Entra assigns the client ID when it is created.

```http
WWW-Authenticate: Bearer resource_metadata="https://mcp.example.com/.well-known/oauth-protected-resource", scope="api://<mcp-api-client-id>/mcp.access"
```

An illustrative metadata document is:

```json
{
  "resource": "https://mcp.example.com/mcp",
  "authorization_servers": [
    "https://login.microsoftonline.com/<tenant-id>/v2.0"
  ],
  "bearer_methods_supported": ["header"],
  "scopes_supported": ["api://<mcp-api-client-id>/mcp.access"]
}
```

The metadata may be anonymous; the MCP operations remain protected. Use the
externally reachable HTTPS resource URL, including any reverse-proxy path.
Publishing a scope does not enforce it: the server must check permissions.

This flow concerns HTTP MCP. A local stdio server normally inherits the launching
process's operating-system access and obtains downstream credentials separately;
it does not automatically implement the HTTP OAuth flow.

## 3. A public .NET alternative to private authentication middleware

Use the public **Microsoft.Identity.Web** library with ASP.NET Core bearer
authentication. It builds on standard JWT validation and provides helpers for
delegated scopes, application permissions, and downstream token acquisition.
Using `JwtBearer` directly is another option, but the team then owns more of the
Entra-specific configuration and authorization integration.

The basic registration shape is:

```csharp
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Identity.Web;

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApi(
        builder.Configuration.GetSection("AzureAd"));

builder.Services.AddAuthorization();

// After building the application:
app.UseAuthentication();
app.UseAuthorization();
```

A single-tenant configuration starts with:

```json
{
  "AzureAd": {
    "Instance": "https://login.microsoftonline.com/",
    "TenantId": "<tenant-id>",
    "ClientId": "<mcp-api-client-id>"
  }
}
```

**This is authentication wiring, not a complete authorization implementation.**
Protect the mapped MCP endpoint with a named ASP.NET Core authorization policy
that checks the required scopes or application permissions. Apply additional
tool/resource authorization at execution time. Controller-only attributes do not
automatically protect MCP tool methods.

Microsoft.Identity.Web documents `RequiredScope` and
`RequiredScopeOrAppPermission` for controller actions, and policy requirements
for other endpoints. Use the mechanism appropriate to the MCP SDK's HTTP endpoint
and tool-dispatch integration.

Keeping token validation and policies in standard middleware avoids implementing
signature validation, signing-key rotation, or OAuth token handling yourself.
Inbound API validation alone does not require the API to have a client secret.
A confidential client performing downstream token acquisition needs its own
supported credential configuration.

## 4. Who is allowed in?

Authentication alone usually means "a valid token for this API," not "a member
of this particular team" or "an administrator."

Make admission and operation rules explicit:

| Check | What it establishes |
| --- | --- |
| Trusted issuer and tenant | The token came from a directory the service accepts |
| Correct audience | The token was issued for this API |
| Delegated scope | The client has a consented permission to act for the user |
| Application permission/app role | An automated caller has an assigned API permission |
| Optional client allowlist | The calling application is an approved client, where this is required |
| Business authorization | This caller may perform this operation on this particular resource |

For delegated access, validate the required value in the space-separated `scp`
claim. For application access, validate the required `roles` value using a
deliberately configured app-only policy. Define application-only roles with
`allowedMemberTypes: ["Application"]`. Do not infer identity type merely because
a `roles` claim exists; user tokens can also contain roles.

If policy needs explicit app-only identification, configure the optional
**Access** token claim `idtyp` on the **resource API's** registration under
**Token configuration**. Its `app` value identifies app-only tokens. Require the
necessary permissions as well; token type is not an access grant, and a missing
claim is not proof that the caller is a human.

If using an application allowlist instead of Entra app roles, implement and
maintain that check explicitly. Bind registrations to the validated tenant and
application/service-principal identity, permitted operations, enabled status, and
any expiry. A database record describing an application's permitted operations is
an **application authorization record**, not a database role assignment.

An Entra tenant match does not establish employment, group membership, or resource
ownership. Guest accounts and cross-tenant access policies also affect who can
obtain tokens. Enterprise application assignment requirements and consent govern
token acquisition; API authorization still governs what an issued token can do.

`api://<resource-client-id>/.default` requests the statically configured and
consented permissions for that resource. It is not an administrator permission,
does not grant every permission automatically, and is not the literal scope
value to look for in `scp`.

## 5. Is the caller passed through, or does the server use its own identity?

Both patterns exist, and they can coexist at different hops.

### Pattern A: Preserve caller authorization through a backend API

```text
User -> MCP client -> MCP API -> backend API -> database
          token A       |          |              ^
                        |          |              |
                 validates A   authorizes user    |
                               uses workload token B
```

The backend authorizes the user's requested operation, then connects to storage
using **its own workload identity**. The user token is not automatically sent to
the database. The database sees the backend identity, while the application's
audit record preserves the initiating caller and authorization decision.

There are two important API-hop cases:

- **One logical API resource exposed through multiple adapters:** an adapter may
  validate and forward the same token inside a deliberately shared API security
  boundary. This couples the adapters' audiences and trust. It is not a general
  recipe for forwarding tokens between separately protected services.
- **Separate MCP and backend API resources:** the MCP token targets the MCP API.
  To call a downstream API for the user, acquire a different token for that
  backend using the **on-behalf-of (OBO)** flow, with the required delegated
  permissions and consent. The backend validates its own audience.

For a new MCP integration with a separate downstream API, use the second design.
The MCP specification requires tokens explicitly issued for the MCP server and
forbids accepting unrelated downstream tokens as a passthrough shortcut.
Do not disable audience validation or broadly add downstream audiences to make a
forwarded token work.

An app-only caller has no user to delegate. If the MCP service calls a separate
backend using its own application identity, the backend sees that service
identity, not the original application caller. Authorize the original caller
before the hop, and preserve its identity only through an explicitly trusted
audit/delegation mechanism. A caller-supplied identity header is not proof.

### Pattern B: The MCP server accesses storage directly

```text
User or app -> MCP API -> database
                 |           ^
          authorizes caller  |
          uses workload token B
```

Here the **MCP server's** managed identity needs database access. There is no
backend API to enforce business authorization, so the MCP server must own it.
This includes reporting tools that query analytics storage under a service
identity: a reviewed query catalog limits queries, but does not establish which
callers may read which data.

### Pattern C: Storage enforces the end user's identity

This is possible only when the database supports the relevant Entra
authentication/delegation model and the application deliberately implements it.
The database must receive a storage-targeted token and have appropriate grants
for that identity. An MCP access token cannot simply be reused as a database
token. This is a different design, not an automatic consequence of forwarding
user identity to a backend API.

**Practical answer:** grant database access to the workload that opens the
database connection. If that is the backend API, grant the backend identity. If
it is the MCP server, grant the MCP identity. Do not grant the MCP identity
database access merely because it fronts an API that uses a database.

## 6. How the workload receives database permissions

Creating an app registration or managed identity does not grant data access.
A deployment administrator or deployment identity with the appropriate
role-assignment permissions makes the grant. The application should not need
permission to grant itself additional access.

For **Azure Cosmos DB for NoSQL**, use Cosmos DB's native data-plane RBAC:

1. Select the workload's managed identity or service principal.
2. Resolve its **principal/object ID** in the database account's tenant.
3. Select a built-in data role or a custom role containing only required data
   actions.
4. Assign the role at the narrowest supported account, database, or container
   scope that covers the workload.
5. Configure the SDK to acquire a Cosmos-targeted token using that workload
   identity.

For example, these are illustrative PowerShell commands for an authorized
administrator, not commands this guide has executed:

```powershell
az cosmosdb sql role definition list `
    --resource-group "<resource-group>" `
    --account-name "<cosmos-account>"

az cosmosdb sql role assignment create `
    --resource-group "<resource-group>" `
    --account-name "<cosmos-account>" `
    --role-definition-id "<selected-data-role-definition-id>" `
    --principal-id "<database-client-workload-principal-id>" `
    --scope "/dbs/<database-name>/colls/<container-name>"
```

**Cosmos DB Built-in Data Reader** supports read-only access;
**Cosmos DB Built-in Data Contributor** permits broader data operations. Review
the actual role definition before assignment. Azure subscription/resource
**Contributor** is a management-plane role and does not by itself grant Cosmos
DB NoSQL item read/write access. Other database products have different grants;
do not apply Cosmos commands to Azure SQL or another engine.

Conversely, a Cosmos data-plane role does not grant management-plane operations
such as creating databases or containers. Provision those resources separately.
SDK calls such as `CreateDatabaseIfNotExistsAsync` or
`CreateContainerIfNotExistsAsync` are not a substitute and can fail under
Entra data-plane authentication even when item reads and writes are authorized.

For an AKS workload, configure Microsoft Entra Workload ID: enable the cluster's
OIDC issuer and workload identity, create a managed identity, and federate the
exact issuer and Kubernetes service-account subject with audience
`api://AzureADTokenExchange`. Annotate the service account with the identity's
client ID, label the pod `azure.workload.identity/use: "true"`, and run it under
that service account. Use `WorkloadIdentityCredential` or an appropriately
configured `DefaultAzureCredential` in the SDK.

Federation lets the pod **authenticate as the identity**; the separate database
role assignment determines what that identity can do. App Service and other Azure
hosts have their own managed-identity setup rather than Kubernetes federation.
During local development, a developer credential is a different identity and
needs its own authorized access; the deployed workload's grants do not transfer.

Database RBAC normally limits the service's data access, not each user's business
resources. Enforce per-user/per-customer restrictions before queries and writes.
Do not trust an unrestricted caller-supplied customer or resource filter.

## 7. Reproduce the design in another Azure tenant

For an independent deployment in another tenant, create identities and grants in
that tenant. Do not copy application IDs, principal IDs, tenant IDs, endpoints,
or role assignments from another deployment.

1. **Register the MCP API.** Start single-tenant unless cross-tenant access is
   required. Define its resource identifier, delegated scope such as
   `mcp.access`, and separate application-only roles for supported automation.
2. **Register/configure the MCP client.** Configure its supported redirect URI
   and public/confidential client type. Add delegated API permissions and obtain
   consent under the tenant's policy. Public clients must not embed a secret.
   Verify client support for Entra and preregistered client IDs; metadata
   discovery does not automatically register or authorize a client.
3. **Configure automation separately.** Assign the required application role to
   the calling service principal, or provision the application's explicit
   allowlist registration. For app-only token acquisition, request that API's
   `/.default` scope. Prefer managed identity or federation where supported.
4. **Configure token validation.** Set the new tenant authority, MCP resource
   client ID/audience, and expected token version. Use the validation library's
   supported audience handling for that token version. Do not assume the `aud`
   claim is identical to the scope URI string.
5. **Configure authorization.** Enforce the accepted scope/app role at the MCP
   endpoint and operation/resource permissions inside tools or the backend.
   Fail closed for missing required policy configuration.
6. **Configure the backend hop, if present.** Register a separate backend API and
   OBO permissions/credentials when preserving delegated user access across
   separate resources. For app-only service access, explicitly define the
   service's permissions and original-caller authorization boundary.
7. **Provision the storage workload identity.** Attach it to the process that
   actually accesses storage. Add the separate database data-plane grants and
   configure network reachability, private DNS, and firewall rules.
8. **Publish discovery and verify the full path.** Ensure public metadata,
   challenges, requested permissions, resource URLs, and enforced policies
   agree. Test with the actual MCP client, including reverse-proxy routing.

Making one API serve multiple customer tenants is a separate choice from
redeploying into a different tenant. It requires a multitenant registration,
tenant-appropriate consent/service principals, validated tenant-specific issuers,
explicit tenant admission, and data isolation keyed by trusted identity. Using
`common` as an authority does not itself implement those controls.

### 7.1 Set up the API and interactive client

Use the Microsoft Entra admin center in the destination tenant:

1. Under **App registrations**, create the MCP API registration with
   **Accounts in this organizational directory only**. Record its application
   ID and directory ID. Its local Enterprise application supplies a different
   ID: the API service principal's object ID.
2. Under **Expose an API**, set an Application ID URI such as
   `api://<mcp-api-client-id>`. Add and enable a delegated scope named
   `mcp.access`, with appropriate consent descriptions. Choose who may consent
   according to the tenant's policy.
3. If standardizing on v2 access tokens, set the API manifest's
   `api.requestedAccessTokenVersion` to `2`. Merely using the `/v2.0` token
   endpoint does not force the resource to issue v2 access tokens.
4. Under **App roles**, create an enabled role with value `Mcp.Read`,
   **Allowed member types: Applications**, and a description of its permitted
   operations. Create a separate `Mcp.Write` role only if app-only writes are
   required. Record each role's GUID as well as its value.
5. Register the interactive client, or use the client registration supported
   by the selected MCP client. Under **Authentication**, configure its exact
   supported platform and redirect URI. Use authorization code with PKCE for
   public desktop clients; do not enable unrelated grant types.
6. On the client registration, open **API permissions > Add a permission >
   My APIs**, choose the MCP API, choose **Delegated permissions**, and select
   `mcp.access`. Obtain user or administrator consent as required.
7. Configure the client with the tenant authority, its **own** client ID, and
   the full requested scope `api://<mcp-api-client-id>/mcp.access`. Configure
   the API with the **API's** client ID, not the client's.

If access must be limited to selected people, configure the Enterprise
application's **Assignment required?** setting and user/group assignments as
appropriate, and enforce the intended authorization policy in the API. Test
both human and automation flows when changing assignment requirements.

Use separate registrations and grants for a separately protected backend API.
For OBO, give the MCP application's registration the backend's delegated API
permissions, obtain consent, and configure its confidential-client credential
and token cache using the public library's downstream API guidance. A database
managed identity is not a substitute for this delegated API configuration.

### 7.2 Set up an application or managed identity as an API caller

For a conventional application service principal:

1. Create the caller's app registration and its Enterprise application.
2. Configure a supported credential: preferably workload identity federation
   where applicable, or a certificate. If a client secret is unavoidable,
   keep it in a secret store and rotate it; never put it in this document,
   source control, or a public client.
3. On the caller registration, add the MCP API's **Application permission**
   `Mcp.Read`, and have an authorized administrator grant consent. This creates
   an app role assignment to the caller's tenant-local service principal.
4. Acquire an app-only access token for
   `api://<mcp-api-client-id>/.default`. The API must enforce the granted role,
   not merely accept the token.

For a managed identity:

1. Enable a system-assigned identity on the Azure host, or create a
   user-assigned managed identity and attach/federate it to the workload.
   Do not create a client secret for the managed identity.
2. Record its `clientId`, `principalId`, and tenant. A system-assigned identity
   is tied to its resource's lifetime; recreating it can change its principal
   ID and require new grants.
3. Have an authorized administrator assign the API's app role **directly to
   the managed identity's service principal**. A managed identity does not
   use the ordinary app-registration API permissions blade.
4. Use the host's Azure Identity credential to request the API's `/.default`
   scope. When selecting a user-assigned identity, configure its client ID
   explicitly. The resulting token represents the workload, not a user.

For either caller type, the app-role relationship has these exact identifiers:

| Assignment field | Value |
| --- | --- |
| `principalId` | Calling service principal's or managed identity's object/principal ID |
| `resourceId` | MCP API Enterprise application's service-principal object ID |
| `appRoleId` | GUID of the enabled role defined by the MCP API |

An administrator can create that relationship using Microsoft Graph on the
**resource service principal's** `appRoleAssignedTo` collection:

```http
POST https://graph.microsoft.com/v1.0/servicePrincipals/<mcp-api-service-principal-object-id>/appRoleAssignedTo
Content-Type: application/json

{
  "principalId": "<caller-principal-id>",
  "resourceId": "<mcp-api-service-principal-object-id>",
  "appRoleId": "<mcp-read-role-guid>"
}
```

This administrative Graph operation requires the documented Graph permissions
and an authorized directory role, or an appropriately authorized provisioning
application. Do not grant the runtime MCP workload Graph role-assignment powers
just to run tools. Check existing assignments before provisioning another.

If **Assignment required?** is enabled on the resource Enterprise application,
unassigned application callers are blocked during token issuance. Continue
checking the specific required role in the API: assignment to one role does
not authorize every operation.

### 7.3 Configure the endpoint's permission policy

Configure a named policy for the mapped MCP endpoint with all of these rules:

1. Require an authenticated principal and the configured destination tenant.
2. For delegated calls, require `mcp.access` in the token's `scp` claim.
3. For app-only calls, require the relevant application-only role, such as
   `Mcp.Read`. Accept a write role for admission only if the endpoint hosts
   tools that support it; require write permission again on write operations.
4. If only approved clients may connect, also validate the calling application
   claim (`azp` in v2 tokens, `appid` in v1 tokens) against an explicit allowlist.
   Keep this separate from user identity and resource ownership.
5. Deny missing/ambiguous required claims and missing required configuration.

Attach that policy to the actual HTTP MCP endpoint, for example
`app.MapMcp("/mcp").RequireAuthorization("McpAccess")`, **after registering the
`McpAccess` policy with those requirements**. The name alone has no built-in
meaning. Use the SDK's supported execution-time checks for individual tools;
do not assume hiding a tool in discovery prevents someone from calling it.

If the library maps JWT claim names to framework claim URIs, configure and test
that mapping explicitly or disable inbound mapping for that bearer scheme and
use the raw claim names consistently. Avoid a policy that accidentally checks
a claim name different from the one populated on the principal.

### 7.4 Attach a storage identity to the hosting workload

For **App Service**, enable the app's managed identity under **Identity**. For a
user-assigned identity, attach the chosen identity there and configure the SDK
to select it. Assign storage permissions to that identity's principal ID.

For **AKS**, this example creates a user-assigned identity and configures
federation. It is an administrator-run example; no commands have been executed:

```powershell
az login --tenant "<tenant-id>"
az account set --subscription "<subscription-id>"

az aks update `
    --resource-group "<cluster-resource-group>" `
    --name "<cluster-name>" `
    --enable-oidc-issuer `
    --enable-workload-identity

az identity create `
    --resource-group "<identity-resource-group>" `
    --name "<workload-identity-name>"

az identity show `
    --resource-group "<identity-resource-group>" `
    --name "<workload-identity-name>" `
    --query "{clientId:clientId,principalId:principalId,tenantId:tenantId}"

az aks show `
    --resource-group "<cluster-resource-group>" `
    --name "<cluster-name>" `
    --query "oidcIssuerProfile.issuerUrl" `
    --output tsv

az identity federated-credential create `
    --name "<federation-name>" `
    --resource-group "<identity-resource-group>" `
    --identity-name "<workload-identity-name>" `
    --issuer "<exact-cluster-oidc-issuer-url>" `
    --subject "system:serviceaccount:<namespace>:<service-account-name>" `
    --audiences "api://AzureADTokenExchange"
```

The Kubernetes service account and pod template must match the federation:

```yaml
apiVersion: v1
kind: ServiceAccount
metadata:
  name: <service-account-name>
  namespace: <namespace>
  annotations:
    azure.workload.identity/client-id: "<workload-client-id>"
---
# Excerpt from a Deployment's spec.template:
metadata:
  labels:
    azure.workload.identity/use: "true"
spec:
  serviceAccountName: <service-account-name>
```

The second YAML document is a pod-template excerpt, not a deployable resource.
Apply it through the workload's deployment process and recreate the pods so the
webhook injects the projected token and identity configuration. The namespace,
service account, issuer URL, and federation subject must match exactly.

An AKS-hosted .NET database client can then use:

```csharp
using Azure.Identity;
using Microsoft.Azure.Cosmos;

var cosmosClient = new CosmosClient(
    cosmosEndpoint,
    new WorkloadIdentityCredential());
```

Supply `cosmosEndpoint` through validated environment configuration. Reuse the
SDK client through dependency injection. This code acquires a storage token;
it does not create database permissions or authorize the initiating user.

### 7.5 Grant and verify storage access separately

Use the role-definition listing and Cosmos role-assignment commands in section 6,
targeting the principal ID obtained in section 7.4. The provisioning identity
needs the account's `sqlRoleDefinitions/read` and
`sqlRoleAssignments/read`/`write` management actions; the runtime identity
normally needs only its assigned data actions.

Inspect the configured assignments with:

```powershell
az cosmosdb sql role assignment list `
    --resource-group "<resource-group>" `
    --account-name "<cosmos-account>"
```

Confirm the principal, role definition, and scope match the workload's required
operations. Then test from the deployed workload using its actual identity,
not an administrator's CLI login. Allow for role-assignment propagation and
SDK/token caching when diagnosing a recent grant change.

The final separation should be explicit:

| Configuration | Grants |
| --- | --- |
| Client's delegated permission and consent | Permission to request access for a signed-in user |
| API app-role assignment to a service principal | Permission for that application to call specified API operations |
| Host identity attachment or AKS federation | Ability for the process to authenticate as its workload identity |
| Database data-plane role assignment | Storage operations that workload identity may perform |
| Application operation/resource policy | Which caller may use those capabilities for which business resource |

None of these grants automatically creates the others.

## 8. Verification and diagnostic checklist

These are acceptance checks to run against the new deployment, not reported
results:

| Check | Expected outcome |
| --- | --- |
| Missing, expired, malformed, or invalidly signed token | Authentication rejects the request |
| Token for another API or an unapproved tenant | Request rejected |
| Valid user token missing the required delegated scope | Authorization rejects the request |
| App-only token missing its required role/registration | Authorization rejects the request |
| Caller attempts another customer's protected operation | Operation rejected even though authentication succeeded |
| Authorized caller and correctly granted storage identity | Intended operation succeeds |
| Authorized caller but storage identity lacks a required data grant | Storage operation fails; the service reports failure without falling back to a privileged credential |
| Tool uses direct service-identity analytics access | Caller/data authorization is enforced before query execution |

When diagnosing a failure, separate token issuance, API token validation,
application authorization, workload token acquisition, database RBAC, and network
access. Record correlation IDs and sanitized decision codes. Do not log bearer
tokens, secrets, or raw user identifiers, or paste tokens into third-party tools.

Audit both the initiating caller and the executing service identity where
appropriate. Database logs alone may show only the workload and cannot explain
which person initiated an operation.

## Public references

- [Microsoft.Identity.Web authentication and authorization](https://learn.microsoft.com/entra/msidweb/authentication/authorization)
- [Microsoft identity platform on-behalf-of flow](https://learn.microsoft.com/entra/identity-platform/v2-oauth2-on-behalf-of-flow)
- [Expose API scopes and application permissions](https://learn.microsoft.com/entra/identity-platform/scenario-protected-web-api-expose-scopes)
- [Access-token versions and ownership](https://learn.microsoft.com/entra/identity-platform/access-tokens)
- [Optional access-token claims, including idtyp](https://learn.microsoft.com/entra/identity-platform/optional-claims-reference)
- [Assign an app role to a managed identity](https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/assign-app-role-managed-identity-powershell)
- [Microsoft Graph app-role assignment API](https://learn.microsoft.com/graph/api/serviceprincipal-post-approleassignedto?view=graph-rest-1.0)
- [Cosmos DB role-based access control](https://learn.microsoft.com/azure/cosmos-db/how-to-connect-role-based-access-control)
- [Cosmos DB nondata-operation authorization failures](https://learn.microsoft.com/azure/cosmos-db/troubleshoot-forbidden)
- [AKS workload identity deployment](https://learn.microsoft.com/azure/aks/workload-identity-deploy-cluster)
- [MCP HTTP authorization specification](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization)
- [MCP security best practices](https://modelcontextprotocol.io/specification/2025-11-25/basic/security_best_practices)

## Appendix A. How does an organization obtain "a valid token for this API"?

**Register the API and its callers, not the token itself.** Microsoft Entra ID
issues short-lived access tokens when a client signs in a user or authenticates
as an application. The MCP server validates those tokens and separately checks
the caller's permissions.

A **federated credential is one way an automated application proves its
identity**. It is not the API registration, a user-access grant, or a database
permission.

### A.1 Employees using an interactive MCP client

For an MCP API used within one organization, the usual setup is:

1. **Register the MCP API.** In **Entra ID > App registrations**, create an
   application with **Accounts in this organizational directory only**. Record
   its **Directory (tenant) ID** and **Application (client) ID**. The latter is
   `<mcp-api-client-id>` in this guide.
2. **Expose a delegated permission.** On that API registration, select
   **Expose an API**, set an Application ID URI such as
   `api://<mcp-api-client-id>`, and add an enabled scope named `mcp.access`.
   Configure who can consent according to organizational policy.
3. **Configure the calling client application.** Register the client yourself,
   or use the registration supported by the selected MCP client. Configure its
   supported redirect URI and client type. A public desktop client uses
   authorization code with PKCE and must not contain a client secret.
4. **Grant that client the API permission.** On the client registration, select
   **API permissions > Add a permission > My APIs > your MCP API >
   Delegated permissions > mcp.access**. Obtain the user or administrator
   consent required by the tenant and scope.
5. **Configure the client and sign in.** Supply the tenant authority, the
   client's own application ID, and the requested scope
   `api://<mcp-api-client-id>/mcp.access`. The client signs the employee in and
   obtains an access token from Entra. It sends that token in the HTTP
   `Authorization: Bearer` header; the user does not manually register or
   distribute a permanent token.
6. **Enforce access at the API.** Configure the server to accept the intended
   tenant and API audience, validate the token, require `mcp.access` in `scp`,
   and authorize the requested tool operation and business resource.
7. **Restrict the population when needed.** Configure Enterprise application
   assignment requirements and selected user/group assignments as appropriate,
   together with API authorization policies. Tenant membership or administrator
   consent alone must not be treated as permission to access every resource.

The API registration and client registration have **different client IDs**.
There is no app registration or federated credential per employee: employees
share the configured client, while each user signs in under their own identity.
Existing clients differ in their support for Entra, custom scopes, redirect
URIs, and preregistered client IDs; verify the selected client's capabilities.

The resulting flow is:

```text
Employee signs in through the MCP client
    -> Entra evaluates sign-in, consent and applicable assignment policies
    -> Entra issues an access token for the MCP API
    -> Client sends the token to the MCP endpoint
    -> API validates the token and checks permissions
    -> Tool authorizes the operation and target resource
```

### A.2 Unattended applications and federated credentials

An application calling without a user needs an application permission, such as
the API's `Mcp.Read` app role, rather than a delegated user scope.

| Caller | How it authenticates | Separate API permission |
| --- | --- | --- |
| Azure-hosted service with managed-identity support | Enable and select its managed identity; no application secret | Assign the API's app role to the managed identity's service principal |
| Kubernetes pod or supported external workload | Configure a federated credential for the intended identity, trusting the exact issuer, subject, and audience | Assign the calling identity's service principal the required API app role |
| Other confidential application | Configure a certificate or another supported application credential | Grant the API application permission with administrator consent |

These callers request `api://<mcp-api-client-id>/.default`. The API must check
the required application role in `roles`; successfully obtaining a token does
not replace that check. See section 7.2 for the exact app-role assignment
identifiers and section 7.4 for AKS federation.

For an app registration, federated credentials are configured under
**Certificates & secrets > Federated credentials > Add credential**. For a
user-assigned managed identity, use that identity's federation configuration,
as illustrated in section 7.4. Federation allows a trusted external workload
token to be exchanged for an Entra access token without a stored client secret.
It does not automatically grant API or storage permissions.

The MCP API needs no federated credential merely to validate incoming tokens.
Its own hosting identity and credentials become relevant when it calls another
protected service, obtains downstream tokens, or accesses storage.

### A.3 Users from another organization

An internal single-tenant deployment and a service offered to other organizations
are different configurations. A multitenant service needs a multitenant app
registration, consent and a service principal in each participating customer
tenant, validated tenant-specific issuers, explicit tenant admission, and
application-level data isolation. This is not enabled by adding a federated
credential. Another organization can instead deploy an independent single-tenant
instance using its own registrations and grants, as described in section 7.

### A.4 Keep the three grants separate

- **Authentication:** user sign-in, managed identity, or a federated/certificate
  credential establishes who is calling.
- **API authorization:** consented delegated permissions, application-role
  assignments, and operation/resource policies determine what the caller may do.
- **Database authorization:** the identity that opens the database connection
  receives its own database data-plane grants.

Federation answers "which application is this?" An API app-role assignment
answers "what may that application do through this API?" Database roles answer
"what may the database-connected workload do in storage?"

Additional public reference:
[Add application credentials, including federated credentials](https://learn.microsoft.com/entra/identity-platform/how-to-add-credentials).
