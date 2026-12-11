# Architecture and ownership

[Documentation index](README.md) | [Assertion contract](authentication-contract.md) | [Profile trust](profile-workload-trust.md)

## Approved decisions

Identity remains the reusable, integration-neutral authentication and profile service. Each integrating service owns its business authorization. Invoicing owns the OAuth authorization server for its MCP resource. Identity-to-service exchange uses RFC 8693; MCP clients are statically registered by Invoicing. There is no separate interactive scope-consent page. No dynamic client registration or client-metadata-document registration is introduced by this design.

Identity does not need a web login page. A service-owned UI collects credentials and completes Identity challenges. HTTP redirects can carry the browser between an authorization endpoint, that UI and a validated client callback. A redirect does not itself authenticate a user or collect a challenge response. An already authenticated, valid transaction may complete without another prompt; a new interactive login still needs a user-facing surface somewhere outside Identity.

## Component and trust boundaries - required target

```mermaid
flowchart LR
    U["User browser"]
    C["MCP client"]
    subgraph Service["Integrating service - Invoicing example"]
        UI["Service-owned login UI"]
        AS["Service OAuth authorization server"]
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
    AUTH -->|"Integration-bound assertion"| AS
    AS --> POLICY
    AS -->|"Service access token"| C
    C -->|"Service access token"| API
    API --> POLICY
    API -->|"Acquire workload token"| E
    API -->|"Authorized workload token only"| PROFILE
```

The assertion arrow is logical: the service-owned UI or backend passes the authentication result to its service's authorization server through a protected transaction. It is not permission to put an assertion in a callback URL. The service's token is used only for its own resource. The Profile request is independently authenticated with a workload token.

| Owner | Owns | Must not be inferred |
| --- | --- | --- |
| Identity | Authentication methods/challenges, assertion contract and keys, integration identity/audience contract, Profile service trust | Invoicing biller permissions, MCP scopes or MCP callback approval |
| Shared Niobium packages | Reusable request/response types, validation, HTTP client behavior, Identity/Profile adapters | A deployed authentication service or a complete OAuth server |
| Integrating service | Static OAuth clients, callbacks, authorization transactions/codes, resource identifiers, scopes and business access | That an Identity application GUID is its business tenant |
| Deployment operator | Real registrations, issuer/resource identifiers, key distribution and authorized workload assignments | That placeholders or a valid token alone authorize an integration |

## Identity identifiers are not service business identities

[AuthenticationDomain.IssueTokenAsync](../../src/Niobium.Identity.API.Core/AuthenticationDomain.cs) passes `appID` as the token builder's tenant argument and as the assertion audience. It passes the Identity user ID as the main identity. Consequently, the observed assertion's `GroupSid` represents the **Identity application**, not an Invoicing management group.

The integrating service must resolve an authenticated Identity subject to its own business identities and entitlements. It must reject an absent or unauthorized mapping. Do not copy the assertion's `GroupSid` into an Invoicing management-group claim, or assume an Identity user ID is a biller ID, without a verified service-owned mapping. The generic framework exchange in the initial PR #10 still uses the assertion's identifiers for its generic role lookup; that is not an implementation of Invoicing's mapping requirement.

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

Identity integration registration, a service's exchange-client registration and its MCP OAuth-client registration are different concepts. A public client ID is an identifier, not a secret. Map each registered exchange client to its permitted Identity audience, service resource and grant policy. The generic exchange in framework 5.0.0 uses a service-wide public-client allowlist and one configured assertion audience and resource. Integrating services own confidential-client authentication and per-client resource policy.

Prove isolation with two synthetic integrations. An assertion for A must fail at B; A's access token must fail at B's API even when the same Identity subject uses both. Do not use production identifiers or customers for these tests.

## Independent protocols

The direct authentication/exchange flow, MCP authorization-code flow and Profile workload flow are separate. Shared validation components may be reused, but an RFC 8693 exchange is not an authorization code; a Profile workload token is not a user token; and an application access token is not a direct-storage SAS. The shared [assertion contract](authentication-contract.md), [Profile guide](profile-workload-trust.md) and Invoicing's own OAuth design describe their separate checks.
