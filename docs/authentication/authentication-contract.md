# Authentication, assertions and token exchange

[Documentation index](README.md) | [Architecture](architecture.md)

## Observed authentication API, not a new OAuth endpoint

The [Authenticate Function](../../src/Niobium.Identity.API.Server/Authenticate.cs) accepts GET and POST on the `auth` route declared by `Constants.DefaultIDTokenEndpoint`. Check the deployed Functions route prefix before constructing an absolute URL. [Authenticator](../../src/Niobium.Identity.API.Core/Authenticator.cs) reads the authorization credentials, selects a login handler and returns an authentication result. This is not an OIDC authorization endpoint or the service's RFC 8693 token endpoint.

| Result in the inspected handler | Response |
| --- | --- |
| Credentials cannot be parsed | HTTP 400 |
| No matching login handler | HTTP 501 |
| A challenge is returned | HTTP 403 with `WWW-Authenticate` carrying the challenge kind and subject |
| A user and application are authenticated | HTTP 200 with a bearer assertion in the `Authorization` response header |
| No successful authentication result | HTTP 401 |

Exceptions raised by dependencies also pass through the host's error handling; the table is not a promise of every deployed error shape. The existing framework Channel `RequestIDTokenAsync` reads these headers. Moving the **service token exchange** to JSON does not silently change Identity's authentication/challenge API.

The [Core composition](../../src/Niobium.Identity.API.Core/DependencyModule.cs) registers Email and Password handlers. Email uses the shared [TOTPLoginRequestHandler](../../src/Niobium.Identity.API.Core/TOTPLoginRequestHandler.cs); it is not a separately registered TOTP endpoint. OAuth handler source is not proof that a provider is enabled in composition. Most importantly, [EmailLoginRequestHandler.ChallengeAsync](../../src/Niobium.Identity.API.Core/EmailLoginRequestHandler.cs) currently returns `Task.CompletedTask`: email challenge delivery is not implemented there. Do not claim an end-to-end email/TOTP login works merely because handler or UI classes exist. Delivery, challenge security, expiry, retry limits and reuse/consumption require implementation review and tests.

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
        ID-->>UI: Challenge kind and challenge subject
        UI-->>User: Request challenge response
        User->>UI: Challenge response
        UI->>ID: Complete authentication for same integration
    end
    ID-->>UI: Signed integration-bound assertion
    UI->>AS: Assertion bound to protected login transaction
    AS->>AS: Validate assertion and resolve service entitlements
    AS-->>UI: Complete authorized service transaction
```

This diagram is a design requirement, not evidence that the email delivery stub or browser transaction has been completed. Keep credentials and assertions out of query strings, logs and analytics. The service must bind the result to the correct login transaction and browser context; an arbitrary successful assertion submission is not sufficient to complete someone else's authorization request.

## Assertion contract

The existing object informally called an ID token is treated by this design as a **proprietary signed JWT authentication assertion**, not as a certified OIDC ID Token. The RFC 8693 subject token type is `urn:ietf:params:oauth:token-type:jwt`.

| Contract element | Source observation and required validation |
| --- | --- |
| Authenticated subject | `AuthenticationDomain` passes the Identity user's ID to the builder. Require one valid nonempty subject; the candidate validator uses `ClaimTypes.Sid`. |
| Integration | The domain passes the application GUID as audience and tenant argument. Require the exact registered integration audience; the candidate also requires one matching `ClaimTypes.GroupSid`. |
| Issuer | A service validates the configured Identity issuer. The inspected shared builder reads `AccessTokenIssuer` even on its RSA signing path; configuration names are not proof that issuer values agree. |
| Signature and key | The candidate accepts RSA-SHA256 for Identity assertions. The inspected shared builder selects HMAC when `AccessTokenSecret` is set, otherwise its RSA path. Verify Identity's actual resolved package and signing configuration; do not accidentally select the service-token signing mode. |
| Validity | Require expiry and validate applicable validity bounds. The candidate strict parser uses a one-minute clock skew. The old parser has different behavior; do not describe every call site as migrated. |
| Audience shape | The candidate requires a single exact, lowercase D-format application GUID. Blank audiences and assertions spanning multiple integration audiences are rejected on this new path. |
| Replay | The current candidate permits reuse within the validated lifetime for the existing access-token refresh flow. It does not establish one-time assertions or a new `jti` contract. Document and test any later change separately. |

The builder observations refer to framework source, while Identity currently consumes Platform.Identity 4.0.61. Validate the packaged implementation before claiming a deployed wire shape. There is no evidence here of a deployed OIDC discovery endpoint or JWKS rotation service. Public-key publication, active/retiring key selection and rotation are release work, not features supplied by this documentation.

## RFC 8693 exchange - service-owned endpoint

```mermaid
sequenceDiagram
    participant Caller as Service UI or integration
    participant ID as Identity
    participant Service as Target service token endpoint
    participant API as Target service API
    Caller->>ID: Authenticate for integration A
    ID-->>Caller: Identity assertion with audience A
    Caller->>Service: POST form with token-exchange grant and resource
    Service->>Service: Validate client, assertion, resource and service policy
    Service-->>Caller: OAuth JSON service access token response
    Caller->>API: Bearer service access token
    API->>API: Validate service issuer, resource and authorization
```

The following is a target wire example. Its values are placeholders; the endpoint is on the integrating service, not Identity. The form must be correctly URL-encoded by a client library.

```http
POST /oauth/token HTTP/1.1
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

The response lifetime above is illustrative, not an approved production duration. Successful token responses and errors must not be cached. Do not depend on an `Authorization` response header for this exchange. The initial framework candidate keeps the configured endpoint, default `/token`; `/oauth/token` is Invoicing's target service endpoint, not a route already delivered by PR #10.

The initial generic candidate accepts registered **public** clients, a single explicit HTTPS resource, a JWT subject token and an access-token result. It rejects `scope`, `audience`, actor tokens and supplied confidential-client credentials. This is an intentionally limited candidate, not full implementation of every optional RFC 8693 feature. Public client identification is not client authentication. A confidential integration requires a service-owned authentication policy rather than placing a client secret in browser code.

For scope-aware service grants, compute the allowed intersection of the request, client registration, resource policy and authenticated user's service entitlements. Identity does not decide service scopes. Invoicing must implement that policy separately; do not send its MCP scope request to a generic endpoint that rejects scopes and then pretend the result is scope restricted.

## Client and transport integration

`Niobium.Channel.Identity` implements the authentication/exchange client; `Niobium.Channel.Identity.Blazor` supplies UI integration. Services own their branding and challenge presentation. Server-side multi-user login transactions must not reuse process-wide saved credentials from the existing default Channel authenticator.

The candidate changes exchange to form POST and JSON and adds a browser redirect hook. Before release, test redirect rejection and retry behavior with the actual host's HTTP policies. A direct `IdentityService` constructor and a browser hook are not automatic proof of a secure transport. PR #10 has recorded review findings concerning RSA verification-provider lifetime and redirect-policy composition; follow its current review status rather than treating candidate protections as certified.
