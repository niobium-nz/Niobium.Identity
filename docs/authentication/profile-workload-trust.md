# Profile service-to-service trust

[Documentation index](README.md) | [Architecture](architecture.md) | [Implementation and activation](profile-authorization-implementation.md)

## Required boundary

An integrating service first authorizes the requested operation. Depending
on the flow it verifies an Identity assertion for first-time registration,
a service access token for a returning user, or a trusted private producer.
Its server then obtains an Entra app-only token for the Identity Profile API.
Identity authenticates and authorizes that workload. Keep user credentials
out of the server-to-server request. The sequence below shows the returning
user case.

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

The historical route names `tenant` and `user` mean logical App ID and consumer-chosen Profile ID. Invoicing uses the management group GUID as the logical App ID in its own application registry. The Entra directory tenant, API token resource and managed identity client ID each have separate roles. Each listed backend is trusted across all logical applications in its environment. It must validate which apps a user can access. See [consumer onboarding](../profile-applications.md#integrating-a-consumer).

## Implemented authorization

[Profile](../../src/Niobium.Identity.API.Server/Profile.cs) exposes GET and PUT for `profile/{tenant}/{user}` and passes separate Read/Write operations to [ProfileServiceAuthorizor](../../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs).

The own-profile path uses the published strict Identity assertion parser with the exact route partition as its application audience, then requires the asserted user to match the route user. The previous blank-audience validation is no longer used. This retains explicitly bounded direct Identity-client access; it does not accept a service-issued user token or make it a workload token.

The workload path validates RS256 signatures, lifetime, a version-specific exact Entra issuer/audience and application client ID. It requires the configured directory tenant, `idtyp=app`, no delegated `scp`, a trusted caller and the requested read/write permission. An optional app-role requirement further restricts that ACL grant. Missing, duplicate or malformed client configuration fails closed.

Signing-key discovery now uses an instance-owned IdentityModel configuration manager rather than a process-static key set. Metadata requests carry no incoming user token and use the framework's explicit no-redirect policy. Refresh, rollover and live credential configuration still require environment verification; a local static-key test is not rollover evidence.

Invoicing registers `AddProfile(useServicePrincipalAuthentication: true)`. Preserve that mode. The separate client-token adapter that forwards `X-IDT` must not be selected for this service-to-service path. The shared Profile token cache must also be reviewed for resource/credential isolation when operating multiple configurations in one process; this service change does not modify that separate adapter.

## Configuration and remaining rollout evidence

The [implementation guide](profile-authorization-implementation.md) specifies `IdentityAPIOptions.TrustedProfileClients`, exact caller client IDs, separate operations, optional required roles and the Entra `idtyp` configuration. It intentionally contains no invented live registrations or credentials. Verify the allowlist before production activation; an empty list denies all workload calls.

| Boundary | Verification in this change or still required |
| --- | --- |
| Correct signed v1/v2 workload and GET operation across app partitions | Synthetic regression test |
| Wrong issuer, tenant, audience, signature, algorithm, version or lifetime | Synthetic denial tests |
| Valid token but unapproved client, delegated token or missing required role | Synthetic denial tests |
| Read-only caller attempts PUT; explicitly write-enabled caller | Separate synthetic operation tests |
| Exact Identity assertion application and own user | Synthetic positive and cross-application/user denial tests |
| Invoicing-issued user token presented directly to Identity | Synthetic denial test |
| Metadata transport receives no incoming bearer token | Captured synthetic HTTP request test |
| Actual Invoicing workload and chosen Profile partition | [TEST registration evidence](rollout-and-acceptance.md#registration-release-evidence) covers one deployed app. Verify other clients and tiers independently. |
| Signing-key rotation, refresh failure and independent configurations | Required operational verification beyond the static synthetic fixture |

No production Profile mutation is authorized as a verification shortcut. Current-head CI and deployment results belong in the PR evidence; code, passing tests and live authorization configuration are distinct deliverables.

[Provider environment isolation](../identity-profile-environments.md) explains why the shared Entra audience is not an environment boundary and how deployment, exact workload grants and data routing fit together.
