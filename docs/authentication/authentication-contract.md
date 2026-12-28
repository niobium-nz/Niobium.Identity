# Authentication, assertions and token exchange

[Documentation index](README.md) | [Architecture](architecture.md)

<a id="observed-authentication-api-not-a-new-oauth-endpoint"></a>

## Authenticate at /auth

<a id="rule-login"></a>

<!-- rule:login -->
Preserve the /auth Basic envelope, registered password and email handlers and bearer response header. Resolve an active user before issuance. Validate the signature, issuer, lifetime, single exact App ID audience, matching GroupSid and nonempty user Sid. Keep credentials out of URLs and logs.
<!-- /rule -->

The [Authenticate Function](../../src/Niobium.Identity.API.Server/Authenticate.cs)
accepts GET and POST on `/auth`. The [host](../../src/Niobium.Identity.API.Server/host.json)
uses an empty route prefix. Send credentials only over HTTPS in the
Authorization header. Use POST for new integrations. The
[credential reader](../../src/Niobium.Identity.API.Core/HttpRequestExtensions.cs)
decodes Base64 as UTF-8 and splits on the first colon. Preserve the remaining
credential, including its method prefix and any additional colons.

[Core](../../src/Niobium.Identity.API.Core/DependencyModule.cs) registers two
Basic handlers. [Password](../../src/Niobium.Identity.API.Core/PasswordLoginRequestHandler.cs)
uses `<app-guid>|<username>:PIN:<password>` for an existing username Login.
[Verified email](../email-registration.md#consumer-contract) starts with a
separate POST to `/applications/{app-guid}/email-challenges` and redeems
`EMAIL:` credentials through `/auth`. A successful email challenge request
returns 202. The [abstract OAuth handler](../../src/Niobium.Identity.API.Core/OAuthLoginRequestHandler.cs)
has tests but no registered provider here.

| [Authenticator](../../src/Niobium.Identity.API.Core/Authenticator.cs) branch | HTTP response |
| --- | --- |
| Authorization header parser returns false | 400 |
| No registered handler matches | 501 |
| Handler returns a challenge | 403 with `WWW-Authenticate` carrying the kind and subject |
| Authenticated user and application, successful issuance and audit | 200 with a bearer assertion in the `Authorization` response header |
| Handler returns neither success nor a challenge | 401 |

The 403 and 401 rows describe handler results. Both
registered handlers can throw on rejected credentials. Invalid Base64 can
also throw during decoding. Check host error handling for exceptions before
assuming an HTTP status. The Channel client reads the response headers.

The [challenge Function](../../src/Niobium.Identity.API.Server/EmailChallenges.cs)
sets `Cache-Control: no-store`. The [assertion response helper](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Platform.Identity/HttpRequestExtensions.cs#L9-L13)
sets and exposes `Authorization` without setting a cache directive.
Verify the issuer response separately from the consumer's `/token` cache
policy. Use clients configured to request no-store and reject redirects.

## Service-owned challenge flow - required target

```mermaid
sequenceDiagram
    actor User
    participant UI as Service-owned login UI
    participant ID as Headless Identity
    participant AS as Service authorization server
    User->>UI: Start login within service transaction
    alt Verified email
        UI->>ID: POST email-challenges for selected app
        ID-->>UI: 202 with challenge ID
        UI-->>User: Request eight-digit code
        User->>UI: Code for this transaction
        UI->>ID: POST /auth with app, mailbox, challenge and code
    else Existing password account
        UI->>ID: POST /auth with app and password credentials
    end
    ID-->>UI: Signed integration-bound assertion
    UI->>AS: Assertion bound to protected login transaction
    AS->>AS: Validate assertion and resolve service entitlements
    AS-->>UI: Complete authorized service transaction
```

Keep the result bound to the original browser transaction. Never put
credentials or assertions in a query string, log or analytics event.
Verify [production delivery](../production-email-setup.md) separately.
The current TEST implementation uses [private Login inspection](../email-registration.md#test-inspection). The [corrected shared delivery target](../development/messaging-reuse.md) requires real isolated TEST delivery after the reviewed migration; do not treat current inspection as provider delivery evidence.

## Assertion contract

Identity returns a proprietary signed JWT authentication assertion. Its
RFC 8693 subject token type is `urn:ietf:params:oauth:token-type:jwt`.
Treat OIDC discovery, public key distribution and rotation as separate
deployment questions.

The [Core reference](../../src/Niobium.Identity.API.Core/Niobium.Identity.API.Core.csproj)
selects the package. The checks below use its [5.0.142 assertion parser](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Platform.Identity/PrincipalParser.cs)
and the local [issuer](../../src/Niobium.Identity.API.Core/AuthenticationDomain.cs).
Recheck the actual package in each consumer.

| Contract element | Required check |
| --- | --- |
| Subject | Require exactly one nonempty user GUID in `ClaimTypes.Sid`. Identity checks the User is present and active before issuance. |
| Application | Require one exact lowercase D-format App GUID in `aud` and one matching `ClaimTypes.GroupSid`. Reject blank or multiple audiences. |
| Issuer | Match the builder's `AccessTokenIssuer` to the validator's `IDTokenIssuer`. |
| Signature | Require RS256 with the tier's RSA public key. The shared builder selects HMAC when `AccessTokenSecret` is set. Verify RSA configuration at the issuer. |
| Validity | The parser requires expiry and validates time bounds with one minute of clock skew. |
| Reuse | The application exchange permits assertion reuse during its verified lifetime. Email codes are single-use. Test consumer renewal before changing either contract. |

### Handing off assertion verification

1. The Identity operator confirms signing mode and the effective issuer for
   this tier. In the [5.0.142 builder](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Platform.Identity/BearerTokenBuilder.cs),
   `IdentityServiceOptions.AccessTokenIssuer` supplies the issuer for the RSA
   assertion. Both issuer settings [default to `niobium.platform`](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Identity/Constants.cs).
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

Send the form to the integrating service. This example uses placeholders.
Use a client library to encode the form.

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

The lifetime is illustrative. Use the approved service lifetime. Read the
access token from the JSON response and prevent caching of success and error
responses. Invoicing uses `/token` for this exchange. Its `/oauth/token`
endpoint handles MCP authorization separately.

The [shared middleware](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Platform.Identity/AccessTokenMiddleware.cs)
accepts registered public clients, one explicit HTTPS resource and a JWT
subject token. Keep the following checks in the consuming service.

- Select a registered application. A multi-app deployment needs the configured
  selector header. Validate the signed audience and application claim against
  that selection. The internal service JWT audience may differ from the public
  exchange resource.
- Reject `scope`, `audience`, actor tokens and confidential-client credentials.
  Keep client authentication and scope-aware policy on the consumer's authorization
  server. For MCP, intersect requested permissions with client, resource and
  user policy.
- Apply any registration eligibility check separately. Existing roles and
  `IEntitlementDescriptor` determine resource permissions. A token can carry
  no grants. Check permissions again at the resource.
- Review error handling in both consumer and client before changing
  `UseRfc8693SubjectTokenErrors`. A dependency upgrade alone cannot establish
  which behavior is active on another host.

## Client and transport integration

Use `Niobium.Channel.Identity` for authentication and exchange and
`Niobium.Channel.Identity.Blazor` for UI integration. Keep branding and
challenge presentation in the consumer. Preserve the distinction between
the issuer's bearer response header and the exchange's form POST and JSON.
Use a separate transaction per user on a multi-user server. Never reuse a
process-wide saved credential between users.

Verify redirect blocking, retries and response handling with the actual
HTTP configuration. Set browser redirects to `error` and disable automatic
native redirects. The [historical framework CI run](https://github.com/niobium-nz/Niobium/actions/runs/48728492589)
covered repeated validation with one RSA public key and native redirect
policy composition. Test both again on adoption.
