# Verified email registration and sign-in

**Coordinated source candidate, not deployed.** The current candidate registers the typed app-scoped POST, the shared ordinary Notification broker and the existing Profile routes. The legacy deployed evidence below refers to immutable historical source. The owner-approved [trigger-only acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) retires deployed code inspection/redemption, with full isolated verification tests. Package/fixture and protected rollout are separately required; no actual new route or provider receipt is claimed.

Niobium.Identity verifies control of an email address for one logical
application. The consumer owns the browser, account selection, OAuth
transaction and any later business registration. Invoicing uses its selected
management group as the App ID. A valid Identity account can exist without a
Profile. See [examples](profile-applications.md) and
[the earlier owner decision](https://github.com/niobium-nz/Niobium.Identity/issues/17).
This guide documents the current deployed contract; the
[corrected shared messaging design](development/messaging-reuse.md) and
tracked login/delivery work identify the pending target. Do not implement
a new sender from the current procedure.

## Consumer contract

<a id="rule-email"></a>

<!-- rule:email -->
Accept any nonempty App GUID independently of Profile grants. Bind each proof to the same Login row, app and challenge. Consume with the exact ETag before resolving the user. Check legacy address spelling first and reject replay. Never store readable codes outside the current isolated TEST inspection fixture. Keep the descriptor bound to its configured workload until consumer migration. Follow shared messaging guidance for the corrected delivery design.
<!-- /rule -->

1. Select an app your service supports in this environment. Bind it to the
   original browser session and its request proof. Send
   `POST /applications/{app-guid}/email-challenges` over HTTPS with
   `Content-Type: application/json` and one field,
   `{"email":"person@example.invalid"}`. The example is synthetic. Never
   send client credentials, a profile ID, a user ID or a delivery override.
   The [challenge endpoint](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/src/Niobium.Identity.API.Server/EmailChallenges.cs)
   rejects an Authorization header, query string, body over 1024 bytes and
   duplicate or unknown fields. It sets `Cache-Control: no-store`.
   Use a bare ASCII mailbox. The current Notification destination limit is
   50 characters. Keep the address spelling unchanged through redemption.
   When an existing Login matches that spelling, Identity uses its original
   row and User ID. Otherwise it looks up or creates the address with the
   local part unchanged and the domain in lowercase.
2. HTTP 202 contains only `{"challengeId":"<guid>"}`. This confirms the request
   was accepted. It says nothing about account existence or mailbox delivery.
   Keep the ID, application and address bound to the same transaction.
   The handler returns 400 for invalid input, 404 when the App ID is
   empty or registration policy is disabled, 429 for throttling and 503
   when a dependency is unavailable. Do not issue access
   after any of these failures. Restart an expired flow with a new request.
3. Prompt for exactly eight digits, retaining leading zeros. The reviewed
   deployment presents either operator-assisted verification or a mailbox
   instruction. The existing isolated TEST deployment uses the operator
   procedure below; production sends through Niobium.Notification. Submit `POST /auth` with
   the existing Basic envelope. Base64-encode the UTF-8 representation of
   `<app-guid>|<email>:EMAIL:<challenge-as-32-hex-digits>:<eight-digit-code>`.
   Use TLS, send no query parameters, reject redirects and never log headers,
   form values or assertions. The separate `PIN:` method is still available
   for existing password users. The previous unverified email challenge stub
   and its legacy codes cannot establish an email session.
4. Require HTTP 200 and exactly one bearer assertion from the Authorization
   response header. Validate its signature, issuer, lifetime, subject and
   selected audience/application. Deny an unknown or switched app. A consumer
   must not automatically link an email to a similarly named password login.
   Reuse the signed user GUID when different login methods already point to it.
5. A first successful verification for a new Login creates the Identity user.
   The consumer can now ask for its own registration details. Invoicing checks the billing profile using
   `(App ID, verified User ID)` and can create it using its authorized
   workload. A website biller or billee without an account never needs
   to enter this sign-in flow.

## Operator setup

The [registration policy](../src/Niobium.Identity.API.Core/DeliveredLoginProofPolicy.cs)
requires an enabled worker limit of 1 to 1000 requests per minute and a
valid verification key. With those configured, every nonempty App GUID
can start a challenge and redeem it for that same app. Both steps work
without an entry in the Profile client list.
The consumer must enforce its supported App IDs and expected audience.
A successful challenge alone grants no authority to act for another user.

| Setting or resource | Scope and purpose |
| --- | --- |
| `IDENTITYAPIOPTIONS__TOTPKEY` | The #49 deployed workflow writes a supplied 32-byte key to the selected tier's vault and projects only its reference, replacing the legacy Function binding in both tiers. |
| `Login` and `User` | The existing Identity tables for this tier. No consumer application needs direct Table permissions. |
| Notification | [Identity infrastructure](../infra/notification-sender.bicep) grants each Function identity send access to its own tier’s `notifycommand` queue. [Check queue access](development/messaging-reuse.md#verify-access-to-the-existing-notification-queue) and [verify the template and sender](production-email-setup.md) before activation. |

Use [the approved environment map](identity-profile-environments.md). Check Key Vault resolution and deploy the corresponding
consumer. Adding a logical app requires no Identity deployment.
The [registration check](../scripts/email_registration.py) checks setting
names and the public rate limit. The [generic vault hook](../infra/scripts/SetKeyVaultSecrets.ps1)
checks the exact tier's references before any write, refreshes after writing
the managed inputs and requires resolved references. If the host reports an
active version, it must match the write receipt. If the host omits that
version, the hook checks the unique latest enabled vault receipt instead;
that fallback is not proof of the version in use by a running worker.
The old deployed writer initialized `EMAIL-VERIFICATION-KEY` when absent;
the new writer never reads or deletes it. If the supplied key differs,
outstanding proofs made under the previous material no longer validate.
See the [owner handoff](development/key-cutover-impact.md).

### Delivered-code key migration

[Issue #49](https://github.com/niobium-nz/Niobium.Identity/issues/49)
separates the configuration rename from the coordinated login protocol
change. The [31 December release](authentication/rollout-and-acceptance.md#signing-and-delivered-code-configuration-31-december-2026) qualified the new configuration in both tiers; the later login route and actual TEST mailbox delivery remain separate. The [options reader](../src/Niobium.Identity.API.Core/IdentityAPIOptions.cs)
accepts `TOTPKey` and temporarily accepts the deployed `EmailCodeKey`.
Either name can supply the same 32-byte value. If both names are present,
the values must be identical. Conflicting bindings stop startup with a
fixed diagnostic. Missing or invalid material leaves delivery disabled.
The [delivered proof policy](../src/Niobium.Identity.API.Core/DeliveredLoginProofPolicy.cs)
owns one issuance budget per worker. The current email handler and the
app-scoped operation factory resolve the same singleton. Operation identifiers,
Login rows, attempts and codes stay local to the individual request or row.

The [host tests](../src/Niobium.Identity.API.Core.Tests/TOTPKeyOptionsTests.cs)
use the standard environment provider with isolated synthetic inputs. They
exercise a pending challenge under the old name, identical overlap, the
new name and rollback. This stage preserves the existing challenge format.
The tests also check the six-digit proof separately for email and a
synthetic SMS Login, including rollback and rejection across kinds.
No SMS sender or new production route is registered. The shared verifier
binds each proof to the app, kind, Login and issuance. A future
channel-specific key would require separate justification and scope
approval. Do not introduce one or key-rotation machinery here.
Authenticator enrollment, password verification and assertion signing
remain separate.

1. Confirm that the compatibility reader is present in the target. The legacy
   email deployment script used `IDENTITYAPIOPTIONS__EMAILCODEKEY`. The
   new [deployment hook](development/deployment-settings.md) is the sole
   writer of `IDENTITYAPIOPTIONS__TOTPKEY`; the registration script now
   checks setting names and the public rate limit only.
2. Before the reviewed deployment, supply independent, canonical Base64
   encodings of 32-byte keys through the TEST and PROD GitHub environments.
   Both map the same name into their own Publish job:

   ```yaml
   APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY: ${{ secrets.APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY }}
   ```

   Newly generated keys are acceptable. Never share a key between tiers.
   Do not supply values in an issue or deployment log. The deployment must
   reject absent or malformed inputs before any managed secret write.
3. Provision the changed settings through the existing reviewed path in TEST
   first: replace the old Function setting with the sole new reference to
   `IDENTITYAPIOPTIONS--TOTPKEY`. A code-only Publish against the old
   binding is not an initial cutover. Both Publish paths stop before managed
   writes if a legacy alias remains, or if the new reference does not match
   this tier. The web/site provisioning module retains existing app
   settings by default. Removing a name from the Bicep input does **not**
   remove it from an existing Function App. At the first cutover, check
   the exact target's reference names and targets, without reading values.
   Retire only the confirmed obsolete Function setting; do not delete its
   vault secret or disable app-setting retention globally. A new reference
   can report `SecretNotFound` until this hook creates the new target. Treat
   the cutover as a maintenance interval, not evidence that login works.

   The earlier, unencrypted TEST deployment rejected an empty passphrase
   setting. Both tiers now require a reference for the matching encrypted-key
   passphrase. Do not remove it. Use the current [signing
   settings](development/deployment-settings.md#test-signing-and-password-settings).
   The [first TEST cutover](https://github.com/niobium-nz/Niobium.Identity/pull/75#issuecomment-8234882457)
   and [initial PROD refusal](https://github.com/niobium-nz/Niobium.Identity/pull/75#issuecomment-8242019671)
   record the observed failures; the operator retired the one confirmed
   obsolete Function setting, not the old vault secret, before the unchanged
   reviewed production retry. The hook then writes the configured
   inputs, refreshes, and verifies each reference. Verify a fresh delivered
   proof using the authorized TEST fixture; source checks do not qualify a tier.
4. Repeat configuration readback on the separately authorized PROD release;
   do not send a real message as a smoke test. Do not enable conflicting
   aliases. Different material invalidates older outstanding proofs; the
   user must request a fresh code under the normal rate and attempt rules.
   No rotation, legacy vault deletion or existing `Login`/`User` migration
   is part of this change. Reverting source does not restore the former
   material. Retiring the reader's compatibility alias is independent of
   retiring the old deployment writer.

### TEST inspection

This is the current operator-assisted deployment and its existing consumer
fixtures, not a requirement for the corrected design. The
[approved shared delivery target](development/messaging-reuse.md) replaces
no-send-only acceptance with separately verified TEST delivery after the
tracked migrations; no change is active yet.

After publishing, the [TEST route check](../scripts/email_registration.py)
sends only JSON `null` or `{}` to the TEST host. It checks rejection of bad
input, an empty App ID and the `no-store` response. A fresh random
application GUID must reach address validation, which also requires a working
verification key. These requests cannot issue a code or create an account.
Production does not run this check. If the native TEST route still returns a
server failure after its bounded attempts, it may report recent 15-minute
counts of only the fixed startup failure categories from the application-centric
`traces` and `exceptions` tables of the existing TEST Application Insights
component through the exact resource-scoped Azure Monitor Logs query API,
using the existing CI login and permissions. The deployed component uses
this schema; the workspace table names were not accepted by its endpoint.
These are component observations, not exact-run causal evidence. It does not return raw traces,
exceptions, settings, identifiers or event bodies, request new access, or
treat an empty/unavailable aggregate as readiness. The original route failure still fails the deployment. Any terminal route refusal (including 404 and 502) also requests
the current exact TEST Function's management-plane function inventory (CLI
projects names only and reports presence/absence of the expected challenge
trigger from fixed categories), compares only the documented `/api` default
prefix with the same no-address probe, and the same aggregate can identify
known Functions host indexing messages. It also requests only the expected
indexed challenge trigger route/method/authorization/disablement and reads the
exact same TEST app's AzureCloud default hostname; only the same empty body and
root/default-prefix routes are compared on that validated host. The report
contains fixed categories plus HTTP status/no-store, no returned hostname, URL
or content. None proves original route readiness. The native
no-address smoke checks a three-minute monotonic observation budget between
bounded requests, but still requires the original root route, all exact status
codes and no-store with no late success. After packaging, the deployment workflow verifies
the selected ZIP contains the expected root-prefix host configuration,
.NET isolated worker index and all four existing required function entries,
including the exact challenge trigger. It refuses a missing or different
required route manifest before upload and repeats validation at predeploy.

The approved TEST host uses the same verification and identity rules.
It never invokes Notification or Resend for sign-up. The operator retrieves
only the requested row in `niobiumidentitystdtest`, table `Login`, partition
`60|<app-guid>`. For an ordinary email, check the original spelling first.
If that row does not exist, use the address with the domain in lowercase.
For reserved generated addresses use only `synthetic|<email>`.
Read `TestEmailCode` privately and enter it in the original UI. The code
cannot be obtained through a public HTTP response. The runtime selects delivery from the explicit packaged descriptor described
below. The deployed operator-assisted package selects existing fixture keys
and readable inspection. That package must match the configured workload.
Keep that workload restricted to the TEST data account. Neither a request
nor a setting called `TEST_ENVIRONMENT` can enable inspection.

The [Invoicing TEST workflow](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/.github/workflows/azure-deploy.yml)
uses the existing Actions OIDC identity on separate candidate and trusted
runners. Its [Bicep assignment](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/infra/test-login-reader.bicep)
takes `deployer().objectId` and grants **Storage Table Data Reader** on
the TEST Login table. The deployer must be able to create that assignment.
Azure RBAC permits reads of the entire table. The [fixture reader](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/test-support/SyntheticLoginReader.cs)
requests only the fresh synthetic keys it generated. The assignment conveys
no write permission, no User or Profile access and no production data access.
Review other permissions separately and keep real credentials out of TEST.

The Invoicing runtime needs no direct Table access to Identity. The check
needs no extra Azure client, storage secret, mailbox or GitHub environment.
Invoicing's `TEST_NOTIFICATION_RECIPIENT` remains an invoice-test fixture.
It receives no registration codes. Do not put a code in a log, screenshot,
chat or test report.

Only generated TEST addresses of the form
`<three lowercase ASCII letters>-<32 lowercase hex digits>@test.invalid`
use `synthetic|<email>`. Candidate tests use `ivc-` and the independent
suite uses `ivt-`. Ordinary email logins cannot contain the separator.
Production uses ordinary email keys. The browser submits only the address.
Review retention of synthetic accounts and profiles with both service
owners. Ordinary invoice notification tests use their existing recipient.

### Configured delivery and consumer presentation

The custom adapter and packaged descriptor below describe the current accepted
implementation. Review [the shared messaging target](development/messaging-reuse.md)
before extending either; these are not a reusable framework standard.

The same runtime creates and verifies challenges in both tiers and invokes
the configured delivery adapter only after a successful existing conditional
persist. The adapter does not decide Login keys, the verification policy,
user identity, credential lifetime or authorization. The operator-assisted
adapter completes without sending a message; the mailbox adapter retains
the existing Notification command and managed identity. Pending challenges,
stored keys, readable TEST fixture fields and production non-readable proof
formats are unchanged. There is no Login migration. The TEST queue grant
prepares the shared sender without changing the current TEST login path.

The source [per-tier non-secret descriptors](../config/email-delivery) are
reviewed deployment configuration. Existing native deployment inputs select
one descriptor in the [prepackage hook](../azure.yaml), binding it to the
existing Function's independently verified non-secret workload client ID. The
read-only metadata check requires the enabled AzureCloud account to match the
configured tenant/subscription before reading resources. It confirms the
existing infrastructure declaration of a system-assigned identity plus exactly
one user-assigned identity, verifies that user-assigned attachment against its
named resource, client and principal, and checks the matching active
Notification queue in each tier. The delivery descriptor uses the
user-assigned workload. After deployment, verify the [direct sender
assignment](development/messaging-reuse.md#verify-access-to-the-existing-notification-queue).
A package check alone cannot prove effective access or delivery.
The .NET project copies the projected file as `identity-email-delivery.json`.
On POSIX the projection explicitly sets mode `0644` on this one non-secret
file before atomic replacement: a deployment worker is not the packaging
account. The deployment checks the selected ZIP for a regular file with that mode
and the exact projected bytes. A missing descriptor fails deployment.
Local .NET publish does not require one.
This corrects the observed TEST startup access-denied errors on this file;
normal private key, secret and other file modes are not changed.
The predeploy hook repeats this metadata binding without rewriting the descriptor.
A refused projection reports only its fixed check category (deployment input,
metadata read/match or descriptor selection/output); it never prints response
values, resource identifiers or provider error text.
This hosted packaging path expects existing matched resources (as in the current
TEST and PROD); a first new environment is provisioned separately by its normal
reviewed infrastructure process. There is no new appsettings write, infrastructure
provision or secret projection required for this change. The worker checks the packaged client ID against the configured workload.
A missing, mismatched or ambiguous descriptor fails startup when a workload
is configured. Deployment validates the package against the selected tier.
Local tooling without a hosted
descriptor has no configured delivery adapter and cannot gain an isolated
inspection capability from mutable configuration. After packaging, remove
the generated untracked descriptor before running a non-hosted local app.

The supported presentation hints for consuming services are **operator-assisted**
and **check-mailbox**, selected from their reviewed, matching deployment
configuration. These are display instructions only: they confer no
authorization, cannot select the Identity runtime adapter, and carry no
verification material. Do not guess delivery from an issuer hostname or
provide a new public endpoint solely for this hint.

The [standing TEST direction](pr-approval-handoff.md#standing-test-direction)
applies to legitimate testing without individual owner approval. The existing operator-assisted mode is
chosen for this deployment. The approved [corrected design](development/messaging-reuse.md) requires a real isolated TEST delivery test; this is pending implementation and consumer migration.

### Production delivery

Follow the [production email setup guide](production-email-setup.md) for
the Azure principal, queue scope, per-app template and Resend checks.
The current TEST deployment uses Login inspection and receives no production queue grant. The corrected design must use matching TEST resources only.

The approved production Identity host uses its managed identity to send
`NotifyCommand` to `niobiumnotify-sb-prod.servicebus.windows.net`, queue
`notifycommand`. The template tenant is the requested logical App GUID. The
channel is `EmailVerification`. In the Invoicing example this tenant
is the management group GUID. Invoice notification uses the biller GUID
for a different template. Configure a verified sender, the application
name and a template with `{{VERIFICATIONCODE}}` and `{{VALIDITYMINUTES}}`
in the body. Use a subject such as “Verify your email”. Keep codes out of
subject lines, telemetry and delivery identifiers. The
[example body](production-email-setup.md#2-find-the-correct-template-and-body)
explains when the code expires and what to do with an unexpected email.

The message ID is derived from the challenge GUID and has a ten-minute
queue lifetime. Restrict broker, delivery record and provider access because
the message body necessarily includes a short-lived credential. An enqueue
acknowledgement does not confirm final delivery. Production smoke testing
must not send live codes or create test users.

## Storage, limits and recovery

### Existing email accounts

Older Login keys preserved domain casing. For example, when the submitted
address is `person@EXAMPLE.COM`, both challenge operations check that
exact row before `person@example.com` within the same app. If the first row
exists it wins, even if the account is disabled or the proof is invalid.
Neither operation merges accounts, moves rows or retries another record
after authentication fails. New ordinary accounts use the lowercase domain
and share a resend limit across domain spellings. An older mixed-case row
requires the original spelling. These are bounded key lookups. There is
no case-insensitive partition scan or automatic migration.

### Challenge lifetime and recovery

The [Login model](../src/Niobium.Identity.API.Core/Login.Email.cs) stores
one active challenge per app and address. The code is random and verification
uses an HMAC bound to the app, address and challenge. A pending new Login
has an empty User ID until verification. A fresh code supersedes the previous
one. Each code expires ten minutes after issuance. Five failed attempts
exhaust it. Resending an outstanding code requires a minute. A successfully consumed
challenge allows a new sign-in immediately. Five sends per hour per address
and app are allowed. The deployment also limits requests to 30 per minute
per worker process. A caller can select different App IDs, so per-app limits
alone do not bound traffic to one mailbox. Account for this and for scale-out
when setting upstream rate limits. Monitor failed Notification deliveries for
apps without a configured template.

The sender runs after the Login write. A failed enqueue can leave a pending
row and consume a send attempt. Respect the resend limits before retrying.

Each active challenge attempt updates the exact ETag before Identity can
resolve a user.
Success or exhaustion clears the verification proof and the TEST code.
An untouched expired value cannot authenticate and is replaced at the next
request. Production Login stores no readable verification code. A partial
write can be completed after another verified request for the same app and
mailbox. Create-only inserts and a matching registration ID prevent overwrites.
Missing or disabled users fail closed. See the [storage tests](../src/Niobium.Identity.API.Core.Tests/EmailRegistrationTests.cs)
and [email handler tests](../src/Niobium.Identity.API.Core.Tests/EmailLoginRequestHandlerTests.cs).

## Local verification

Follow the [loopback Azurite setup and full test commands](development/build-and-test.md#reproduce-verification-locally).
For the registration subset, run from the root using .NET 10.

```sh
IDENTITY_AZURITE=true dotnet run --project src/Niobium.Identity.API.Core.Tests -c Release -- --filter "FullyQualifiedName~EmailRegistrationTests"
```

The [registration tests](../src/Niobium.Identity.API.Core.Tests/EmailRegistrationTests.cs)
call both HTTP handlers in process. They request a code, read the generated
Login key directly, redeem the code and validate the signed assertion with
an ephemeral key. The same address under two apps produces two users.
Returning to either app preserves its user. A mismatched app or replay
cannot obtain an assertion. The test checks that the code is cleared and
no message is sent. It creates and removes isolated local tables. Deployed
host routing, Azure permissions and production delivery require separate
verification.


## Held delivered-code lifecycle (not the current registered path)

The owner-approved [app login wire contract (#45)](https://github.com/niobium-nz/Niobium.Identity/issues/45#issuecomment-8143623386),
[first-use and returning lifecycle (#46)](https://github.com/niobium-nz/Niobium.Identity/issues/46#issuecomment-8143624930),
[legacy link recovery (#47)](https://github.com/niobium-nz/Niobium.Identity/issues/47#issuecomment-8143626339) and
[delivered-code representation (#48)](https://github.com/niobium-nz/Niobium.Identity/issues/48#issuecomment-8143627554)
are coordinated changes, not an alternative live sign-in route. The current
registered email challenge and existing policy remain unchanged. The held
[owning lifecycle](../src/Niobium.Identity.API.Core/TOTPLoginLifecycle.cs)
uses an explicit existing-app/policy outcome, a separate supplied proof
policy and a separate supplied delivery outcome. It neither establishes
those dependencies nor authenticates a request or exposes a credential.
The application does not register this path. For one independent request,
`TOTPLoginLifecycle.ForRepository` composes the [operation store](../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryStore.cs)
with the existing shared table factory and cancellation token. Discard
the lifecycle after that request, even if it ends before a write. The
[repository adapter](../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryOutcomeAdapter.cs)
requires semantic failures and single-attempt writes. It uses full
`RetrieveAsync` reads for exact Login and User keys, create-only inserts
and exact-version sparse merges. This preserves missing legacy columns
that a typed projection can silently default. A provider read timeout
means unknown. Caller cancellation still propagates.

The [delivered proof policy](../src/Niobium.Identity.API.Core/DeliveredLoginProofPolicy.cs)
owns the worker permit and shared key source. A new issuance generates
a private operation ID and a uniformly sampled six-digit string. Preserve
leading zeros. The existing HMAC verifier binds the exact partition, row,
operation and code. Compare in fixed time. Store only the verifier in the
versioned credential, then remove it on consumption or exhaustion. The
[round-trip tests](../src/Niobium.Identity.API.Core.Tests/DeliveredLoginProofPolicyTests.cs)
exercise the shared command, a capturing broker and disposable Table rows.
The legacy route keeps its existing wire format until the coordinated
switch. The separate TOTPKey setting transition allows fresh independent
material per the [owner decision](development/key-cutover-impact.md).
An authenticator enrollment never uses this key.

The store boundary distinguishes positively confirmed missing, exact
present and unknown reads, and positively confirmed, rejected and
unknown conditional writes. Try the exact original spelling first and
only fall back to its normalized spelling after confirmed absence.
Unknown, malformed or contradictory readback stops the operation.
The [semantic dictionary fixture](development/repository-contracts.md#isolated-semantic-dictionary-qualification-for-held-delivered-lifecycle)
checks raw field presence and typed outcomes. Check the host's actual
factory and all affected callers under #40 and Niobium #61 before
registering this flow.

The held domain stores the existing versioned `Credentials` representation
only after a positively admitted existing policy and confirmed exact
create/conditional write. It reads the exact winning record before using
the separate delivery dependency, retains the original ten-minute
validity window, and keeps the established per-app/address five-send
hourly budget and outstanding one-minute delay. Five negative attempts
remove the usable verifier without clearing the delay. A confirmed
winning successful-proof write removes the verifier and the delay but
retains the send budget. An inactive value or zero attempts alone is
never evidence of successful proof. An unknown enqueue or conditional
outcome is not retried here. Legacy or absent-format values can only be
considered for a later new issuance with a positive, exact row/version
migration preparation preserving the existing budget; no legacy proof is
accepted, no absence or prior send budget is inferred from a supplied
null/default, and unsupported/malformed values remain unresolved. A newly
established issuance cannot reuse the positively observed prior operation
identity; the existing proof policy must also provide a fresh unique
operation identity. A malformed legacy attempt count or noncanonical,
whitespace-padded or wildcard version cannot authorize conditional work.

Only the exact successful consumption winner can proceed to an active
User candidate after a matching consumed readback with a changed version.
A known existing nonempty reference is never replaced. An old pending
reservation remains pending until its exact matching, non-disabled User
and conditional link are established. New unlinked first use creates a
candidate only after confirmed proof, uses create-only User and exact
conditional link operations, and checks the resulting link/User. In the
unregistered store contract the caller passes the exact observed Login
snapshot to conditional reserve/link and scoped User creation, not a
new authority decision. Each new Login/User create receives a separate
explicit UTC `Created` observation from the same supplied clock just
before the attempted effect, not a renewed issuance instant or a Table
service timestamp. The independently read new row must retain that exact
creation observation before delivery or a User candidate (including the
final read after link). Retain any already positive exact UTC creation
observation across subsequent same-row reads, without interpreting null
as physical absence or accepting an offset-only change as identical.
New rows omit legacy markers. Only a matching existing reservation
may carry its marker. A candidate can remain unlinked if creation
commits and the link fails. Keep such rows out of linked-account counts
and preserve them for retention review. Never delete or adopt a candidate
after a timeout. A fresh verified attempt must retain a committed ID. Known missing/disabled exact linked Users
are denied; unknown or contradictory User evidence remains unavailable,
never an alternate account. Observe the immutable original deadline and
cancellation before candidate allocation and each further conditional
side effect, after awaited evidence, and before returning a candidate.
Completion is only a candidate outcome,
not an assertion or a final authenticated/authorized result. The existing
owning application, active-user decision, other proof/policy requirements,
mandatory audit and issuance boundary must be independently integrated
and qualified before any actual use. The [held interactive coordinator](authentication/authentication-contract.md#held-owning-interactive-coordination---candidate-only)
retains this same private window across the supplied policy and audit
outcomes and cannot return an interactive candidate after expiry. Nothing here changes the current
registered route, delivery provider, test inspection, storage model,
registration/authority, audit, or assertion issuance.

The [strict invented lifecycle fixtures](../src/Niobium.Identity.API.Core.Tests/TOTPLoginLifecycleTests.cs)
exercise unknown/malformed/confirmed-absent lookup, app-scope/policy
refusal, exact fixed-window and resend accounting, conditional readback,
interleaved workers with one winner, first-use/returning candidates,
expiry/replay/exhaustion, interrupted writes, legacy reservations and
cancellation. These are nonregistered, local fictional dependencies only;
they do not prove actual proof verification, durable read/write
admission, hosted authentication, mailbox delivery or migration.

The [repository binding tests](../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryBindingTests.cs)
run the same lifecycle against unique, disposable Login and User tables
on [loopback Azurite](development/build-and-test.md#reproduce-verification-locally).
Only table names are redirected. The shared repository and SDK perform
the conditional writes. Tests interrupt consumption, User insertion and
linking before submission and after the emulator acknowledges each write.
They check the stored link, replay, retry, competing requests, retained
creation timestamps, disabled and missing accounts, and pending
reservations with fresh credentials. Approval of a proof and delivery
are simulated. The held implementation cannot use certain historical row
shapes without the [earlier migration preparation](model-contracts.md#preparing-historical-email-rows).
That preparation is now out of scope; no existing-data migration is a
release requirement. Keep fail-closed behavior, retire incompatible
writers through the reviewed transition, and qualify the new normal flow
without assuming existing rows have been rewritten. Hand any unresolved
legacy-row limitation to the owner in the
[key-cutover handoff](development/key-cutover-impact.md).
