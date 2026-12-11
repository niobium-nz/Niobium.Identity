# Profile service-to-service trust

[Documentation index](README.md) | [Architecture](architecture.md)

## Required boundary

An integrating service validates its own end-user access token and authorizes the requested Profile operation. Its server then obtains an Entra workload token for the Identity Profile resource. Identity validates that workload token and authorizes the calling service. Identity does not need to receive or validate an Invoicing-issued user token.

```mermaid
sequenceDiagram
    participant User as User or MCP client
    participant Service as Integrating service
    participant Entra as Entra workload identity
    participant Profile as Identity Profile API
    User->>Service: Service access token and request
    Service->>Service: Validate service token and business authorization
    Service->>Entra: Acquire token for Profile resource
    Entra-->>Service: Workload access token
    Service->>Profile: Profile request with workload bearer token
    Profile->>Profile: Validate token and allowed caller/resource policy
    alt Caller and operation permitted
        Profile-->>Service: Authorized profile result
        Service-->>User: Service response
    else Not permitted
        Profile-->>Service: Reject request
    end
```

The Profile route's application/user identifiers must be authorized deliberately. A valid workload token does not imply access to every application's profiles. Specify which registered workloads may access which integration namespaces and operations; do not equate an Entra tenant ID, Identity application ID and an Invoicing management-group ID.

## Observed source

[Profile](../../src/Niobium.Identity.API.Server/Profile.cs) exposes GET and PUT for `profile/{tenant}/{user}` and delegates authorization to [ProfileServiceAuthorizor](../../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs). The current authorizor first attempts an Identity client-token path, then an Entra service-principal path. The latter validates the configured tenant issuer and Profile audience but does not itself establish the complete allowed-caller app-role/ACL policy required by the redesign.

The direct client-token branch calls the legacy assertion parser without an audience and compares user/application claims with the route. That is a distinct existing capability, not proof of the target workload-only service-to-service contract. Inventory direct Profile consumers before deciding how to retire or isolate that path. Do not change browser consumers silently while migrating Invoicing.

Invoicing already registers `AddProfile(useServicePrincipalAuthentication: true)` in its service composition. Preserve that mode while upgrading the shared packages. `Niobium.Platform.Profile.ServicePrincipalProfileService` acquires a workload token; the separate client-token adapter forwards an Identity token from `X-IDT`. The target Invoicing path must not select the forwarding adapter, and must never substitute the incoming Invoicing access token for a Profile workload token.

## Implementation requirements

Validate signature, accepted signing algorithm, expiry, exact resource audience and trusted tenant/issuer using the intended Entra token version. Establish workload identity and reject delegated-user tokens on a workload-only path. Authorize the actual caller using an explicit application identity/app-role/ACL policy. Define caller-to-integration and read/write boundaries; a token structurally valid for Profile is not a blanket service authorization grant.

The source signing-key cache is process-static and fetched from the configured tenant discovery endpoint. Test key rollover, refresh failure and tenant/configuration changes. The shared Profile token cache must also be reviewed for resource/credential isolation. A cached token for one resource or service identity must not be reused as authority for another integration.

Do not publish operational tenant IDs, client IDs, keys or tokens in this guide. Deploy real assignments through the approved environment configuration and managed identity or credential path. The registry/app-role details remain implementation and operator-supplied configuration; this documentation does not invent a working allowlist.

## Acceptance evidence

| Test | Required outcome |
| --- | --- |
| Correct workload, Profile audience, permitted integration and operation | Requested authorized operation succeeds |
| Valid token for a different API or tenant | Denied |
| Token valid for Profile but unapproved caller | Denied |
| Delegated user token on workload-only path | Denied |
| Approved workload accessing another integration or forbidden operation | Denied by explicit policy |
| Invoicing-issued user token presented directly to Identity | Denied |
| Invoicing server calls Profile after an authorized user request | Captured outbound bearer is the workload token, not the inbound user token |
| Signing-key rotation and separate service configurations | Valid authorized calls continue without cross-configuration token/key reuse |

These are required tests, not recorded passing results. Use synthetic local tokens and approved test resources; do not mutate production profiles as a verification shortcut.
