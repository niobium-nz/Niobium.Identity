# Authentication, assertions and token exchange

**Coordinated source candidate, not deployed.** The current candidate registers the typed app-scoped POST, the shared ordinary Notification broker and the existing Profile routes. The legacy deployed evidence below refers to immutable historical source. The owner-approved [trigger-only acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) retires deployed code inspection/redemption, with full isolated verification tests. Package/fixture and protected rollout are separately required; no actual new route or provider receipt is claimed.

[Documentation index](README.md) | [Architecture](architecture.md)

<a id="observed-authentication-api-not-a-new-oauth-endpoint"></a>

## Current local typed authentication contract

<a id="rule-login"></a>

<!-- rule:login -->
Use the app-scoped typed POST with one exact mode. Resolve the active matching user and finish audit before issuance; validate signature, issuer, lifetime, single exact selected App ID audience, matching GroupSid and nonempty Sid. Bind original browser and service ownership; never put credentials in URLs or logs. No retired Basic/email-challenge fallback, deployed reader or real code redemption in CI. Preserve isolated owning and consumer tests and coordinated protected release acceptance.
<!-- /rule -->

The [local registered Function](../../src/Niobium.Identity.API.Server/Authenticate.cs) delegates exactly `POST /applications/{application:guid}/auth` to the [typed owning handler](../../src/Niobium.Identity.API.Core/AppLoginHttp.cs). The root HTTP prefix and shared ordinary Notification composition remain. See [email contract](../email-registration.md#consumer-contract) and the detailed typed HTTP behavior below. The previous unscoped/challenge [immutable deployed contract](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/docs/authentication/authentication-contract.md) is historical evidence only, no fallback or available test instruction.

## Service-owned typed login flow - local coordinated source

```mermaid
sequenceDiagram
    actor User
    participant UI as Service-owned login UI
    participant ID as Headless Identity
    participant AS as Service authorization server
    User->>UI: Start selected app transaction
    UI->>ID: Typed email initiation for selected app
    ID-->>UI: 202 accepted Notification handoff
    Note over UI,ID: Deployed CI stops here: no receipt or actual code retrieval
    User->>UI: Normal product code verification
    UI->>ID: Typed email verification for same app and mailbox
    ID-->>UI: Verified signed assertion only
    UI->>AS: Assertion bound to protected transaction
    AS->>AS: Verify subject and resolve owned entitlements
    AS-->>UI: Authorized service transaction
```

In isolated tests, an injected captured broker supplies invented proof to the actual owning verification. Deployed CI must never retrieve or redeem a real code or continue login; normal product behavior and complete isolated regression remain. The [owner-approved trigger-only acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) does not claim provider/inbox receipt.

## Approved interactive request structure - pending coordinated migration

The [#45 agreed request contract](https://github.com/niobium-nz/Niobium.Identity/issues/45#issuecomment-8143623386)
defines the app-scoped POST now registered in the local source candidate. The earlier deployed challenge flow is historical; update all remaining consumers and protected acceptance together before any actual deployment.

The local [owning bridge](../../src/Niobium.Identity.API.Core/AppLoginCoordinator.cs)
uses the signed `Niobium.Identity` 5.0.188 shared `AppLoginRequest.TryParse` contract to
classify the already parsed JSON body and preserve its immutable typed input.
It replaces the prior duplicate local shape classifier.
The shared package was published from Niobium [#65](https://github.com/niobium-nz/Niobium/pull/65)
and its exact public repository-signed release was verified. The candidate uses these shapes; no actual route is deployed by this source change. The same full four-shape, either-pair-
order, decoded-name, null/omission, exact string and refusal tests are
[retained here](../../src/Niobium.Identity.API.Core.Tests/InteractiveLoginRequestShapeTests.cs).
It returns no request on structural refusal and does not verify evidence.

The coherent held consumer source uses that one already existing direct
Identity package reference in Abstractions; current Platform.Identity 5.0.178
and Platform.StorageTable 5.0.182 remain unchanged. The actual local full
solution compiled against the signed dependency graph with zero warnings and
errors, including the existing full test project and WorkerExtensions. A
selected local suite passed 102 invented cases (the owning read/transition,
legacy metadata, exact shared parser and coordination, nonforwarding
Notification channel and current audit fixtures). Existing local Python
policy checks passed 105 in both normal and optimized modes. They did not
start the application, contact any real storage or provider, send an email, validate
actual credentials or activate semantic mode. They do not replace the
required complete native CI and independently qualified TEST/consumer
migration. The alternative higher Platform package upgrade is not needed
for this local proof; do not infer active whole-host adoption from a signed
package or this held compile.

This is neither a parser of HTTP requests nor a proof verifier. Valid JSON
parsing with bounded body size, the route application, transport headers,
mixed-input refusal, mailbox/username validity, policy, credential and active
account verification, durable writes and delivery belong to the coordinated typed handler. A structural shape is not permission, authentication
success, a prompt, accepted delivery or an assertion. The structural bridge alone supplies no authorization or provider access. See the
[shared messaging design](../development/messaging-reuse.md) and owning
[#47](https://github.com/niobium-nz/Niobium.Identity/issues/47)
and [#48](https://github.com/niobium-nz/Niobium.Identity/issues/48) before that
migration. Preserve the existing consumer's transaction controls and legacy
pending-row recovery until their coordinated acceptance; no new route or
compatibility switch is activated here.

### Held owning interactive coordination - candidate only

The internal [app-login coordinator](../../src/Niobium.Identity.API.Core/AppLoginCoordinator.cs)
implements the agreed complete-set ordering in the local registered typed handler.
It snapshots the complete shared immutable structure from the already parsed body before any dependency call, and uses the existing selected
app context; it does not parse or admit HTTP requests, activate the new
route, or accept a client-selected app, User, policy or continuation.
It parses the complete shared structure before any dependency, and separately
requires a positively observed existing app admission. The retired email/Basic route is not registered or used as fallback.

Email delivery uses the [held delivered-code lifecycle](../email-registration.md#delivered-code-lifecycle-local-coordinated-candidate-not-deployed)
and can only produce an internal acceptance outcome, without a User,
additional proof, audit or assertion. Verification can only continue
from its exact successful conditional-consumption and linked active User
candidate. The original established email window is carried privately;
policy and final audit cannot renew it. Expiry before audit prevents that
call; expiry during an already-started audit preserves its outcome but
cannot produce an interactive candidate.

For username and optional authenticator, the held coordinator receives
explicit supplied outcomes corresponding to the existing
[password handler](../../src/Niobium.Identity.API.Core/PasswordLoginRequestHandler.cs),
[active-account and audit boundary](../../src/Niobium.Identity.API.Core/AuthenticationDomain.cs)
and intended current trusted policy. It preserves exact password text,
checks the primary first independent of pair order, and requires exact
selected app and nonempty matching User evidence. Current policy is
observed for each complete request. A further-proof prompt is possible
only for a positively supported enrolled method required by policy and
only for the approved username shape. Every supplied authenticator proof
must be checked against that same app and primary User even if it was
optional; no alternate primary, partial success, saved state, enrollment,
new location policy or credential verifier is provided here. Unsupported,
denied, unknown or contradictory evidence cannot produce a candidate.
Email is not silently expanded to an unapproved combined shape.

Only after all supplied proof, active-account and current-policy outcomes
are positive can the held flow call the existing audit boundary once. A
required write must be confirmed. The current server's no-IP case can be
represented as an explicit no-write disposition only from the existing
trusted context, not inferred from missing/default/uncertain evidence or
supplied by a client. Reject, uncertain, misbound and cancelled outcomes
cannot produce a candidate. The internal candidate carries the app,
User and, for an email verification, its original expiry evidence. The
coordinator never signs or emits a token. The [owning service](#app-login-issuance-and-bearer-validation)
checks its own result against the same request before returning an
assertion. HTTP admission and consumer migration remain separate.

The [strict fictional coordinator tests](../../src/Niobium.Identity.API.Core.Tests/AppLoginCoordinatorTests.cs)
exercise both valid pair orders, repeated independent requests, invalid
optional proof, unavailable enrollment, app/subject mismatch, inactive
and uncertain evidence, no mixed-request effects, delivery versus
verification, and audit/cancellation/expiry. They use only invented values
and explicitly supplied fakes; no actual credentials, stored rows, login,
authority, assertion, transport, or audit is accessed. The held additive
shared request and owning structural classifier also agree byte-for-byte
on the five invented wire vectors. Those vectors alone do not establish a
package release, active transport, hosted consumer acceptance or completed
#45 migration. The actual signed 5.0.188 dependency and #57 normal release
are documented separately.

The existing signed partial Table facet now also has 4 test-only
already-linked ordinary returning-row composition cases in the
[non-forwarding adapter fixture](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs).
The complete parsed invented request requires the predetermined app
observation before any signed SDK operation. The exact supplied
fictional proof disposition, one existing opaque conditional merge,
qualified same-key consumed readbacks, exact already-linked invented
User observation and final retained Login then precede the separate
predetermined active-user, policy and audit observations. The positive result is only
the same internal correlated app/User candidate. Stale/uncertain
conditional outcomes, missing/disabled/unknown linked User, changed
retained creation, rejected current checks, unknown audit or the
original window expiring during an already begun fake audit cannot
produce that candidate. The fake does not verify a credential or write
an audit. Strict tests allow no User creation, reservation/link,
alternate identity, delivery, actual store, proof verifier, token
builder, HTTP response or provider. Existing active handlers and
authority are unchanged.

The later held ordinary missing-row [delivery composition](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs)
qualifies the unregistered signed mapper create-only facet with the
same already selected key and positively observed absence, explicit
ordinary row fields and independent readbacks. Its capturing channel
and predetermined supplied opaque values are invented. A duplicate,
uncertain insert, contradictory observation, expiry or caller
cancellation does not produce an accepted delivery. No real account
creation, verification, linkage, provider, assertion or active transport
is introduced by that delivery-only slice.

The later held [ordinary candidate-create/link tests](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs)
supply an already qualified invented consumed snapshot and exact scoped
candidate, without invoking the proof or authentication lifecycle.
They exercise the partial unregistered signed mapper using one
create-only minimal candidate row, separate exact User observation,
one sparse original-version conditional Login link and distinct
readbacks. They stop at persistence outcomes and never produce an
authenticated User or assertion. A duplicate, uncertainty, stale
version, inconsistent retained candidate/creation or cancellation
cannot grant authority. The separate held legacy reservation persistence facet takes only a
supplied prequalified fresh consumed snapshot after legitimate migration;
its one original-version User-only merge retains the old pending flag
and exact marker. The strict invented tests do not inspect old proof,
derive a legacy send budget, create or resolve a User, complete a link,
or establish an authenticated result. Earlier legacy preparation is
bound to its earlier ETag, not reused as a later reservation condition.
The later unregistered [operation-local store](../../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryStore.cs)
composes the existing scoped port, including the same-marker legacy
candidate creation and pending completion only for supplied independently
qualified fresh consumed reserved observations. The strict invented
persistence sequences use the original exact version, immutable first
confirmed post-write readback and exact subsequent retained
observations, independent candidate observations and associated
same-operation evidence; they do
not establish actual proof, authentication or an assertion. A supplied
earlier legacy preserved-window preparation is matched only to its
exact earlier key/version and positive observed metadata; it is not
derived, reused or a fresh budget. Missing or unresolved legacy fields
remain refused. The existing helper’s positive preparation evidence describes its optional legacy path; the current [owner decision](../development/key-cutover-impact.md) excludes live row preparation and migration. Actual store registration, writer/client cutover, live authentication and consumer integration still require their own evidence.

The subsequent complete-port call-sequence qualification composes the
current unregistered lifecycle with that concrete store and the signed
mapper's strict in-memory nonforwarding fixture. An invented
predetermined disposition is supplied by a strict fake, never a real
proof evaluator. The fictional first-use, returning and already-current
pending legacy rows exercise the complete original-version association
through independent final readbacks; stale, uncertain, expired, replayed
or contradictory observations, negative/unknown disposition and caller
cancellation cannot return an internal candidate. The synthetic
coordinator composition observes the supplied app first, before any
storage operation, then the separately supplied active-user, current
policy and final audit dispositions after the exact complete store
sequence. A refused final audit cannot produce a candidate. A positive
test result is only the existing internal candidate, without an
assertion, response authorization, actual credential, actual migrated
legacy eligibility, real account/store or active integration. The
separate operation-local instance is discarded on every owning exit.

### App login issuance and bearer validation

[InteractiveAppLogin](../../src/Niobium.Identity.API.Core/InteractiveAppLogin.cs)
owns one complete request. It accepts any nonempty logical App ID
independently of Profile grants. Pass only the server's existing
`GetRemoteIP()` result as the audit context. Never take an audit
disposition or User ID from JSON.

- The [password handler](../../src/Niobium.Identity.API.Core/PasswordLoginRequestHandler.cs)
  shares the existing UTF-8 verifier and exact username lookup with
  Basic. The JSON credential passes through unchanged, including
  whitespace, Unicode and a literal `PIN:` prefix. Only Basic strips
  its transport prefix. Both paths now refuse an absent or empty
  `PASSWORD_HASH_KEY` before any account lookup. The framework maps
  `InternalError.ServiceUnavailable` to HTTP 503 without naming the
  missing setting. Require a committed User link under the expected
  app and username key. There is no enrolled authenticator implementation
  in this service. An extra authenticator entry prevents success.
- Use the [existing domain](../../src/Niobium.Identity.API.Core/AuthenticationDomain.cs)
  for the exact linked User. Require an explicitly enabled account.
  When the server has an IP, confirm one conditional update with its
  original ETag and the matching audit result. A missing ETag must never
  trigger a create. An uncertain result, cancellation or failed audit
  stops issuance. When the server has no IP the existing policy skips
  the write.
- Sign through the same domain only after those checks. Validate the
  signed output with the shared assertion parser for this App ID and
  check the exact subject before returning it. Recheck the original
  email window after signing. Delivery acceptance carries no assertion.
- Bodyless bearer validation uses the same parser and reloads the exact
  active User. It never selects an interactive handler, writes an audit
  or renews an assertion.

The [owning tests](../../src/Niobium.Identity.API.Core.Tests/InteractiveAppLoginTests.cs)
use ephemeral signing keys, the shared builder and parser, and disposable
loopback Table storage. They exercise first email use and a linked
username account, audit failures, cancellation, disabled and incomplete
rows, and rejection of a mismatched signed output. The first-use case
passes HTTP requests through the real keyed policy with an ephemeral key
and captures the Notification command in memory. It verifies the returned
assertion, rejects reuse and signs in by password to the same account.
This evidence does not establish inbox delivery or hosted acceptance.

### HTTP handling for the coordinated cutover

The [HTTP handler](../../src/Niobium.Identity.API.Core/AppLoginHttp.cs)
implements the [approved contract](https://github.com/niobium-nz/Niobium.Identity/issues/45#issuecomment-8143623386)
for `POST /applications/{app}/auth`. The local Function registers this exact route; no alternative old route. Coordinated protected consumer acceptance and actual deployment remain pending.

Supply the app from the path. Create a fresh repository lifecycle for
each interactive request with the operation token passed to the factory.
This token includes both the Functions invocation and HTTP disconnect.
Bearer validation bypasses the factory. Use UTF-8 `application/json` with a single `logins` array.
The handler limits the body to 64 KiB, checks the actual bytes even
without Content-Length and delegates complete-set validation to the
shared parser. A bearer request must have an empty body. Query parameters,
Basic, the old X-IDT header, multiple authorization fields, mixed modes
and malformed JSON fail before any login action.

| Outcome | HTTP response |
| --- | --- |
| Delivery accepted | 202 with `{"method":"email"}` |
| Supported enrolled factor required by policy | 403 with `{"method":"authenticator"}`. Resubmit all proofs together. No partial login is stored. |
| Verified interactive login | 200 and one signed assertion in the Authorization bearer header |
| Existing assertion and active account validated | 204 without a new assertion |
| Malformed request, rejected credentials, limit or unavailable dependency | 400, 401 with a Bearer challenge, 429 or 503 respectively |

Every response uses `Cache-Control: no-store`. Only a verified issuance
can attach an assertion. Shared typed repository errors propagate to
the existing Functions middleware. When a provider times out independently
of the caller, return 503 without retrying the operation. Preserve caller
cancellation, including a request aborted during an account lookup.
The [HTTP tests](../../src/Niobium.Identity.API.Core.Tests/AppLoginHttpTests.cs)
exercise actual request streams, response headers, no-effect validation,
throttling, failed delivery and cancellation.

### Shared client interoperability

The [in-memory HTTP tests](../../src/Niobium.Identity.API.Core.Tests/AppLoginClientInteropTests.cs)
use the [public app login client](https://github.com/niobium-nz/Niobium/blob/507a1ba1237169c369cb23cf58be93d7834892a9/Niobium.Channel.Identity/AppLoginClient.cs)
from `Niobium.Channel.Identity` 5.0.192. Only the test project references
the client. It uses the same `Niobium.Identity` 5.0.188 request types as
Core. The test host maps the proposed route to the HTTP handler through
ASP.NET Core TestServer. The deployed Functions host keeps its existing routes.

The client recognizes the exact email prompt, preserves the submitted
password and distinguishes rejected, throttled, malformed and unavailable
requests. A structurally valid request can exceed the server’s 64 KiB
encoded limit. The existing Platform assertion parser checks the signed
response for the configured application. Only `InteractiveAssertionVerified`
yields an assertion. The test then sends that assertion on a bodyless bearer
request. Identity checks the account again and returns an empty 204 for
an active user or a 401 for a disabled user. Neither operation renews the
assertion. Consumers still own their session, eligibility and token exchange.

## Assertion contract

Identity returns a proprietary signed JWT authentication assertion. Its
RFC 8693 subject token type is `urn:ietf:params:oauth:token-type:jwt`.
Treat OIDC discovery and public key distribution as separate deployment
questions. The [key-cutover requirements](../development/key-cutover-impact.md)
allow fresh signing material in the reviewed rollout; key rotation and
existing-data migration are out of scope.

The [Core reference](../../src/Niobium.Identity.API.Core/Niobium.Identity.API.Core.csproj)
selects the package. The checks below use its [5.0.178 assertion parser](https://github.com/niobium-nz/Niobium/blob/152ec113e6c434f7e16af75e2411b016dd0d979f/Niobium.Platform.Identity/PrincipalParser.cs)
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
   this tier. In the [5.0.178 builder](https://github.com/niobium-nz/Niobium/blob/152ec113e6c434f7e16af75e2411b016dd0d979f/Niobium.Platform.Identity/BearerTokenBuilder.cs),
   `IdentityServiceOptions.AccessTokenIssuer` supplies the issuer for the RSA
   assertion. Both issuer settings [default to `niobium.platform`](https://github.com/niobium-nz/Niobium/blob/152ec113e6c434f7e16af75e2411b016dd0d979f/Niobium.Identity/Constants.cs).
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
