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

The inspected Identity sender supplies a per-message lifetime that the
published shared typed broker does not yet expose equivalently.
[Niobium #58](https://github.com/niobium-nz/Niobium/issues/58) tracks that
common capability; [Identity #43](https://github.com/niobium-nz/Niobium.Identity/issues/43)
coordinates adoption with the login work. Transport expiration and credential
validity are not the same as provider receipt, later durable recovery or
successful verification. A retry cannot extend credential validity. The
Notification retry path has its own lifetime/recovery gap, recorded in
the #43 review. Keep that distinction visible rather than claim the shared
broker alone resolves end-to-end expiry.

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
