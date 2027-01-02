# Reuse Notification and framework typed messaging

**Coordinated source candidate, not deployed.** The current candidate registers the typed app-scoped POST, the shared ordinary Notification broker and the existing Profile routes. The legacy deployed evidence below refers to immutable historical source. The owner-approved [trigger-only acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) retires deployed code inspection/redemption, with full isolated verification tests. Package/fixture and protected rollout are separately required; no actual new route or provider receipt is claimed.

This is the corrected owner design, not a new delivery activation. The
[existing Identity configuration and presentation](../email-registration.md#configured-delivery-and-consumer-presentation)
describes the current deployed custom sender and the separately packaged
descriptor from [#27](https://github.com/niobium-nz/Niobium.Identity/issues/27).
The earlier [#17 TEST no-send decision](https://github.com/niobium-nz/Niobium.Identity/issues/17)
and its accepted deployment evidence remain historical facts. The owner has
since approved the [#43 shared delivery design and CI acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8143531854).
Do not present the current custom path or old no-send instruction as the
required future pattern. [Identity #44](https://github.com/niobium-nz/Niobium.Identity/issues/44) tracks this guidance correction.

<a id="rule-messaging-reuse"></a>

<!-- rule:messaging-reuse -->
Identity owns generic login/TOTP orchestration; Notification owns rendering and provider delivery; Niobium owns typed broker transport and lifecycle. Configure matching TEST or PROD resources through deployment options, not source-level tier switches. Inject test doubles in local tests; verify actual isolated TEST notification trigger/handoff only, not inbox receipt or real code retrieval/redemption. Preserve stable business and envelope identity, expiry and sensitive-data handling. Use shared capability issues rather than adding another application transport.
<!-- /rule -->

## Ownership and verified existing patterns

| Layer | Responsibility |
| --- | --- |
| Identity | Challenge issuance, login policy, generic TOTP orchestration and failure/recovery semantics. Preserve the verified account, storage and consumer contracts until the separately reviewed refactor is accepted. |
| Notification | Existing `NotifyCommand` contract, app/channel template, rendering, provider submission and delivery lifecycle. |
| Niobium | Shared typed broker registration, transport, stable envelope semantics and shared message lifetime capability. |
| Deployment | Matching per-environment transport options, workload and resource selection. No new service-specific infrastructure to hide a missing common API. |
| Tests | Isolated injected fake broker for full owning and consumer tests; real matching TEST integration separately checks initiation through notification handoff. |

Use the [framework's responsibilities and registration](https://github.com/niobium-nz/Niobium/blob/9c260d0e150417006d35b238654dfc393b803179/docs/messaging.md#responsibilities-and-registration),
[contract-derived queue routing](https://github.com/niobium-nz/Niobium/blob/9c260d0e150417006d35b238654dfc393b803179/docs/messaging.md#confirmed-routing-convention)
and [body/business/envelope identity](https://github.com/niobium-nz/Niobium/blob/9c260d0e150417006d35b238654dfc393b803179/docs/messaging.md#business-ids-body-ids-and-envelope-ids).
Actual sibling examples use an injected `IMessagingBroker<NotifyCommand>`:
[Invoicing EmailFlow](https://github.com/niobium-nz/Niobium.Invoicing/blob/33c322b9135fb3fd25956a2b04d70e9211320701/src/Niobium.Invoicing.Core/Flows/EmailFlow.cs)
and [Store NotificationFlow](https://github.com/niobium-nz/Niobium.Store/blob/422020b99417f72c95ff113644aacd8827f4a398/src/Niobium.Store.Core/Flows/NotificationFlow.cs).
Both enqueue the shared typed command rather than construct a provider
client in business orchestration. The framework guidance describes
per-contract broker options and the development-only no-delivery broker:
a nominally successful enqueue does not prove real transport. Do not route
sensitive message contents through a logging fake.

The target uses the same application composition with supplied options
selecting the corresponding isolated TEST and PROD Notification resources.
The current [Identity sender](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/src/Niobium.Identity.API.Server/NotificationEmailCodeSender.cs),
`IEmailCodeSender` and [descriptor](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/src/Niobium.Identity.API.Server/EmailDeliveryDescriptor.cs)
are the implementation being evaluated for replacement, not mandatory
new templates. The separately tracked implementation must preserve
authorization and verified resource selection. See [deployment settings](deployment-settings.md)
and [environment boundary](../identity-profile-environments.md); this guide
does not change role assignments, delivery mode, runtime data or provider
configuration.

## Actual gaps and acceptance

The inspected Identity sender supplies a nominal per-message lifetime.
The shared optional relative envelope lifetime is now published and signed
at **Niobium.Messaging 5.0.184**; see the [#58 exact release evidence](https://github.com/niobium-nz/Niobium/issues/58#issuecomment-8154178260)
and [#43 dependency handoff](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8154162121).
[Identity #43](https://github.com/niobium-nz/Niobium.Identity/issues/43)
coordinates adoption with the login work. Transport expiration and credential
validity are not the same as provider receipt, later durable recovery or
successful verification. A retry cannot extend credential validity. The
Notification retry path has its own lifetime/recovery gap, recorded in
the #43 review. Keep that distinction visible rather than claim the shared
broker alone resolves end-to-end expiry.

The owning lifecycle must supply the already established per-operation identity
and original issuance instant, under [#45](https://github.com/niobium-nz/Niobium.Identity/issues/45#issuecomment-8143623386),
[#47](https://github.com/niobium-nz/Niobium.Identity/issues/47#issuecomment-8143626339)
and [#48](https://github.com/niobium-nz/Niobium.Identity/issues/48#issuecomment-8143627554).
The pure internal [established delivery window](../../src/Niobium.Identity.API.Core/EstablishedNotificationDeliveryWindow.cs)
normalizes that supplied instant, derives one absolute deadline from explicitly
supplied positive business validity, and exposes remaining time for an explicit
observation. A pre-issuance or expired observation has no valid remaining time;
an unrepresentable deadline is refused, not clamped. The caller must supply and
preserve the established operation state; this value cannot prove durable
ownership or unchanged prior writes. It never generates an ID, obtains a clock,
uses a mutable Table timestamp, stores anything, or invokes a delivery path.
The [fictional tests](../../src/Niobium.Identity.API.Core.Tests/EstablishedNotificationDeliveryWindowTests.cs)
exercise this isolated boundary. No current caller, public request, credential,
registration, application configuration or transport is changed by this value.

The pure [outgoing notification envelope](../../src/Niobium.Identity.API.Core/NotificationDeliveryEnvelope.cs)
takes the established operation ID and the remaining duration calculated by
that immutable window for the supplied observation. The established Core
window is the only deadline-arithmetic component; the Core projection rejects
unavailable, nonpositive or sub-millisecond remaining durations and does not reconstruct
the original deadline. It copies the matching explicit ID into the shared
entry without changing the composed command, preserves direct web JSON, and
supplies the exact remaining relative duration. The shared adapter owns its
finite range and downward rounding; no default lifetime is selected and no
send or schedule is inferred. Both internal components are now in the owning
Core assembly, with no new public or friend interface. The existing test-only
access permits composition in
[fictional tests](../../src/Niobium.Identity.API.Core.Tests/NotificationDeliveryEnvelopeTests.cs).
The future actual calling
lifecycle must preserve the same established ID/deadline and ordinary composed
message semantics across attempts. The scalar projection snapshots the
current body but cannot prove the provenance of its input or those durable
invariants by itself. The components alone establish no actual broker selection, startup or delivery evidence. The local coordinated implementation registers the typed owning path; actual acceptance is separately governed by the trigger-only decision.

The combined
[fictional compatibility test](../../src/Niobium.Identity.API.Core.Tests/DeliveredNotificationCompatibilityTests.cs)
starts with already supplied invented issuance metadata in the
[versioned representation](../model-contracts.md#versioned-delivered-credential-representation---pending-coordinated-adoption),
round-trips it, derives the same absolute deadline once from the original
issuance and supplied validity, and projects the matching operation and exact
remaining duration using the existing test-only access to Core.
The body and ID remain unchanged between observations, and pre-issuance,
expired and sub-millisecond observations produce no entry. The no-usable-
verifier representation preserves the same original metadata; the fixture
does not attempt delivery from it. Structural evidence or a syntactically
opaque value establishes neither proof protection nor an accepted issuance;
the actual owning lifecycle must decide and prove eligibility, persistence,
authorization and delivery. This is one nonregistered, invented composition
fixture, not an actual login, stored record, broker send or migration.

The source-subset compatibility fixture uses the producer's signed
`Niobium.Notification.Contracts` 2.0.26; its `NotifyCommand` source is identical
to the [current Notification contract](https://github.com/niobium-nz/Niobium.Notification/blob/7ba6eb7d7da104a0f552d54f712cc1f647248b5a/src/Niobium.Notification.Contracts/NotifyCommand.cs).
The separate older consumer fixture compiles that contract with its current
5.0.139 Messaging/Abstractions references and the signed
Platform.ServiceBus 5.0.142 direct parser with Azure.Messaging.ServiceBus 7.20.2. It accepts the
invented producer's unchanged JSON with or without optional type metadata
and rejects the wrong media type. The [actual Notification consumer](https://github.com/niobium-nz/Niobium.Notification/blob/7ba6eb7d7da104a0f552d54f712cc1f647248b5a/src/Niobium.Notification.Server/NotifyCommandConsumer.cs)
uses the nonblank envelope ID as its durable command identity. This local
compatibility evidence is not a full host build, shared broker send,
durable consumer execution or mailbox receipt.

<a id="unregistered-owning-delivery-adapter"></a>

### App login delivery adapter

The internal [delivered Notification channel](../../src/Niobium.Identity.API.Core/DeliveredNotificationChannel.cs)
implements the existing neutral owning lifecycle port and takes an injected
`IMessagingBroker<NotifyCommand>` and clock. The pure envelope lives beside
that port in Core, so no public contract, assembly friend or parallel producer
is introduced. Core directly references the same signed `Niobium.Messaging`
5.0.184 and `Niobium.Notification.Contracts` 2.0.26 already referenced by Server;
the current Server sender and its existing dependency remain unchanged.

The adapter receives an already supplied operation window, normalized
mailbox, application and transient six-ASCII-digit string. It does not
establish or verify proof, authorize an app, read a stored or real credential,
choose a new operation or issue a new deadline. It composes the existing
`EmailVerification` command with the same explicit operation/body/envelope
identity and original whole-minute template validity. One final clock
observation before invoking the broker determines the remaining relative
lifetime; no unavailable, expired, sub-millisecond or observed regressing
window is submitted. Normal completion means only accepted enqueue, not
delivery; broker failure without actual caller cancellation (including internal
broker cancellation) is uncertain, no duplicate attempt is made, and actual
caller cancellation remains distinct and reports only the supplied caller
token. The active host does not use this adapter. In the
[fictional capturing broker tests](../../src/Niobium.Identity.API.Core.Tests/DeliveredNotificationChannelTests.cs),
only an invented nonforwarding broker sees the exact composed entry. One
synthetic composition exercises the existing held lifecycle port and its
confirmed issuance readback, original deadline and one outgoing projection;
no actual store, account, proof, recipient or broker is consulted.

### Local delivery check on 30 December 2026

A separate local check passed messages from the
[Identity adapter](https://github.com/niobium-nz/Niobium.Identity/blob/aca06bef8a975b5a2b5ceae671b2dcebfdc65d0e/src/Niobium.Identity.API.Core/DeliveredNotificationChannel.cs)
to the [Notification consumer](https://github.com/niobium-nz/Niobium.Notification/blob/7ba6eb7d7da104a0f552d54f712cc1f647248b5a/src/Niobium.Notification.Server/NotifyCommandConsumer.cs).
One message came from an in-process app login request. The second used
another fictional app and a code issued four minutes earlier. Its queue
lifetime was six minutes. The rendered email preserved the leading zero
and the full ten-minute validity. The
[example body](../production-email-setup.md#2-find-the-correct-template-and-body)
therefore counts from issuance.

Notification used a separate template per app and persisted each accepted
submission once in Azurite. Replaying both messages produced no additional
provider requests. The check passed message bytes locally, supplied fixture
templates and simulated the provider's HTTP response. The shared TEST
queue, deployed templates and inbox receipt still require a live check.

### App login registration

The [Server registration](../../src/Niobium.Identity.API.Server/AppLoginRegistration.cs)
runs after Core registration in the coordinated cutover design. Only the
isolated tests call `AddAppLogin`. The running Functions worker continues
to select its existing packaged sender. No new route or sender is active.
The following ordinary-settings source candidate prepares the inactive
shared broker; it does not establish deployed settings or activate delivery.

Server references `Niobium.Platform.ServiceBus` 5.0.184, which brings in
`Niobium.Messaging.ServiceBus` 5.0.184 and matches the existing envelope
lifetime contract. Use the [service overload](https://github.com/niobium-nz/Niobium/blob/6c217a25f44ab896cb823dc1c93de8e48e0c26be/Niobium.Platform.ServiceBus/DependencyModule.cs)
with real transport selected explicitly. The host overload can choose a
logging broker in Development. The [typed registration](https://github.com/niobium-nz/Niobium/blob/6c217a25f44ab896cb823dc1c93de8e48e0c26be/Niobium.Messaging.ServiceBus/DependencyModule.cs)
constructs fresh options for each `IMessagingBroker<NotifyCommand>`.
Validate the same settings at startup and on each resolution. Disable SDK
send retries on this queue so an uncertain send cannot be repeated with an
outdated remaining lifetime. Notification's later recovery policy is separate.

| Ordinary infrastructure setting for each tier | Staged behavior (not activation) |
| --- | --- |
| `NotificationQueueOptions__FullyQualifiedNamespace` | [Main Bicep](../../infra/main.bicep) derives the matching Notification namespace DNS name from the existing naming convention under the same Identity stage/resource guard as the unchanged queue-scoped role. The typed broker requires its own namespace even when a default Service Bus namespace exists. It selects `notifycommand`. |
| `AzureWebJobsServiceBus__clientId` | The [Function module](../../infra/function-app.bicep) supplies the existing assigned identity's client ID, separately from the Table selector, as in [Invoicing](https://github.com/niobium-nz/Niobium.Invoicing/blob/13f05b1a7df232e363d1649bdd4f3deb5f3c5333/infra/main.bicep#L52-L65) and [Store](https://github.com/niobium-nz/Niobium.Store/blob/422020b99417f72c95ff113644aacd8827f4a398/infra/main.bicep#L52-L65). The existing grant remains on the matching queue for that same assigned identity. |

These two non-secret settings are infrastructure-owned, not GitHub
environment inputs or vault secrets. Do not supply overriding
`APPSETTING_` or `APPSETTING_KV_` aliases. The existing deployment
plan and [settings readback](../../scripts/check_identity_environment.py)
verify the matching Table and Notification names and values through one
sanitized management-metadata snapshot. The existing queue check supplies
the same namespace naming convention and attached workload. No new queue,
identity or role assignment is needed. The selected package is prepared
before provisioning, so prepackage still projects the current descriptor
without requiring the new settings. Only predeploy after provisioning or
when infrastructure is already staged requires a positive readback of the
two settings; missing/mismatched settings stop the selected-package upload.
The [synthetic predeploy fixture](../../scripts/test_identity_environment.py)
proves that a prior deployment with only Table bindings can prepare its
package, cannot pass the new predeploy check until the ordinary inputs
are present, and can then proceed through the fixture gates. This is
source-only coverage, not an actual provision or send.

The [shared factory](https://github.com/niobium-nz/Niobium/blob/6c217a25f44ab896cb823dc1c93de8e48e0c26be/Niobium.Messaging.ServiceBus/AuthenticationBasedQueueFactory.cs)
uses `DefaultAzureCredential` with the Service Bus selector. Identity rejects
interactive credentials and configured queue keys. Verify the
actual hosted principal, grant, application template and sender in each
deployment. Restart after changing the settings.

[Core](../../src/Niobium.Identity.API.Core/DependencyModule.cs) connects
the existing password handler, delivered proof policy and Notification
channel. Each HTTP operation gets a fresh repository-backed lifecycle
with its linked cancellation token. The existing worker issuance limit
remains shared. The [composition tests](../../src/Niobium.Identity.API.Core.Tests/AppLoginCompositionTests.cs)
resolve the signed broker without sending. Only a capturing double receives
a synthetic message. The [Functions bootstrap](../../src/Niobium.Identity.API.Core.Tests/EmailDeliveryCompositionTests.cs)
also checks the staged ordinary inputs in both invented tiers with and
without the held registration, resolves the typed broker only in the
held fixture, preserves the descriptor-selected sender, and never starts
the hosted process or calls a real sender. Separate fixture selectors
demonstrate the independent configuration paths. These checks did not themselves qualify the actual configuration release.
The [31 December release evidence](../authentication/rollout-and-acceptance.md#signing-and-delivered-code-configuration-31-december-2026)
now qualifies the signing and delivered-code settings in both tiers.
Coordinated client migration, writer/route activation and protected TEST
trigger-only acceptance remain separate. The former independent TEST inbox
receipt and deployed-code inspection gates are superseded by the owner’s
2 January decision. The [key-cutover requirements](key-cutover-impact.md)
do not require preserving existing material or migrating existing data.

Historical synthetic Login inspection evidence is retained for its specific
former implementation only; never invoke, recreate or read those deployed
codes. The approved current integration target is one exact configured
TEST request through ordinary Notification trigger/handoff after readiness,
with no mailbox retrieval, provider receipt or real code redemption. Full
owning and consumer account behavior belongs in controlled isolated tests.
Do not send historical `test.invalid` fixtures to a provider. Address-free
readiness, fake/captured broker, accepted notification handoff and mailbox
receipt are distinct evidence; only handoff is required for deployed CI.
Production verification remains read-only and no-send. No new deployed
handoff or provider receipt is claimed by this source documentation.
Before adding delivery infrastructure, use the [reuse-first review example](agent-guidance.md#rule-reuse-design):
trace the original and current login flow, both sibling call sites, exact
package behavior and real missing capability. Test actual shared composition
with a captured synthetic command, stable identity, expiry, duplicate and
failure behavior before replacement; review the consumer migration and
separate actual deployed TEST notification handoff evidence.

## Verify access to the existing Notification queue

The [sender module](../../infra/notification-sender.bicep) grants the Function's
user-assigned identity **Azure Service Bus Data Sender** on the existing
`notifycommand` queue. Both tiers use the same module. Keep Notification's
resource group, namespace and queue in the matching subscription. The
resource names follow the [deployment convention](../identity-profile-environments.md#azure-resource-naming).
No additional GitHub variable or queue key is required.

| Tier | Resource group | Namespace | Workload |
| --- | --- | --- | --- |
| [TEST](https://github.com/niobium-nz/Niobium.Notification/actions/runs/51853933711/job/160313408542) | `rg-niobium-notify-test` | `niobiumnotify-sb-test` | `niobiumidentity-id-test` |
| [PROD](https://github.com/niobium-nz/Niobium.Notification/actions/runs/51853874191/job/160312810340) | `rg-niobium-notify-prod` | `niobiumnotify-sb-prod` | `niobiumidentity-id-prod` |

The linked Notification deployments identify the groups and namespaces
observed on 25 December 2026. On each Identity release the
[deployment checks](../../scripts/email_delivery_resource_binding.py)
require the matching active queue and attached workload before packaging
and again before publishing. After publication the
[role check](../../scripts/check_notification_sender.py) matches the principal,
direct queue scope, exact role and absence of a condition. From the correct
Azure CLI subscription, repeat this read-only check using
`python3 scripts/check_notification_sender.py test` or
`python3 scripts/check_notification_sender.py prod`.

This prepares access only. The historically deployed TEST package used inspection, now retired by owner direction; the local v2 source candidate uses the ordinary shared broker. No readiness probe sends a message. Verify the configured route, per-app template and matching sender, then separately request one notification handoff without claiming provider or mailbox receipt.

## Request one TEST login email from CI

[The manual workflow](../../.github/workflows/request-test-email.yml)
implements the request half of [#43](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8143531854).
A passing request is the documented Notification trigger/handoff only: **receipt unverified; login not completed**. The owner-approved [#43 decision](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) does not require inbox access, real code retrieval or redemption. Keep this separate from the [deployment readiness probe](../../scripts/email_registration.py), which retries address-free requests. The new app-scoped route must be live on TEST before any dispatch.

1. Verify the reviewed TEST deployment and its public typed route, the workload's matching active TEST Notification queue access, the selected app's `EmailVerification` template and expected sender. No request may be pending or in an uncertain state.
2. In this repository's `test` environment, use the existing `CUSTOM_DOMAIN_NAME` secret, `TEST_IDENTITY_APP_ID` variable and `TEST_NOTIFICATION_RECIPIENT` secret for one approved TEST destination. Verify scope privately; exclude same-name defaults. No address, URL, app or code is a dispatch input. This local source change does not establish those values or authorize a new actual send.
3. Select protected `main` and the exact successful current-main TEST
   deployment run ID, confirm readiness and dispatch once. The local A4b
   source uses only the fixed repository's native current protected-main readback and read-only run/attempt,
   job, artifact and current TEST deployment/status metadata. The complete
   native newest-first list across fixed page numbers (bounded complete history, no response-selected target), strict UTC timestamps, exact repository and
   deployment parent URLs and owning run interval select currentness;
   opaque numeric IDs are never used as time. Recheck both lists before
   returning the selection; the manual
   environment does not create a new deployment and shares the owning
   `test-deploy` lock. The independently selected receipt archive is
   bounded and checked against native original byte digest and exact
   source/package marker. Reconfirm the identical native selection after materialization and immediately before the request. Missing or unsupported metadata refuses rather
   than trusting a typed marker or older successful run.
4. [The runner](../../scripts/request_test_email.py) first makes one
   address-free typed 400/no-store request to the selected TEST origin,
   requires the exact opaque package marker, then submits the existing
   one configured email entry and requires its exact 202/no-store prompt
   and the same marker. No retry, alternate route, code retrieval,
   redemption, mailbox check or completed login. The separate categorical
   handoff receipt binds the exact deployment and native request run and
   records receipt/login completion as false. A response mismatch after
   emission refuses; it never sends again.
[Offline request tests](../../scripts/test_request_test_email.py) replace
HTTPS with local doubles. [Native metadata fixtures](../../scripts/test_identity_handoff_native.cjs)
and [receipt archive fixtures](../../scripts/test_identity_handoff_receipt.py)
are invented only and cover failure handling, exact prompt/marker and private output. The main v2 deployment passed in both tiers, but the first native manual request stopped before notification because TEST deployment history exceeded one page. The prospective correction reads bounded complete fixed-route pages and repeats exact chronology; it needs ordinary reviewed current deployment and native handoff proof. No notification was requested by the failed run and no login or receipt is claimed. Account behavior
belongs in the separate login tests. Keep production checks read-only.
