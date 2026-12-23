# Architecture and ownership

[Documentation index](README.md) | [Assertion contract](authentication-contract.md) | [Profile trust](profile-workload-trust.md)

## Approved decisions

Identity remains the reusable, integration-neutral authentication and profile service. Each integrating service owns its business authorization. Invoicing owns the OAuth authorization server for its MCP resource. Each integrating service hosts its own RFC 8693 endpoint, but the shared `Niobium.Platform.Identity` package implements the exchange, assertion validation, role lookup, entitlement assembly and token construction. The service configures registered applications, resource/audience and existing `IEntitlementDescriptor` registrations; it does not copy the HTTP middleware or invent another claims pipeline. A service may supply an existing eligibility/registration fact where its established contract requires one, without controlling token protocol or construction. Invoicing registers MCP clients statically. There is no separate interactive scope-consent page. No dynamic client registration or client-metadata-document registration is introduced by this design.

Identity does not need a web login page. A service-owned UI collects credentials and completes Identity challenges. The owner confirmed the Invoicing Portal currently runs locally for development only (24 December 2026 NZDT); it is not an independently deployed TEST or PROD site. This migration exercises its real locally served Release browser artifact against the matching deployed TEST services. Do not provision a new frontend host or enable an unneeded PROD application exchange merely to verify local development. HTTP redirects can carry the browser between an authorization endpoint, that UI and a validated client callback. A redirect does not itself authenticate a user or collect a challenge response. An already authenticated, valid transaction may complete without another prompt; a new interactive login still needs a user-facing surface somewhere outside Identity.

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

The assertion arrows are logical: the service-owned UI uses the shared Channel.Identity client to call the consuming service's `/token` for normal application authorization. The service-owned MCP authorization transaction separately passes the authenticated result to its authorization server. It is not permission to put an assertion in a callback URL. The service's token is used only for its own resource. The Profile request is independently authenticated with a workload token.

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

The consumer defines its supported logical applications. A consumer may
choose its business tenant GUID as the App ID, as Invoicing does. The
consumer also registers its exchange clients and MCP OAuth clients
separately. None of these require a per-app list in Identity. A public client ID identifies the client and cannot authenticate it. Map each registered exchange client to its permitted Identity audience, service resource and grant policy. Framework 5.0.0 originally used one configured assertion audience and public resource (historical restriction). The shared migration adds registered logical application selection and a distinct public exchange resource/internal JWT audience while retaining the single-app default and existing role/descriptor evaluation. A selector is only a routing hint; authenticate the selected app using the signed assertion. Integrating services still separately own confidential-client authentication and scope-aware policy, such as MCP.

This diagram describes user and service token isolation. A [trusted backend](profile-authorization-implementation.md) can access both Profile partitions with its separate workload credential. Prove user isolation with two synthetic integrations. An assertion for A must fail at B; A's access token must fail at B's API even when the same Identity subject uses both. Do not use production identifiers or customers for these tests.

## Independent protocols

The direct authentication/exchange flow, MCP authorization-code flow and Profile workload flow are separate. Shared validation components may be reused, but an RFC 8693 exchange is not an authorization code; a Profile workload token is not a user token; and an application access token is not a direct-storage SAS. The shared [assertion contract](authentication-contract.md), [Profile guide](profile-workload-trust.md) and Invoicing's own OAuth design describe their separate checks.
