# Architecture and ownership

[Documentation index](README.md) | [Assertion contract](authentication-contract.md) | [Profile trust](profile-workload-trust.md)

## Approved decisions

<a id="rule-exchange"></a>

<!-- rule:exchange -->
Identity issues an app-bound assertion. The consumer owns the login transaction, registered apps and business authorization. Host the shared RFC 8693 exchange in the consumer. Keep application tokens, MCP grants and Profile workload credentials separate.
<!-- /rule -->

The shared `Niobium.Platform.Identity` package implements exchange, assertion
validation, role lookup, entitlement assembly and token construction. Configure
the registered applications, resource, audience and `IEntitlementDescriptor`
registrations in each consuming service. Where required, supply an existing
eligibility or registration decision through the shared handler.

The service UI collects credentials and completes Identity challenges.
A redirect can move the browser to a validated callback. A fresh login
still needs user interaction. Only a valid, authenticated transaction can
complete without another prompt.

Invoicing owns the OAuth authorization server for its MCP resource. Its
[OAuth policy](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/authentication-and-mcp-oauth.md)
uses static registrations and has no separate scope-consent page or dynamic
registration. Its optional [signed client prototype](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/signed-chatgpt-client-test.md)
is confined to TEST and disabled by default. See the
[local Portal verification](rollout-and-acceptance.md#shared-exchange-repair-24-december-2026)
for the scope of the December migration.

## Component and trust boundaries - required target

```mermaid
flowchart LR
    U["User browser"]
    C["MCP client"]
    subgraph Service["Integrating service - Invoicing example"]
        UI["Service-owned login UI"]
        EX["/token - shared Platform.Identity middleware"]
        AS["/oauth/token - service MCP authorization server"]
        API["Service API and MCP resource"]
        POLICY["Service entitlements and business identities"]
    end
    subgraph Central["Niobium.Identity - headless"]
        AUTH["Authentication and challenges"]
        PROFILE["Central profile API"]
    end
    E["Entra workload identity"]
    U --> UI
    C --> AS
    UI --> AUTH
    AUTH -->|"Integration-bound assertion"| UI
    UI -->|"Shared Channel.Identity form POST"| EX
    EX --> POLICY
    EX -->|"Application access token"| UI
    UI -->|"Application token"| API
    UI -->|"Protected MCP login transaction"| AS
    AS --> POLICY
    AS -->|"Scoped MCP access token"| C
    C -->|"MCP token for its resource"| API
    API --> POLICY
    API -->|"Acquire workload token"| E
    API -->|"Authorized workload token only"| PROFILE
```

The consumer UI calls its own `/token` using the shared Channel.Identity
client. The MCP login transaction passes the authenticated result to its
authorization server separately. Keep assertions out of callback URLs.
Limit each service token to its own resource. Authenticate the backend
Profile call with a workload credential.

| Owner | Owns | Must not be inferred |
| --- | --- | --- |
| Identity | Authentication methods/challenges, assertion contract and keys, integration identity/audience contract, Profile service trust | Invoicing biller permissions, MCP scopes or MCP callback approval |
| Shared Niobium packages | Reusable wire contracts, assertion validation, application-token exchange, existing role and entitlement pipeline, Channel/Blazor client behavior and Identity/Profile adapters | A deployed authentication service or the integrating service's MCP OAuth server |
| Integrating service | Static OAuth clients, callbacks, authorization transactions/codes, resource identifiers, scopes and business access | That Identity knows the meaning of its business tenants or assigns users to them |
| Deployment operator | Real registrations, issuer/resource identifiers, key distribution and authorized workload assignments | That placeholders or a valid token alone authorize an integration |

## One application per logical integration

[AuthenticationDomain.IssueTokenAsync](../../src/Niobium.Identity.API.Core/AuthenticationDomain.cs)
passes the application GUID as both the assertion audience and the token
builder's tenant argument (`GroupSid`). The authenticated user supplies
the subject (`Sid`). Validate the signature, issuer, lifetime, exact
audience and matching application claim for the selected registration.

[Trusted Profile clients](profile-authorization-implementation.md) are managed
identities authorized across all app partitions in their environment.
Each consumer controls its supported App IDs. Email registration needs
no entry in the workload list.

Invoicing treats each management group as an application. For a group A1,
the verified App ID is A1, the invoice tenant is A1 and the Profile partition
is A1. A2 on the same host has its own Login and Profile keys. Any verified U1
can register as a biller for free. Invoicing uses `(A1, U1)` for the user's
single billing profile and checks registration, ownership and scopes before
allowing billing operations. An internal website can instead have an
operator-provisioned Profile and use the [trusted queue path](../profile-applications.md#a-trusted-website-issues-invoices-without-a-user).
Each service defines its business rules independently.
See [the key contract](../model-contracts.md#registration-and-profile-keys).

## Multiple integrations - required isolation

```mermaid
flowchart TB
    ID["Headless Identity"]
    A["Assertion for application A"]
    B["Assertion for application B"]
    EA["Service A exchange"]
    EB["Service B exchange"]
    RA["Service A resource"]
    RB["Service B resource"]
    DENY["Reject wrong assertion audience or token resource"]
    ID --> A
    ID --> B
    A --> EA
    B --> EB
    EA -->|"A-issued access token"| RA
    EB -->|"B-issued access token"| RB
    A -.->|"Attempt at B"| DENY
    B -.->|"Attempt at A"| DENY
    RA -.->|"A token presented to B"| DENY
```

The consumer registers supported logical applications, exchange clients
and MCP clients separately. A public client ID only identifies the client.
Verify the approved client, resource and grant policy. A selector header
can identify an app on a shared host. Authenticate that selection using
the signed assertion. The public exchange resource and internal service
JWT audience can differ.

Use two synthetic integrations. An assertion for A must fail at B. A's
access token must fail at B's API even when both share a user. A
[trusted backend](profile-authorization-implementation.md) can access both
Profile partitions through its separate grant. Keep production identifiers
and customers out of these tests.

## Independent protocols

| Credential | Use |
| --- | --- |
| [Identity assertion](authentication-contract.md) | Prove a user and app to a consumer or access that user's own Profile. |
| Application access token | Access the issuing service under its business policy. Direct storage access requires a separate authorization mechanism. |
| MCP authorization code | Redeem once at the service's MCP authorization server using the registered client and PKCE. |
| [Entra workload token](profile-workload-trust.md) | Authenticate the backend to the Profile API. |
