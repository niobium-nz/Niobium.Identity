# Profile service-to-service trust

[Documentation index](README.md) | [Architecture](architecture.md) | [Implementation and activation](profile-authorization-implementation.md)

## Required boundary

<a id="rule-workload"></a>

<!-- rule:workload -->
Authorize the business action, app and row in the consumer. Obtain a same-tier app-only token for the Profile API. Never forward a user credential. Verify version-specific issuer, audience, tenant and client, require idtyp=app and reject delegated scopes.
<!-- /rule -->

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

Read `/profile/{tenant}/{user}` as `/profile/{appId}/{profileId}`.
Invoicing uses its management group GUID as the logical App ID. See
[consumer onboarding](../profile-applications.md#integrating-a-consumer)
for the difference between that ID, the directory tenant, the API resource
and the managed identity client.

## Implemented authorization

The [Profile Function](../../src/Niobium.Identity.API.Server/Profile.cs)
passes Read for GET and Write for PUT to
[ProfileServiceAuthorizor](../../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs).
The [provider contract](profile-authorization-implementation.md#enforced-boundaries)
specifies the separate direct-user and workload checks.

Signing-key discovery uses an IdentityModel configuration manager owned by
the authorizer. Metadata requests carry no incoming bearer credential and
the named HTTP client disables redirects. Test refresh and rollover
independently in the target environment.

Under the owner-approved [environment-neutral client correction (#36)](https://github.com/niobium-nz/Niobium.Identity/issues/36#issuecomment-8143497733),
the current [named discovery registration](../../src/Niobium.Identity.API.Core/DependencyModule.Discovery.cs)
keeps the current hosted standard resilience pipeline regardless of the
deployment name and explicitly disables automatic retry for unsafe HTTP
methods. The previous registered source selected resilience by development
name. Exact current source has only one consumer of this named client:
[the Profile workload authorizer's OIDC metadata retriever](../../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs).
It uses the same fixed HTTPS origin and no incoming bearer, while existing
redirect, signature, issuer, audience, lifetime, claim and Profile authority
checks remain unchanged. It is not the interactive credential POST client;
this change must not enable retry for such requests.

The [isolated named registration tests](../../src/Niobium.Identity.API.Core.Tests/DiscoveryHttpClientRegistrationTests.cs)
compose the actual registration and signed resilience dependency with
five fictional environment names. They inspect the genuine primary without
calling it and retain its redirect prohibition. A test-only in-memory
handler inside resilience never forwards; an invented metadata GET has two
attempts after one transient result, while POST, PATCH, PUT, DELETE and
CONNECT have one each. The exact projected current full Core and
Abstractions projects also compiled Release with zero warnings/errors,
and the two selected fictional cases passed against those built
assemblies. All 124 restored public archive signatures were verified;
the exact resolved current Core/Abstractions graphs and selected assets
matched the previously verified unchanged local build. No network,
true discovery, assertion, real token or provider was accessed by the
fictional cases. The current [#54 delivery](https://github.com/niobium-nz/Niobium.Identity/pull/54)
passed both native Verify runs (99 Python, 165 Core, no failures/skips)
including the named-client tests, and the ordinary
[main TEST and PROD release](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52409464985)
succeeded. This is source, fixture and normal release evidence, not a
live OIDC refresh/rollover test or a change to configured Table or Service
Bus authority. The [remaining host configuration migration](../development/repository-contracts.md#coordinated-host-configuration-and-typed-adoption-gate)
is separate.

### Consumer adapter checks

Invoicing [registers its Profile adapter](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/src/Niobium.Invoicing.Server/DependencyModule.cs)
with `AddProfile(useServicePrincipalAuthentication: true)`. Preserve that
mode. Keep the user-token adapter that forwards `X-IDT` out of this path.

Check the consumer's actual package graph and call site. In the
[5.0.142 service principal adapter](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Platform.Profile/ServicePrincipalProfileService.cs)
the token cache is static per closed generic type. The
[generic Profile client](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Profile/GenericProfileService.cs)
uses the route app and row but its merge helper omits the creation
precondition. Verify isolation between credentials and resources before
reusing clients. Check HTTP status and conditional semantics for
[create-only operations](../profile-applications.md#reading-and-creating-a-profile).

## Configuration and remaining rollout evidence

Check [deployed grants](../identity-profile-environments.md#scope-and-verification)
before activation. The [authorization tests](../../src/Niobium.Identity.API.Core.Tests/ProfileAuthorizationTests.cs)
and [endpoint tests](../../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
use synthetic credentials.

| Boundary | Verification in this change or still required |
| --- | --- |
| Correct signed v1/v2 workload and GET operation across app partitions | Synthetic regression test |
| Wrong issuer, tenant, audience, signature, algorithm, version or lifetime | Synthetic denial tests |
| Valid token but unapproved client, delegated token or missing required role | Synthetic denial tests |
| PUT by read-only and write-enabled callers | Separate synthetic operation tests |
| Exact Identity assertion application and own user | Synthetic positive and cross-application/user denial tests |
| Invoicing-issued user token presented directly to Identity | Synthetic denial test |
| Metadata transport receives no incoming bearer token | Captured synthetic HTTP request test |
| Actual Invoicing workload and chosen Profile partition | [TEST registration evidence](rollout-and-acceptance.md#registration-release-evidence) covers one deployed app. Verify other clients and tiers independently. |
| Entra signing-key rollover, refresh failure and independent configurations | Required operational verification of external verifier behavior beyond the static synthetic fixture; this is not an Identity-owned key rotation task under the [current cutover decision](../development/key-cutover-impact.md). |

Keep production verification read-only. Report current-head CI, deployment
and live authorization results separately in the PR.

[Provider environment isolation](../identity-profile-environments.md) explains why the shared Entra audience is not an environment boundary and how deployment, exact workload grants and data routing fit together.
