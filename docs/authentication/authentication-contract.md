# Authentication, assertions and token exchange

[Documentation index](README.md) | [Architecture](architecture.md)

## Observed authentication API, not a new OAuth endpoint

The [Authenticate Function](../../src/Niobium.Identity.API.Server/Authenticate.cs) accepts GET and POST on the `auth` route declared by `Constants.DefaultIDTokenEndpoint`. The [host configuration](../../src/Niobium.Identity.API.Server/host.json) sets an empty route prefix. [Authenticator](../../src/Niobium.Identity.API.Core/Authenticator.cs) reads the authorization credentials, selects a login handler and returns an authentication result. This is not an OIDC authorization endpoint or the service's RFC 8693 token endpoint.

| Result in the inspected handler | Response |
| --- | --- |
| Credentials cannot be parsed | HTTP 400 |
| No matching login handler | HTTP 501 |
| A challenge is returned | HTTP 403 with `WWW-Authenticate` carrying the challenge kind and subject |
| A user and application are authenticated | HTTP 200 with a bearer assertion in the `Authorization` response header |
| No successful authentication result | HTTP 401 |

Exceptions raised by dependencies also pass through the host's error handling; the table is not a promise of every deployed error shape. The existing framework Channel `RequestIDTokenAsync` reads these headers. Moving the **service token exchange** to JSON does not silently change Identity's authentication/challenge API.

The [Core composition](../../src/Niobium.Identity.API.Core/DependencyModule.cs)
registers the existing password handler and [verified email](../email-registration.md).
Request a code from `POST /applications/{app-guid}/email-challenges`. Complete
the same browser transaction through `POST /auth`. Production uses Notification.
In TEST use the [Login inspection procedure](../email-registration.md#test-inspection) for the exact address and app. OAuth provider
source alone does not enable provider sign-in.

The existing [challenge Function](../../src/Niobium.Identity.API.Server/EmailChallenges.cs)
sets `Cache-Control: no-store`. The [legacy assertion response helper](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Platform.Identity/HttpRequestExtensions.cs#L9-L13)
sets `Authorization` and exposes it to the browser; it does not itself set a
response cache directive. Do not claim the issuer's `/auth` response carries
the shared `/token` cache contract. The new shared credential client requests
no-store and disables redirects. Explicit issuer assertion-response caching
behavior is separate follow-up work, not a prerequisite or a runtime change
in this consumer migration.

## Service-owned challenge flow - required target

```mermaid
sequenceDiagram
    actor User
    participant UI as Service-owned login UI
    participant ID as Headless Identity
    participant AS as Service authorization server
    User->>UI: Start login within service transaction
    UI->>ID: Authentication request for registered integration
    alt Challenge required
        ID-->>UI: Opaque email challenge ID
        UI-->>User: Request challenge response
        User->>UI: Challenge response
        UI->>ID: Complete authentication for same integration
    end
    ID-->>UI: Signed integration-bound assertion
    UI->>AS: Assertion bound to protected login transaction
    AS->>AS: Validate assertion and resolve service entitlements
    AS-->>UI: Complete authorized service transaction
```

Check the actual registration and delivery configuration for each application before activation. Keep credentials and assertions out of query strings, logs and analytics. The service must bind the result to the correct login transaction and browser context; an arbitrary successful assertion submission is not sufficient to complete someone else's authorization request.

## Assertion contract

The existing object informally called an ID token is treated by this design as a **proprietary signed JWT authentication assertion**, not as a certified OIDC ID Token. The RFC 8693 subject token type is `urn:ietf:params:oauth:token-type:jwt`.

| Contract element | Source observation and required validation |
| --- | --- |
| Authenticated subject | `AuthenticationDomain` passes the Identity user's ID to the builder. The 5.0.0 validator requires one valid nonempty `ClaimTypes.Sid`. |
| Integration | The domain passes the application GUID as audience and tenant argument. The 5.0.0 validator requires the exact registered integration audience and one matching `ClaimTypes.GroupSid`. |
| Issuer | A service validates the configured Identity issuer. The inspected shared builder reads `AccessTokenIssuer` even on its RSA signing path; configuration names are not proof that issuer values agree. |
| Signature and key | The 5.0.0 validator accepts RSA-SHA256 for Identity assertions. The inspected shared builder uses HMAC when `AccessTokenSecret` is set and RSA otherwise. Verify the signing mode in Identity's resolved package and configuration. |
| Validity | The 5.0.0 strict exchange parser requires expiry, validates the applicable validity bounds and uses a one-minute clock skew. Verify the parser used at each service call site. |
| Audience shape | The strict parser requires a single exact, lowercase D-format application GUID. It rejects blank or multiple audiences. |
| Replay | The exchange permits assertion reuse within the validated lifetime for the access-token refresh flow. Document and test changes to that contract if a service introduces one-time assertions. |

Identity pins [Niobium.Platform.Identity 5.0.0](../../src/Niobium.Identity.API.Core/Niobium.Identity.API.Core.csproj). Validate the packaged implementation before claiming a deployed wire shape. There is no evidence here of a deployed OIDC discovery endpoint or JWKS rotation service. Public-key publication, active/retiring key selection and rotation are release work, not features supplied by this documentation.

### Handing off assertion verification

1. The Identity operator confirms signing mode and the effective issuer for
   this tier. In [5.0.0](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Platform.Identity/BearerTokenBuilder.cs#L76),
   `IdentityServiceOptions.AccessTokenIssuer` supplies the issuer for the RSA
   assertion. Both issuer settings [default to `niobium.platform`](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Identity/Constants.cs).
   Confirm overrides before handing off the exact value.
2. Give the consumer the matching **public** RSA key for that tier in PEM
   format. Keep private signing material in Identity. An issuer string
   shared across tiers cannot establish key or environment isolation.
3. The consumer checks the exact issuer, signature and time bounds, the
   selected App ID in both `aud` and `GroupSid` and the user's `Sid`. Invoicing
   calls these inputs `IDENTITY_ASSERTION_ISSUER`, `IDENTITY_ASSERTION_PUBLIC_KEY`
   and `IDENTITY_APPLICATION_ID`. They apply to all eligible users of the
   selected application. [Consumer configuration](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/environment-configuration.md#production-mcp-oauth)
4. Verify with a synthetic TEST account and reject an assertion for a
   different app. The consumer can complete its own registration before
   issuing service credentials. A ChatGPT client uses the consumer's
   OAuth endpoints. It never needs the Identity signing key or Profile
   workload credential.

## RFC 8693 exchange - service-hosted endpoint, shared implementation

```mermaid
sequenceDiagram
    participant Caller as Service UI or integration
    participant ID as Identity
    participant Service as Shared Platform.Identity on target service
    participant API as Target service API
    Caller->>ID: Authenticate for integration A
    ID-->>Caller: Identity assertion with audience A
    Caller->>Service: POST form with token-exchange grant and resource
    Service->>Service: Validate registered client/app, assertion, resource and eligibility fact
    Service->>Service: Existing roles, entitlement descriptors, token builder
    Service-->>Caller: OAuth JSON service access token response
    Caller->>API: Bearer service access token
    API->>API: Validate service issuer, resource and authorization
```

The following is a target wire example. Its values are placeholders; the endpoint is on the integrating service, not Identity. The form must be correctly URL-encoded by a client library.

```http
POST /token HTTP/1.1
Content-Type: application/x-www-form-urlencoded

grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Atoken-exchange&client_id=REGISTERED_PUBLIC_INTEGRATION&subject_token=IDENTITY_ASSERTION&subject_token_type=urn%3Aietf%3Aparams%3Aoauth%3Atoken-type%3Ajwt&requested_token_type=urn%3Aietf%3Aparams%3Aoauth%3Atoken-type%3Aaccess_token&resource=https%3A%2F%2Fservice.example.invalid%2Fapi
```

```json
{
  "access_token": "SERVICE_ACCESS_TOKEN",
  "issued_token_type": "urn:ietf:params:oauth:token-type:access_token",
  "token_type": "Bearer",
  "expires_in": 300
}
```

The response uses an illustrative lifetime. Use the service's approved lifetime in production. Successful token responses and errors must not be cached. Read the token from the JSON response. Framework 5.0.0 uses the configured endpoint, which defaults to `/token`. Invoicing uses `/token` for the application exchange. Its separate `/oauth/token` endpoint redeems an MCP authorization code with PKCE. Each management group is a [registered application](../profile-applications.md) with its own expected assertion audience.

The shared exchange accepts registered **public** clients, a single explicit HTTPS resource, a JWT subject token and an access-token result. The initial 5.0.0 handler supported one app audience and used the requested resource as the issued audience. The later shared migration allows a registered logical-app selection and configured internal JWT audience distinct from the public resource. Strict signed app verification is unchanged. Resource permission claims still come from existing role data and `IEntitlementDescriptor`; returning no grants is not a token issuance veto. It rejects `scope`, `audience`, actor tokens and supplied confidential-client credentials. Confidential integrations require service-owned client authentication. Keep their secrets on the server.

For scope-aware service grants, compute the allowed intersection of the request, client registration, resource policy and authenticated user's service entitlements. Identity does not decide service scopes. Invoicing enforces MCP scope policy separately. Keep MCP scope requests out of the generic exchange.

## Client and transport integration

`Niobium.Channel.Identity` implements the authentication/exchange client; `Niobium.Channel.Identity.Blazor` supplies UI integration. Services own their branding and challenge presentation. The verified-email client calls the configured application's challenge endpoint and redeems the eight-digit code through this issuer's existing `/auth` contract. The upstream assertion still comes in its `Authorization` response header; only the application exchange uses form POST and OAuth JSON. Do not add GET compatibility to the consuming service or reinvent either client flow. Server-side multi-user login transactions must not reuse process-wide saved credentials from the existing default Channel authenticator.

Framework 5.0.0 exchanges form POST requests for JSON responses. The native client uses the shared redirect policy and the Blazor integration sets the per-request browser redirect option to `error`. Configure equivalent safeguards for clients constructed directly. The framework suite verified repeated validation with the same RSA public key and native redirect-policy composition. Verify redirects and retries with the service's actual HTTP configuration during adoption. [Framework CI](https://github.com/niobium-nz/Niobium/actions/runs/48728492589)
