# Reuse Notification and framework typed messaging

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
Identity owns generic login/TOTP orchestration; Notification owns rendering and provider delivery; Niobium owns typed broker transport and lifecycle. Configure matching TEST or PROD resources through deployment options, not source-level tier switches. Inject test doubles in local tests; verify actual isolated TEST delivery separately. Preserve stable business and envelope identity, expiry and sensitive-data handling. Use shared capability issues rather than adding another application transport.
<!-- /rule -->

## Ownership and verified existing patterns

| Layer | Responsibility |
| --- | --- |
| Identity | Challenge issuance, login policy, generic TOTP orchestration and failure/recovery semantics. Preserve the verified account, storage and consumer contracts until the separately reviewed refactor is accepted. |
| Notification | Existing `NotifyCommand` contract, app/channel template, rendering, provider submission and delivery lifecycle. |
| Niobium | Shared typed broker registration, transport, stable envelope semantics and shared message lifetime capability. |
| Deployment | Matching per-environment transport options, workload and resource selection. No new service-specific infrastructure to hide a missing common API. |
| Tests | Isolated injected fake broker for unit tests; real matching TEST integration is a separate deployed check. |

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
The current [Identity sender](../../src/Niobium.Identity.API.Server/NotificationEmailCodeSender.cs),
`IEmailCodeSender` and [descriptor](../../src/Niobium.Identity.API.Server/EmailDeliveryDescriptor.cs)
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

The pure [outgoing notification envelope](../../src/Niobium.Identity.API.Server/NotificationDeliveryEnvelope.cs)
takes the established operation ID and the remaining duration calculated by
that immutable window for the supplied observation. The Core value is the
only deadline-arithmetic component; the Server projection rejects unavailable,
nonpositive or sub-millisecond remaining durations and does not reconstruct
the original deadline. It copies the matching explicit ID into the shared
entry without changing the composed command, preserves direct web JSON, and
supplies the exact remaining relative duration. The shared adapter owns its
finite range and downward rounding; no default lifetime is selected and no
send or schedule is inferred. The existing test-only assembly access is
sufficient to compose both internal components in
[fictional tests](../../src/Niobium.Identity.API.Core.Tests/NotificationDeliveryEnvelopeTests.cs);
no new public or friend interface is introduced. The future actual calling
lifecycle must preserve the same established ID/deadline and ordinary composed
message semantics across attempts. The scalar projection snapshots the
current body but cannot prove the provenance of its input or those durable
invariants by itself. The components are not registered or invoked by the
current application; an actual cross-assembly handoff, broker selection,
startup, delivery and end-to-end acceptance remain separate.

The combined
[fictional compatibility test](../../src/Niobium.Identity.API.Core.Tests/DeliveredNotificationCompatibilityTests.cs)
starts with already supplied invented issuance metadata in the
[versioned representation](../model-contracts.md#versioned-delivered-credential-representation---pending-coordinated-adoption),
round-trips it, derives the same absolute deadline once from the original
issuance and supplied validity, and projects the matching operation and exact
remaining duration using the existing test-only Core/Server assembly access.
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

Keep the current synthetic Login inspection fixtures and consuming
presentation guidance labeled as the existing implementation until their
reviewed migration. The approved target is a real TEST Identity-to-TEST
Notification test with one designated reusable synthetic recipient after
readiness; verify a new expected delivery independently of account creation
or returning-user behavior, which belong in controlled local tests.
Do not send current `test.invalid` inspection fixtures to a provider. A
no-address route probe, a fake broker, an accepted enqueue and mailbox
receipt are distinct evidence. Production verification remains read-only
and no-send. No such new deployed delivery is claimed here.

Before adding delivery infrastructure, use the [reuse-first review example](agent-guidance.md#rule-reuse-design):
trace the original and current login flow, both sibling call sites, exact
package behavior and real missing capability. Test actual shared composition
with a captured synthetic command, stable identity, expiry, duplicate and
failure behavior before replacement; review the consumer migration and
separate deployed TEST delivery evidence.
