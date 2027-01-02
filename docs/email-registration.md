# Verified email registration and sign-in

**Coordinated source candidate, not deployed.** The current candidate registers the typed app-scoped POST, the shared ordinary Notification broker and the existing Profile routes. The legacy deployed evidence below refers to immutable historical source. The owner-approved [trigger-only acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) retires deployed code inspection/redemption, with full isolated verification tests. Package/fixture and protected rollout are separately required; no actual new route or provider receipt is claimed.

Niobium.Identity verifies control of an email address for one logical
application. The consumer owns the browser, account selection, OAuth
transaction and any later business registration. Invoicing uses its selected
management group as the App ID. A valid Identity account can exist without a
Profile. See [examples](profile-applications.md) and
[the earlier owner decision](https://github.com/niobium-nz/Niobium.Identity/issues/17).
This guide documents the coordinated local source candidate and separates its historical deployed evidence. The [corrected shared messaging design](development/messaging-reuse.md) is mandatory; no actual route or deployment is yet accepted.

## Consumer contract

<a id="rule-email"></a>

<!-- rule:email -->
Accept any nonempty App GUID independently of Profile grants. Bind each proof to the same Login row, app and challenge. Consume with exact ETag before resolving the user. Check legacy address spelling first; reject replay. Never store readable codes or use retired deployed TEST inspection. The v2 source uses ordinary configured workload binding without a descriptor. Follow the reviewed staged Identity-first prelaunch deployment and handoff, then coordinated consumer/protected gate acceptance; never claim full cutover early. Follow shared messaging guidance.
<!-- /rule -->

1. Select a supported app from the consumer's own registered configuration and bind it to the original browser transaction. Use the shared typed client with the app-scoped `POST /applications/{app-guid}/auth`. The email request contains one exact email login entry with `credential` omitted. The response is the non-cacheable typed email delivery acceptance (HTTP 202), not an assertion, mailbox receipt or proof of a user account. No fallback to the retired route or Basic envelope.
2. For normal product sign-in, prompt for exactly six ASCII digits as a string, preserving leading zeros, and submit through the same typed client and the immutable selected app/mailbox. Only the owning verified result may continue. Denial, throttle, malformed, ambiguous or unavailable result grants no access and never reuses a consumed operation. No real code retrieval/redemption belongs to deployed CI; test these steps with captured-broker unit fixtures only.
3. Require the verified signed assertion, exact selected app/audience and active subject before any service-owned registration/exchange. Preserve the original browser/return/owner guards. Use the same ordinary mailbox presentation in both configured tiers; no TEST-only code reader or fake gate. No password enrollment/reset is introduced; #77 remains deferred.
4. The owner-approved deployed integration acceptance stops at one documented notification trigger/handoff. It does not claim login complete, provider receipt, mailbox receipt or subsequent authorization. Full first-use/returning/replay, signed result and consumer tests remain isolated local obligations.

The [immutable earlier deployed guide](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/docs/email-registration.md#consumer-contract) is historical evidence only; do not implement or invoke the retired procedure.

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
change. The [31 December release](authentication/rollout-and-acceptance.md#signing-and-delivered-code-configuration-31-december-2026) qualified the new configuration in both tiers; the later typed login route and owner-approved TEST notification trigger/handoff remain separate. The [options reader](../src/Niobium.Identity.API.Core/IdentityAPIOptions.cs)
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

Historical operator-assisted TEST inspection is retired by the owner. The [immutable former implementation](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/docs/email-registration.md#test-inspection) records its historical evidence only; do not invoke, recreate, read or redeem deployed code. The local current source removes the old readable writer and synthetic namespace generation. Existing stored rows are not migrated or inspected; exact raw historical metadata compatibility remains separate and never reads an old code/proof.

The revised deployed acceptance is initiation through documented Notification trigger/handoff only. No actual inbox, code retrieval, redemption or continued login. Full owning verification, issued assertion, role/session/consumer behavior and negative tests remain isolated local fake/captured broker obligations. A typed readiness probe sends only `null`/`{}` without address/credential and does not issue a code. The reviewed coordinated prelaunch sequence qualifies the owning Identity deployment and trigger-only handoff first, then the matching protected consumer fixtures and release gate; the staged owning deployment alone does not qualify the complete cutover. No actual provider receipt is claimed.

### Configured delivery and consumer presentation

The earlier [immutable custom sender and descriptor design](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/docs/email-registration.md#configured-delivery-and-consumer-presentation) records the previously deployed operator-assisted TEST and mailbox PROD implementation. It is historical, not an available test acceptance route.

The **local v2 source candidate** uses the same ordinary typed Notification broker composition in both tiers. The candidate retires the inactive legacy Core readable writer as well; no source publication or activation is eligible until protected consumer transition and separately reviewed native acceptance. There is no tier-specific runtime file, fixture-reader capability or presentation selected by a deployment descriptor. The [predeploy binding verifier](../scripts/verify_delivery_binding.py) still checks enabled AzureCloud tenant/subscription, exact Function attachment and named user-assigned workload, the matching active Notification queue and all expected effective ordinary Table/Notification settings. The [existing resource verifier](../scripts/check_identity_environment.py) and direct sender assignment check remain. These control-plane checks do not prove provider submission or receipt.

The [selected package verifier](../scripts/verify_identity_publish.py) requires explicit v2 mode and rejects the retired descriptor or its aliases, retains the exact source/run/job/tier/phase/package and native tool checks, and verifies the three exact HTTP triggers. The directory-only SDK preflight is not release proof. No actual new TEST/PROD package or route is claimed; coordinate consumer fixtures and continuous protected checks first. The old descriptor and reader must not be recreated to pass a check.

The owner-approved [trigger-only integration acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) verifies initiation through the expected Notification handoff, never inbox receipt or real code retrieval/redemption. Full actual code verification and downstream authorization remain isolated unit/in-memory test obligations.

### Production delivery

Follow the [production email setup guide](production-email-setup.md) for
the Azure principal, queue scope, per-app template and Resend checks.
The historical TEST deployment used Login inspection and receives no production queue grant. The new same-composition candidate must use matching TEST resources only; deployed code inspection is retired.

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

The local typed candidate [TOTP lifecycle](../src/Niobium.Identity.API.Core/TOTPLoginLifecycle.cs) establishes one operation per app and ordinary email. The opaque verifier and immutable issuance/deadline are bound to the exact row and operation. The captured Notification contains a random six-digit string; no readable code is persisted. Completion/exhaustion consumes the exact conditional version. No account is resolved before confirmed consumption; missing, unavailable, stale, conflicting or disabled state fails closed. The retained history parser distinguishes historical raw metadata without adopting or reconstructing old credentials. Existing data migration and key rotation remain out of scope.

## Local verification

Follow the [loopback Azurite setup and full test commands](development/build-and-test.md#reproduce-verification-locally). The [typed HTTP and signed repository tests](../src/Niobium.Identity.API.Core.Tests/InteractiveAppLoginTests.cs) capture the actual invented broker command in test memory, redeem via the owning typed handler, validate the signed assertion, and prove app-scoped A/B/A identity and replay rejection. [Lifecycle tests](../src/Niobium.Identity.API.Core.Tests/TOTPLoginLifecycleTests.cs) retain exact spelling, stored version, rate/expiry and failure isolation. [Repository tests](../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryBindingTests.cs) prove signed conditional Table writes and no readable credential columns. No actual service, inbox or deployed credentials are touched.

## Delivered-code lifecycle (local coordinated candidate, not deployed)

The owner-approved [app login wire contract (#45)](https://github.com/niobium-nz/Niobium.Identity/issues/45#issuecomment-8143623386),
[first-use and returning lifecycle (#46)](https://github.com/niobium-nz/Niobium.Identity/issues/46#issuecomment-8143624930),
[legacy link recovery (#47)](https://github.com/niobium-nz/Niobium.Identity/issues/47#issuecomment-8143626339) and
[delivered-code representation (#48)](https://github.com/niobium-nz/Niobium.Identity/issues/48#issuecomment-8143627554)
are coordinated changes, not an alternative live sign-in route. The local source candidate registers the new app-scoped path; no actual deployment is claimed. The
[owning lifecycle](../src/Niobium.Identity.API.Core/TOTPLoginLifecycle.cs)
uses an explicit existing-app/policy outcome, a separate supplied proof
policy and a separate supplied delivery outcome. It neither establishes
those dependencies nor authenticates a request or exposes a credential.
In the local candidate the registered typed handler creates this lifecycle per request. For one independent request,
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
