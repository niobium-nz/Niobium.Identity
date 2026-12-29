# Reuse Niobium repository and failure contracts

The service owns business identities, transitions and HTTP decisions, not a
second persistence framework. Read the shared
[domain data-access guidance](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/docs/domain-data-access.md),
[StorageTable contract](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/Niobium.Database.StorageTable/README.md)
and [shared HTTP failure boundary](https://github.com/niobium-nz/Niobium/blob/9c260d0e150417006d35b238654dfc393b803179/Niobium.Platform/README.md#unhandled-repository-failures-at-the-http-boundary).
These are references to inspected shared source, not instructions to assume
a later framework version is installed. [Identity #41](https://github.com/niobium-nz/Niobium.Identity/issues/41) tracks this documentation correction.

<a id="rule-repository-reuse"></a>

<!-- rule:repository-reuse -->
Trace the actual resolved repository package and its method-level failure contract before adding persistence or catches. Reuse shared retrieval and failure handling when equivalent; absence requires positive missing-row evidence, not an unavailable table or denied storage. Preserve deliberate business responses, conditional writes and cancellation. Adopt semantic failure reporting explicitly only after verifying every affected flow and uncertain mutation outcome.
<!-- /rule -->

## Current Identity and the shared gap

The [current project declarations](project-inventory.md) pin
Platform.StorageTable 5.0.182 and Platform.Identity and Platform.Functions
5.0.178. The [December package record](../framework-package-upgrade-2026-12.md#compatibility-only-package-baseline)
identifies the corresponding signed graph and
[Database.StorageTable 5.0.182 source](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/Niobium.Database.StorageTable/CloudTableRepository.cs).
With semantic failure reporting disabled, inherited `RetrieveAsync`
continues to return an entity or null from the existence-aware SDK call. It wraps a thrown
`RequestFailedException` in `HttpRequestException`, preserving the HTTP
status code and original inner exception. This does not make every query
and write follow the same wrapper: inspect each method and its actual
adapter. In particular the legacy query propagates native failures.
At the raw storage/repository boundary, an ambiguous SDK or transport 404 is
not confirmed entity absence.

[ProfileRepository.FindAsync](../../src/Niobium.Identity.API.Core/ProfileRepository.cs)
currently uses an exact-key enumeration introduced to distinguish a missing
table from a missing entity in the consumed adapter. Its successful empty
query establishes missing-row evidence, whereas storage failure does not.
The [missing-table endpoint regression](../../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
requires 503, not a missing Profile. This compatibility workaround remains necessary while semantic failure
reporting is disabled. The temporary dispatch in `FindAsync` now selects
inherited strict retrieval when the actual factory reports semantic mode;
the legacy host still executes the existing exact-key query. Do not add a
new repository adapter. Remove this transition only after the whole host
can adopt the shared contract safely.

[Niobium #57](https://github.com/niobium-nz/Niobium/issues/57) tracks the
equivalent shared retrieval behavior. [Niobium #60](https://github.com/niobium-nz/Niobium/issues/60)
tracks method-level failure guidance. [Identity #40](https://github.com/niobium-nz/Niobium.Identity/issues/40)
must adopt the verified shared operation after the
[package/consumer handoff](https://github.com/niobium-nz/Niobium/issues/61).
The compatibility-only package baseline did not enable this operation.
The application preparation below changes the typed failure handling and
tests, not the configured mode or authority registration. It does not
constitute the handoff or close either adoption issue.

## Public Profile HTTP contract is a separate boundary

Do not confuse raw provider errors with an actual response from the public
Profile API. The owner-approved
[Identity #42 public contract](https://github.com/niobium-nz/Niobium.Identity/issues/42#issuecomment-8143522130)
requires a received Profile GET 404 to mean Missing (or null for the
nullable client), without interpreting a marker or body. A route-generated
404 follows that same public contract; route health belongs in deployment
verification. That is a consumer response decision, not a new authorization
or write permission. Denial, conflict, failure without a response, typed
dependency failures and conditional write results remain distinct.
A missing underlying storage table remains a service failure and must not
be converted into a public missing-row response.

The signed shared Profile 5.0.186 client supports this status-only behavior.
Follow the [coordinated server rollout](../profile-applications.md#reading-and-creating-a-profile):
qualify the downstream consumer with the old marked server first, then
deploy the server marker-removal change. This separate public response
contract does not enable repository semantic mode or establish #40/#61
acceptance.

## Failure handling and adoption

| Observed outcome | Service responsibility |
| --- | --- |
| Confirmed absent row | Apply the deliberate domain/API missing-entity contract. |
| Conditional insert/update conflict | Preserve the existing conditional and ETag semantics; do not turn a conflict into an unconditional write. |
| Dependency failure, missing table or forbidden storage | It is not evidence of a missing entity or caller-authentication failure. Use the applicable dependency/error boundary. |
| Cancellation, lost acknowledgement or partial mutation | Preserve read cancellation and reconcile what actually happened to a mutation; do not infer that a failed HTTP request means no write. |

The shared opt-in support is recorded in
[Niobium #42](https://github.com/niobium-nz/Niobium/issues/42) and
[Niobium #48](https://github.com/niobium-nz/Niobium/issues/48).
The StorageTable 5.0.182 contract makes `RepositoryFailureException` and
its whole-operation write evidence available through explicit
`ReportSemanticFailures` adoption. It is default-off, changes mutation
retry behavior, and must be checked against the exact resolved adapter and
actual HTTP host. The shared HTTP middleware handles unhandled typed
dependency failures at the response boundary. It does not authorize a
caller, reconcile an uncertain write, or replace deliberate business
decisions. Follow the shared documentation for the exact version instead
of copying its status mappings into Identity.

Before changing this consumer, inspect the old operation, callers, package
source and shared extension, record the resolved graph and verify present
row, absent row, missing table, unavailable/denied storage, cancellation,
conditional writes, existing field spelling and ETag behavior with
disposable adapter fixtures. Keep authorization before storage and preserve
existing keys. [Build and package checks](build-and-test.md#upgrade-framework-dependencies)
and [reuse-first review](agent-guidance.md#rule-reuse-design) govern the
handoff.

## Active caller preparation before semantic mode adoption

The [current signed audit composition fixture](../../src/Niobium.Identity.API.Core.Tests/CurrentAuditRepositoryModeTests.cs)
qualifies the existing `Authenticator` and `AuthenticationDomain` audit with
actual signed StorageTable repository/SDK behavior in ordinary off and isolated
semantic-on modes. Both local fixture clients deliberately use zero SDK retries;
this does not claim the configured legacy client has that retry setting. It uses only invented non-forwarding HTTP responses, a strict
mock login handler and a fixed nonusable token placeholder, with no actual
credential validation, assertion issuance, host registration, provider, or
external network. In these separate fixtures the existing selected User is
read twice, the audit sends one exact conditional update preserving the
selected User data and changing the audit IP, and the response placeholder is
not exposed before the write outcome. Confirmed stale or uncertain writes
and cancellation do not produce an assertion response or repeat the write.
The local proof does not activate semantic mode, qualify the configured
normal host, alter authorization, or establish whole-caller #40/#61 closure.

The signed 5.0.182 adapter is available at the compatibility baseline.
`ReportSemanticFailures` remains **off** for the registered application.
Only isolated fictional factory fixtures select its typed behavior. Do
not turn the option on, replace the retained authority binding, change
credentials or modify deployed configuration as part of these tests.
The final host-wide activation still depends on separately verified
configuration normalization under Identity #36/#37 and whole-caller
qualification under [Niobium #61](https://github.com/niobium-nz/Niobium/issues/61#issuecomment-8143526465).
The public Profile marker migration under
[#42](https://github.com/niobium-nz/Niobium.Identity/issues/42#issuecomment-8161609926)
is separately completed: the signed 5.0.186 Profile client and Invoicing
#193 old-server candidate/trusted TEST 143/143 preceded Identity #53
normal TEST/PROD, then the exact post-retirement Invoicing TEST
[52361591561](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/52361591561)
passed 143/143. The [public status-based contract](../profile-applications.md#reading-and-creating-a-profile)
does not imply the internal legacy repository lookup or whole-host
semantic mode has migrated.

| Active caller | Preparation and required evidence |
| --- | --- |
| Profile GET and merge pre-read | The transition uses the inherited strict point operation only when the real factory reports semantic mode; the existing legacy lookup remains otherwise. Present rows, confirmed absence, missing-table/access/dependency failures and cancellation remain distinct. |
| Profile conditional writes | Only a typed `AlreadyExists` from create-only or `StaleVersion` from conditional update with whole-operation `NotCommitted` evidence becomes the deliberate 412. Other typed failures reach shared middleware, including ambiguous race-time missing storage. Keep the old legacy catches pending actual mode activation. |
| Email request, verification and pending link recovery | The existing strict conditional writes recognize only the expected, confirmed uncommitted typed rejection. A read dependency failure or an uncertain write propagates; do not send, retry, resolve a different User or return a successful proof after it. Existing exact pending-record readback still applies on a confirmed User already-exists rejection. Legacy SDK/HTTP predicates remain until the actual migration. |
| Password handler | A typed storage failure propagates instead of becoming an invalid credential. The successful read and credential contract are unchanged. |
| Authentication domain and final audit | Prepare the assertion response only after the required audit write completes. Carry the available request cancellation through the User read and audit persistence; an uncertain audit outcome produces no credential output. The preexisting login-handler interface has no cancellation parameter; that contract remains separate from this repository migration. |
| Shared Functions HTTP boundary | The actual normal host must resolve the shared ErrorHandlingMiddleware adaptor. An isolated adaptor invocation must produce fixed sanitized 503 for a typed failure before response start, preserve failure kind/outcome on cancellation or a started response, and pass non-HTTP failures through. |

Current Core registration enables Email and Password handlers. The OAuth
handler and its base multi-row creator are not registered in this host.
Platform.Identity registers its Role/entitlement/AccessToken components,
but the server invokes only the shared `UsePlatform` middleware, not
`UsePlatformIdentity`. The current assertion builder and parser do not
read a repository. The password configuration lookup uses the shared
configuration provider, not the registered database cache. These are
source observations of the exact current host composition, not assumptions
that all registered services are active or that future handlers are
covered. Re-audit actual activation and consumers on any later migration.

The [caller and shared Functions boundary tests](../../src/Niobium.Identity.API.Core.Tests/RepositoryFailureAdoptionTests.cs)
exercise the actual changed application source and signed adapter with
fictional repositories and an invented HTTP transport. The isolated local
source-subset harness compiled with .NET 10.0.405 and passed 36 cases with
zero warnings/errors. Its local test invocation used the available MSTest
framework 4.4.0 rather than the solution's exact native test SDK; this is
not the full solution or deployed-host result. The
[typed Profile endpoint cases](../../src/Niobium.Identity.API.Core.Tests/ProfileTypedFailureTests.cs)
and [normal host bootstrap fixture](../../src/Niobium.Identity.API.Core.Tests/EmailDeliveryCompositionTests.cs)
were qualified through prior normal native #52 and current #53 verification.
The independently reviewed #54 current-source delivery passed both
native Verify runs (99 Python, 165 Core, zero failures/skips) and the
ordinary [main TEST/PROD release](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52409464985).
The separately held lifecycle must pass fresh native full verification,
including all existing legacy/loopback regressions, before its own
acceptance. The normal host fixture must still observe semantic/retry
flags false and the shared HTTP boundary registered.
The internal legacy Profile lookup remains until actual mode adoption;
do not conflate it with the completed public #42 marker removal or
claim that #40/#61 are complete.

### Isolated positive Profile endpoint comparison

The [successful endpoint fixtures](../../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
now run the same existing fictional field-spelling and ambiguous-row
cases, simultaneous logical-field merges and first-write/app-isolation
scenarios with an explicitly selected local factory in each mode. The
legacy case retains ordinary SDK retry defaults; the isolated semantic
case uses a zero-retry SDK client and reports that single-attempt
guarantee. No registered application factory or setting is changed.
The existing typed dependency-failure and shared middleware tests remain
separate, including missing table versus confirmed missing row.

The unchanged current local application build references and exact signed
adapter/test dependency subset compiled Release with zero warnings/errors
using .NET 10.0.405, MSTest.TestFramework 4.3.3 and Moq 4.20.72. All six
selected methods passed against an owned disposable in-memory loopback
Azurite 3.35.0 instance, using existing invented authorization and
artificial storage rows. Both modes retained successful field casing
and values, existing conditional 412 responses, one winning concurrent
merge, first-write atomicity, independent app rows and ETag behavior.
The emulator was terminated and the port released. This is not a test of
the normal deployed host's actual factory binding, a real account or a
full native solution test run. Before activation, qualify the complete
configuration and all active callers, run the exact native tests, and
preserve the public Profile contract for downstream clients.

### Isolated current typed Login/User model comparison

The [current typed model fixture](../../src/Niobium.Identity.API.Core.Tests/CurrentTrackableRepositoryCompatibilityTests.cs)
covers existing `Login` and `User` model Create/Created, exact keys and
ETag, conditional duplicate and stale writes in explicit legacy false and
isolated semantic true modes, using only invented rows. The
[shared signed Create implementation](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/Niobium.Database.StorageTable/CloudTableRepository.cs#L222-L245)
sets `ITrackable.Created` only when absent. The fixture compares that
actual assigned timestamp with the raw model, preserves a distinct explicit
Created value, and verifies the original row after duplicate rejection
and the exact winner after a stale conditional update. Legacy SDK retry
defaults and 409/412 behavior remain distinct from the isolated local
zero-retry client and typed AlreadyExists/StaleVersion NotCommitted
results. The extracted current-model-only source compiled Release
with zero warnings/errors under SDK 10.0.405 and independently passed
both selected cases on the owned disposable in-memory loopback. Its
73/78 resolved public dependency graphs and selected 75/81 DLL assets
matched the prior signed adapter graph; all 81 restored archive signatures
were verified. The own emulator was terminated and the port released.
No account, credential, authorization, deployed factory or configuration
is changed. The broader held delivered representation/raw field migration
remains separate; this fixture depends only on the current registered
model types and signed repository API.

## Isolated semantic dictionary qualification for held delivered lifecycle

The [signed StorageTable 5.0.182 handoff](https://github.com/niobium-nz/Niobium/issues/61#issuecomment-8153261696)
contains the generic strict point-read implementation. The held delivered
lifecycle needs exact raw field presence, not just defaulted CLR properties.
The [typed model loopback fixtures](../../src/Niobium.Identity.API.Core.Tests/DeliveredCredentialTableCompatibilityTests.cs)
show that an omitted old pending flag and explicit false become the same
value after typed `Login` projection in both isolated modes. Do not turn
that default into positive evidence. The subsequent
[isolated semantic generic dictionary fixture](../../src/Niobium.Identity.API.Core.Tests/SemanticDeliveredRepositoryCompatibilityTests.cs)
uses the existing `CloudTableRepository<Dictionary<string, object>>` with
only its own explicitly enabled local loopback factory in semantic mode.
It neither replaces nor configures any registered application factory.

The actual disposable emulator fixture verifies that the signed generic
point retrieval retains the exact row keys and `odata.etag`, and distinct
omitted, explicitly present false/true/empty/zero and malformed raw
property types for invented Login and User records. Its point read returns
null for positively confirmed absence in an existing table, and a typed
unavailable/not-applicable failure for the missing table, while cancelled
reads remain cancellation. The framework itself owns the same-client,
exact-key confirmation for the emulator's ambiguous ResourceNotFound;
there is no application-specific query or alternate provider selection.

A sparse dictionary merge using just its proven exact ETag and intended
credential/attempt fields changes the ETag and retains the omitted legacy
markers, existing User and unrelated fields. The old ETag and a duplicate
create-only attempt fail with the typed stale/duplicate and explicit
not-committed outcomes in this fixture, whose local SDK retries are zero
and whose factory accurately reports single attempts. The exact signed
repository obtains a partition-scoped Query client for reads and uses its
existing Add/Update permission requests for writes; the write factory calls
have no partition override. This is existing package behavior, not a new
permission or a qualification of deployed grants. These observations
support a later reviewed generic-store binding; they do not establish that
absent or malformed fields have an agreed business meaning, actual account
activity/authority, a real credential or production storage outcome.

The application's `ReportSemanticFailures` setting remains off. The
held explicit lifecycle outcome port is not registered or bound to a real
store. Actual #40/#61 whole-host option and all active callers, configured
factory, dependency and authentication/audit boundaries, migration and
normal native acceptance still require coordinated qualification.

### Held unregistered delivered-login outcome facet

The [partial outcome facet](../../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryOutcomeAdapter.cs)
uses the same supplied existing Table factory for two exact generic
repositories with the existing Login and User table names. It is not
registered, not an implementation of the full lifecycle store, and does
not select an application, authorize a caller or verify credentials.
The owning caller must still qualify a stable effective factory and the
selected app/mailbox or linked User. Both semantic and single-attempt
metadata must be positively observed before a request and after an
awaited result; missing/false metadata or observed drift refuses. The
factory flags alone do not independently prove a custom provider's actual
retry behavior or configured authority.

The existing signed full point read, with no field projection, may
return a known missing row. A missing table, denied/uncertain read,
wrong key or invalid version does not establish absence. Exact raw
field names and types preserve explicit false/true, missing flags,
empty/nonempty GUIDs and malformed values; a missing or malformed
credential remains unobserved at this facet rather than authorizing a
fresh budget. No legacy preparation is synthesized. Historical rate-limit
metadata now has a separate inert observation on the same exact Login read,
not on the conditional snapshot or its preparation. The User projection
only represents the exact selected row and observed disabled/marker
fields; neither presence nor missing disabled establishes an active User.
The held creation-observation correction additionally projects `Created`
from the same qualified exact Login or User point read only when the SDK
supplies a nondefault UTC `DateTimeOffset`. It does not use Table `Timestamp`,
a local clock, or a textual conversion. Missing or supplied null remains
unobserved, not physical absence; a conflicting field spelling or a malformed
observed creation value makes the read unknown. The signed SDK response
fixture demonstrates the actual mapped `Edm.DateTime` representation, not
the original physical wire timezone if the SDK has normalized it. No actual
stored row or credential is inspected.

For the existing conditional update, the facet projects only the selected
key, one exact canonical nonempty quoted ASCII entity tag (standard
strong or weak, never a wildcard, list, surrounding whitespace or
unnamed version) and already supplied nonempty opaque
representation and bounded attempt count. The generic repository performs
one conditional merge and the signed SDK uses a PATCH. The signed
`EntityDictionary` keeps the response ETag as an entity property; the
generic dictionary conversion copies only dictionary entries. Its normal
return therefore does not prove a new observed version or stored fields.
After a positive acknowledgement the facet performs one same-key qualified
point read: only a changed valid ETag and exact intended opaque fields
permit a confirmed outcome. This is current field evidence, not a
causal proof of linkage, unchanged unrelated fields, or authority. The
full owning lifecycle must still perform its own exact readback and
marker/identity checks. Only the existing typed stale-version and
not-committed outcome is rejected; other failure, drift or mismatched
readback is unavailable/unknown, while cancellation remains cancellation.
None permits a new write, alternate key, or retry. The shared repository retains its own exact-key
confirmation rule for an ambiguous point 404.

The [strict fictional source fixture](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs)
uses the actual signed .182 generic repository and SDK, zero local SDK
retries, a fixed non-forwarding in-memory response handler at an invented
.invalid endpoint and an inert literal required by the SDK constructor.
No signed or usable access credential, real row, external network,
provider, normal host, or real login is used. It preserves the 8 existing selected tests
of factory refusal, raw presence, exact read key, missing vs unavailable,
wrong/malformed evidence, sparse conditional request, acknowledgement
readback, stale/uncertain outcome, cancellation, single-tag refusal before client acquisition and observed mode drift. Three additional held tests
cover positive exact UTC creation on both Login and User, no modified-time
fallback, malformed/aliased creation refusal, and unknown acknowledgement
readback after an existing single conditional merge without repeating it.
The fixture passes only invented response values through the signed SDK;
it does not establish deployed factory stability, permissions, physical
row contents, or whole-host semantic acceptance.

A separate test-only existing-row composition now joins the same signed
partial facet, the common unregistered lifecycle and its existing
capturing Notification channel. The strict invented store forwards only
the already implemented exact Login read and opaque conditional merge.
Its already-present ordinary row, exact version, existing send-window
metadata in the recognized current representation, UTC creation
observation and transient supplied fictional values are
controlled by the non-forwarding fixture. The positive case requires
one observed conditional write plus both the facet acknowledgement and
owning preservation reads before one captured enqueue, with the original
remaining lifetime and operation identity. Unavailable original
observation, stale/uncertain merge, contradictory acknowledgement,
changed creation or linked reference at the owning read, expiry and
caller cancellation cannot enqueue. The 4 synthetic tests explicitly
forbid all User reads, create/reserve/link, proof-verification, alternate
lookup, and real delivery or broker inspection. They exercise the same
signed SDK path as the existing facet tests; no complete store, account,
credential verification, registration, configured authority, live
provider, runtime or migration behavior is established.

The actual create/reserve/link adapter and legacy budget preparation still
remain separate, unbound prerequisites. The current typed Login create
writes a default false pending flag, while the unregistered lifecycle's
new-row contract requires both legacy markers to be positively absent.
Generic dictionary create does not automatically assign the typed
`ITrackable.Created` timestamp. The exact signed .182
[create operation](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/Niobium.Database.StorageTable/CloudTableRepository.cs#L205-L247)
and [dictionary mapper](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/Niobium.Database.StorageTable/DBEntityHelper.cs#L12-L34)
now have a separate 4-case non-forwarding test qualification in the same
existing adapter test source. The arbitrary invented table dictionary is
not a Login or User. A create-only POST serializes the explicitly
supplied UTC `Created` as `Edm.DateTime`, with the exact invented keys
and arbitrary payload and no legacy marker, User, attempt or credential
properties. The ordinary dictionary acknowledgement cannot establish
the response ETag; a distinct exact-key read fixture supplies the mapped
UTC creation and observed ETag without those omitted properties. With
no supplied creation property, the generic outgoing shape and
acknowledgement do not synthesize one. Typed exact duplicate rejection
is not committed; unavailable and missing-response outcomes remain
possibly committed, with one attempted request and no readback or
adoption in those failure cases. These are exact intercepted request and
fictional response mapping observations, not actual persisted row
contents, physical timestamp precision, complete store semantics,
account creation, conditional linkage or deployed permissions.

The internal store port now carries a
separate explicit UTC `Created` observation from the existing supplied
clock immediately before each create-only attempt, independent of the
original immutable issuance, and never renews the issuance window.
Missing, contradictory, or non-equivalent UTC creation readback cannot
qualify a new row before delivery or a final User candidate. Null remains
unobserved, not physical absence; every positively observed creation time
must be nondefault UTC and preserved exactly through later same-row
issuance, consumption, reservation, link and final readbacks. The strict
fictional snapshot comparison uses exact optional UTC representation,
not DateTimeOffset's instant-only record equality. A stale legacy budget
preparation is not an admissible consumed or newly written observation.
Reserve and
link receive the exact already-observed Login snapshot/version rather than
only an unqualified row key; the new User port also receives that scoped
observation without presuming cross-table atomicity or a proof decision.
Only an existing positively observed matching legacy reservation can
carry its marker; new rows must not add one. An observed duplicate or stale
conditional must not be adopted/replaced, while unknown stays unavailable.
A separately created User may remain unlinked after a conditional loss;
no cleanup, retry, replacement or alternate lookup is implied.

The [strict invented in-memory lifecycle fixture](../../src/Niobium.Identity.API.Core.Tests/TOTPLoginLifecycleTests.cs)
qualifies these *port obligations*, including the separate creation times,
missing/changed/wrong-offset readback, duplicate/stale/unknown outcomes
and exact legacy scope. It is not the existing generic SDK facet, a
real-row create/link adapter, or evidence of deployed timestamp precision,
configured factory permissions, proof/authority, or migration. The
held signed partial facet above now observes the same positive creation
metadata. Its later unregistered ordinary delivery-row create-only
method, ordinary candidate-create/link pair and legacy reservation
persistence-only facet below have synthetic signed mapper qualification.
The later same-marker legacy persistence variants and unregistered
operation-local port below have additional invented qualification.
Actual external legacy preparation, hosted/provider acceptance, runtime
selection, whole-host semantic admission and coordinated consumer
acceptance remain separate.

#### Unregistered complete-port persistence contract and remaining acceptance

The current `IDeliveredLoginLifecycleStore` port already declares the
remaining operations. The signed generic create observation above
qualifies the mapper, not a complete owning adapter. The held ordinary
delivery-row create, ordinary candidate-create/link and legacy
reservation methods use the already selected key and supplied
prequalified observations. A later operation-local implementation of the
existing port composes them and the same-marker legacy persistence
variants, but is not registered or bound to a live owning path. Keep the owner-agreed [first
use and returning lifecycle](https://github.com/niobium-nz/Niobium.Identity/issues/46#issuecomment-8143624930)
and [interruption recovery](https://github.com/niobium-nz/Niobium.Identity/issues/47#issuecomment-8143626339)
as the owning business rules. The future legitimate adapter must use the
existing generic exact-key read, create-only and conditional merge
operations. It must not manufacture a positive observation from a normal
write result or reuse a later version to force an earlier transition.

| Store operation | Current status, required owning evidence and preservation |
| --- | --- |
| `CreateLoginAsync` | Held unregistered partial facet, qualified with invented nonforwarding tests only. Only the existing already selected exact app/kind/key after positively observed absence, not an unknown read. Create-only with explicit supplied UTC creation, existing opaque representation and attempt count, explicit empty User and no newly introduced legacy markers. Exact fresh observed readback is distinct from the insert response. |
| `CreateUserAsync` | Held ordinary and separately guarded same-reserved-marker legacy facets; other marker input refused. Only the owning lifecycle's already confirmed consumed snapshot and exact scoped candidate, using existing User key construction and explicit minimal creation/disabled field. New candidate rows omit the marker; an already positively observed matching old reservation alone permits that legacy marker. No adoption or replacement after duplicate/uncertain insert. The separate User observation must qualify the exact candidate and expected fields. |
| `ReserveLegacyAsync` | Held persistence-only unregistered facet, requires independently prequalified fresh post-migration consumed observation, not earlier old preparation. Only a positively supplied existing pending row without a reservation and with its exact nonempty old marker. Conditional update using the original observed version; preserve the pending marker and unrelated fields, and require a distinct exact readback. New ordinary rows never receive this operation. |
| `LinkUserAsync` | Held ordinary and separately guarded pending-completion legacy facets; other marker input refused. Exact original observed consumed snapshot/version and confirmed candidate evidence. New ordinary rows link only from genuinely unlinked state; old pending completion retains its exact reserved identity and matching marker. Preserve unrelated state and require final exact Login/User observations. No wildcard, alternate lookup, adoption of another candidate, or retry on uncertainty. |

The User create and Login link are separate table operations, not an
atomic transaction. A qualified create can leave an unlinked candidate
after loss of the original conditional version; the owner accepted that
case. The committed exact link determines permanence. An unknown result
never establishes absence, permission, proof, successful registration or
an interactive candidate. The earlier #58 test-only slice provided no
new owning write operation. Later held persistence facets and the
unregistered operation-local store do not establish external legacy
preparation, actual complete store registration or owning authority.

The [unregistered ordinary delivery-row facet](../../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryOutcomeAdapter.cs)
accepts the exact already-selected key with its positively observed
missing result. It refuses unobserved, contradictory or different-key
absence, unqualified factory metadata, and invalid supplied opaque or
creation observations. It sends one create-only dictionary through the
existing signed mapper with explicit empty User, explicit UTC Created,
already supplied opaque representation and the initial attempts count.
The intercepted invented request omits both legacy registration markers;
the mapped response is not a provider ETag. A separate same-key read
must positively establish exact retained fields, canonical observed
version, mapped marker omission and creation, with no historical send
metadata. Duplicate definitively not committed is rejected; unknown or
possibly committed, missing response, contradictory readback or lost
factory qualification cannot become confirmation. No retry, alternative
lookup or adoption is performed.

The [strict existing-lifecycle composition](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs)
passes the original fictional read observation to the partial facet from
the earlier test-only store double; that fixture does not register the
port. The later unregistered operation-local composition below is separate. Only after that distinct qualified create readback and a
separate final owning read may the existing capturing channel observe an
invented delivery request. No real proof is generated or checked, User
allocated, created or linked, email sent, provider accessed, authority
granted, configuration changed, or mode activated. A persisted delivery
row alone is neither a delivery outcome nor authentication. The complete
owning store, external legacy preparation and native acceptance require
their own coherent reviewed implementation.

The later held ordinary candidate-create/link pair in the same
[unregistered partial facet](../../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryOutcomeAdapter.cs)
only accepts supplied already-qualified consumed observations from the
owning caller. Its structural restrictions require the original exact
key and canonical version, explicit empty User, missing registration
marker, and either missing or explicitly false pending flag. Zero
attempts and a supplied nonempty opaque field alone do not establish a
consumed winner, current proof, authority, eligibility or permission.
The adapter never interprets, derives or verifies the opaque field. It
refuses legacy marker arguments and pending legacy states.

The first operation uses the existing User key builders and one
create-only minimal dictionary, with explicit `Disabled=false` and
supplied nondefault UTC Created; the request omits legacy markers and
unrelated fields. The mapped acknowledgement is not the observed ETag.
A separate exact User point read must qualify expected identity, explicit
disabled state, mapped missing registration marker and exact creation.
No existing candidate is adopted after a duplicate or uncertain insert.
The subsequent sparse Login merge requires the caller's associated
confirmed create outcome and separate exact candidate observation; it
sets only User with the **original** consumed non-wildcard ETag, preserving
the pending/registration, opaque fields and attempts. No later version
is borrowed to force the write. A separately observed changed valid
version and exact retained mapped fields, including any positively
observed Login Created, are required. A sparse request and mapped
observations are not a claim about physically unobserved columns.

The [strict invented nonforwarding pair cases](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs)
supply one prequalified ordinary snapshot and fixed invented candidate,
test the actual signed create-only and conditional merge mapper shapes
and distinct point-read outcomes, and stop at persistence outcomes. An
independent additional User observation precedes the link and exact
additional Login/User observations follow it in the positive fixture.
Duplicate, missing/lost or uncertain response, wrong/disabled/unknown
candidate, stale/ambiguous link, contradictory preserved fields, caller
cancellation and lost factory qualification cannot confirm further
persistence. No User allocation, real User/account creation, live store,
actual proof generation/validation, account authority, audit, delivery,
issuer, assertion, route or active DI is exercised. The complete owning
port must preserve the same-operation association of the supplied
prequalified snapshot, confirmed creation, independent candidate and
creation time; the ordinary partial pair is not proof of that binding,
legacy eligibility or active host acceptance. The later same-marker
legacy candidate/create and pending-completion facets described below
use only supplied prequalified observations; neither they nor the
reservation provide actual external preparation or completed acceptance.

The [held legacy reservation facet](../../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryOutcomeAdapter.cs)
uses a caller-supplied independently prequalified **fresh consumed**
snapshot *after* any legitimate migration and successful current owning
verification. It requires an explicit empty User, pending true, the
exact supplied original nonempty marker, the original canonical
observed version and the existing opaque fields unchanged. The earlier
external `LegacyIssuancePreparation` applies only to the old
representation's exact earlier ETag in the issuance path. The later
fresh consumed observation must have no preparation record; never
borrow its earlier version or infer eligibility from the old fields.
Structural evidence alone is not a consumed winner, proof or
authorization. Unknown/omitted/malformed historical observations remain
unresolved.

The reserved ID is set with the same guarded singleton original-version
User-only merge as ordinary linking. The existing pending flag and
marker remain unchanged; no marker is created, cleared or reinterpreted.
A separate exact-key read requires a different canonical observed
version, the exact reserved ID, original pending true and marker, same
observed opaque values and attempts, and preservation of any positive
Login Created. Uncertain/stale or contradictory outcomes refuse and are
not retried. The [strict invented reservation cases](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs)
exercise only this persistence boundary, no User create/read or
completion, old proof inspection, budget derivation, actual migration,
provider/account/authority or active binding. A reservation is not a
completed link. External old-writer retirement/reconciliation,
positive legacy preparation, actual store binding and hosted
acceptance are separate prerequisites.

The later same-marker legacy persistence variants do not change those
prerequisites. For the already independently qualified fresh consumed
reserved Login, legacy candidate create requires a positive exact
missing User observation for that existing reserved ID. The create-only
minimal User row includes the original matching nonempty marker and the
explicit supplied UTC Created and disabled fields. A duplicate or
uncertain result never adopts an existing User. If an independently
observed reserved User already exists with the same marker and required
fields, no new insert is attempted. The legacy completion is one
original reserved-version sparse `RegistrationPending=false` merge;
it preserves the exact User, original marker and other observed fields,
with a distinct changed-version point-read confirmation. Neither a
reservation nor the persistence completion is a proof or assertion.

The [unregistered operation-local store](../../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryStore.cs)
implements the existing `IDeliveredLoginLifecycleStore` port only as
source composition. A caller constructs one instance for one operation
and supplies its cancellation token; no global registry, active DI,
route or durable observation cache is added. The owning caller must
discard the instance on every exit, including early rejection before
any terminal port call. It never chooses another
identity. Existing owning selection may supply one second same-partition
spelling after a positively missing first exact row. The store validates
it with the existing normalization and original-spelling rule, never as
another mailbox; unknown/present cannot initiate that fallback. The selected key is frozen on mutation.
The confirmed Login create, credential merge, reservation and ordinary
or legacy-completion mutation facets return their first qualified
post-write point read internally as an immutable persistence
observation, including its exact observed version. The existing port
still returns only its scoped outcome to the owning lifecycle. Its
independent next read must match that first observation's key, exact
version and mapped known snapshot/legacy observations, including exact
UTC representations. A later changed version with identical business
fields, or contradictory mapped fields at the same version, cannot be
substituted or become a new precondition. The returning retained read
also matches the exact retained observation. There is no additional
SDK write or read introduced to obtain that witness. Zero attempts and
matching opaque values do not establish successful proof; that is the
existing owning caller's separate qualification.

Subsequent persistence actions must use that same original observed
snapshot (exact optional UTC representations, not instant-only record
equality). The candidate create result is associated with the original
snapshot, exact candidate, marker and supplied creation time. After
confirmed creation a distinct exact User read is required; an older or
different candidate observation cannot be borrowed. The same original
snapshot and current operation's positive associated candidate are
required for the link. A reserved legacy existing User case retains
the same exact matching ID and marker independently rather than
substituting another candidate. Only the single original version is
used for each conditional mutation. No subsequent operation may force
an earlier write using a later read, retry a failed/uncertain mutation,
or reuse another operation/token's observations. The later distinct
final Login and User observations remain necessary. Terminal observations are released; a canceled idle entry retires
and releases its own evidence before propagating caller cancellation.
Concurrent or different-token calls refuse instead of sharing or
clearing the operation's in-flight evidence. Only the gate owner
retires its references. No receipt or bearer authority is produced.

The strict nonforwarding [operation-store tests](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs)
exercise the current held ordinary delivery flow with prescribed
invented values and a capturing channel, and explicitly supplied
prequalified fictional ordinary/returning/legacy reservation and
completion persistence sequences. They test positive missing,
conditional preservation and refusals, including stale, uncertain or
duplicate writes, mismatched candidates/versions/creation, unknown
User, wrong marker, contradictory final observation, cancellation,
concurrent/different-token use, terminal retry and exact first-read
version/metadata custody, including later same-field versions at every
Login mutation and canceled idle/concurrent entry cleanup. The persistence
tests stop at mapped outcomes and non-authoritative observations; no
actual proof, account, User, provider, authority, active registration,
real store or verified response is exercised. This is not complete
owning authentication or live acceptance.

The additional whole owning call-sequence fixtures exercise the existing
unregistered lifecycle directly through this concrete operation-local store,
not a mock of the store port. The mapper uses the same signed packages
and only a strict in-memory nonforwarding transport. Scope and the
disposition of the supplied invented input come solely from strict
fakes; the verification call never invokes a real verifier, generates
proof or sends a notification. Ordinary first use requires the exact
consume, candidate create and link chain with its separate retained
observations (11 SDK calls); returning requires its same linked ID and
retained version (6 calls). The already-current synthetic pending
legacy cases keep the original marker and either independently observe
the exact reserved candidate or create it only after positive scoped
absence (9 or 12 calls); an initially unreserved row uses the original
consumed version for its single reservation (15 calls). These fixtures
do not prepare a historical row or qualify legacy eligibility. Replay,
expiry, unknown or negative supplied disposition, stale/uncertain
consume, wrong/missing candidate evidence, differing retained version,
changed final creation or cancellation do not produce an internal
candidate. An additional coordinator composition requires its supplied
app observation before the store and its supplied active-user, policy
and audit observations only after the exact complete store sequence.
The only positive result is the existing internal candidate, not an
assertion, verified response, real account or live authority. The
per-operation instance is discarded on every exit; neither these tests
nor the source register it with an active host.

The historic dedicated
`WindowStart`, `Sends`, `SentAt` and `EmailChallengeConsumed` fields describe
rate-limit evidence in the old model; a missing/default/malformed projection
cannot establish a fresh budget or a successful proof. No budget is
synthesized here, and old proof/code representations remain unusable by the
new lifecycle. A future exact version-bound migration observation must
preserve chronology, cooldown, count and unresolved legacy marker evidence;
do not adopt a legacy budget or bind the partial facet as the complete store.

The [held partial observation](../../src/Niobium.Identity.API.Core/DeliveredLoginRepositoryOutcomeAdapter.cs)
now retains one complete historical-window shape on the same qualified
Login point read and exact ETag. It requires positively mapped SDK UTC
nondefault `WindowStart` and `SentAt`, issuance inside that observed one-hour
window, explicit `Sends` in 1–5, explicit `EmailChallengeConsumed` flag and
`AttemptsLeft` in 0–5 (a true recorded flag with nonzero attempts is
contradictory). An omitted set is unobserved; partial, aliased, malformed,
zero-count or contradictory supplied metadata does not establish a usable
observation. A malformed SDK response can refuse the entire row. The adapter
preserves the recorded boolean as historical metadata, not a successful
proof, current eligibility, fresh send budget or admission to migration.
No current clock, mutable Table timestamp, old challenge, proof, readable
code or credential representation is consulted to derive this observation.
The existing opaque credential observation is unchanged. Date/time equality
refers to the mapped SDK UTC values, not proof of the original physical
wire representation. The raw facet's `LegacyPreparation` remains null even
with a complete metadata shape; it never independently supplies or
derives preparation. Old dedicated
fields can remain after a sparse merge; their mere presence is not a legacy
credential discriminator. No second lookup, write, retry or authority is
introduced. The [invented nonforwarding signed SDK cases](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryOutcomeAdapterTests.cs)
verify complete observations, refusal, exact ETag distinction and residual
fields without real rows or provider. Actual prepared legacy acceptance,
no-prior-send evidence, conditional migration and store binding remain
separate and must never reset an unknown budget or reinterpret old proof.
The existing lifecycle only accepts externally and positively established
`LegacyIssuancePreparation` for the same exact selected key and version.
A confirmed no-prior-send case is distinct from a known preserved
window/count/cooldown. Omitted, contradictory or unknown observations
cannot be promoted to either case; the recorded consumed flag is not
proof, the old representations are not a new active verifier, and
neither an expired nor missing field can by itself establish a fresh
budget. The unregistered operation-local store can consume a separately
supplied positive preserved-window preparation only at the earlier exact
observed key/version when the positively mapped same-read metadata
matches its supplied original window, count and retained cooldown.
It validates agreement, never constructs a budget or treats historical
consumed metadata as a current proof. Explicitly unobserved Credentials, unknown/partial observations,
contradictory absence for the supplied prepared key, a no-prior-send
claim (not supported by this source until a separate positive
qualification exists), or mismatched key/version/fields cannot be
promoted to eligibility or fresh-row creation. No
earlier preparation is reused on the later fresh consumed version.
Actual owner-qualified legacy writer retirement/reconciliation and the
trusted external preparation boundary are still missing; invented
positive preparation does not establish them.

### Isolated representation-specific typed model parity

The existing typed-model fixtures now run the same invented non-null
overwrite/null merge control and raw legacy pending-field cases under
explicit legacy false and isolated semantic true metadata. The legacy
client retains its ordinary SDK defaults; the local semantic client
uses zero retries and accurately reports a single-attempt write.
The stale exact version refuses in both modes (ordinary SDK 412 in
legacy; typed stale-version/not-committed in semantic). Neither mode
turns the typed default into raw storage evidence.

The prior exact held source-subset harness compiled Release with zero
warnings/errors on .NET 10.0.405 using the same signed .182/.178 graph
and MSTest.TestFramework 4.3.3. Its six selected local methods passed,
including four representation-specific cases described above and two
current-model cases that were subsequently extracted into the independent
[current typed model fixture](../../src/Niobium.Identity.API.Core.Tests/CurrentTrackableRepositoryCompatibilityTests.cs)
and delivered in #54. This reconciliation preserves both representation-
specific methods in [DeliveredCredentialTableCompatibilityTests](../../src/Niobium.Identity.API.Core.Tests/DeliveredCredentialTableCompatibilityTests.cs)
and removes only the now-duplicated current-model method. The exact owned
loopback was terminated and all 81 previously restored archive signatures
were verified. These are retained local adapter results, not a new native
run of the held lifecycle or actual configured mode/authority acceptance.

## Coordinated host configuration and typed adoption gate

The owner approved [environment-neutral runtime configuration (#36)](https://github.com/niobium-nz/Niobium.Identity/issues/36#issuecomment-8143497733),
[standard configuration ownership (#37)](https://github.com/niobium-nz/Niobium.Identity/issues/37#issuecomment-8143520752)
and [ordinary Functions startup and artifact validation (#38)](https://github.com/niobium-nz/Niobium.Identity/issues/38#issuecomment-8143557478).
The intended configuration is owned by deployment and the normal provider,
not by requests, token claims or a deployment name. These are linked
implementation/acceptance gates, not an instruction to remove the current
authority checks before the configured binding and isolation are qualified.
The current [#54 named discovery-client correction](../authentication/profile-workload-trust.md#rule-workload)
removes its independent deployment-name retry branch; no other runtime
branch, provider, privilege, actual setting, or route is changed here.

### Current binding and exact shared behavior

The current [host startup](../../src/Niobium.Identity.API.Server/IdentityStartup.cs)
captures the existing non-secret authority selectors before the normal
Functions composition and compares them with the composed values. The
[authority wrapper](../../src/Niobium.Identity.API.Core/IdentityHostAuthority.cs)
retains the selected Table endpoint and workload selector, refuses drift,
and copies the existing retry/delay/idle and noninteractive option behavior
into the signed factory. Normal host composition currently has both
semantic and derived single-attempt-write flags false. The wrapper does
not propagate an opt-in flag; silently setting a deployment option is not
adoption or a valid substitute for the coordinated migration.

The exact signed [StorageTable 5.0.182 source](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/Niobium.Database.StorageTable/StorageTableOptions.cs)
uses default-off `ReportSemanticFailures`. Its derived
single-attempt mutation behavior is not an independent configuration
switch; semantic mode forces mutation retry count zero while read clients
retain their configured retry behavior. The standard registration and
factory also have development-interactive and delegated-client behavior.
The existing separately configured Service Bus namespace and workload
selector are not inherited from Table configuration; its standard
registration has its own development-mode behavior. Source and actual
resolved package evidence must distinguish these from the current hosted
noninteractive binding; a shared factory name or a higher-level package
version alone proves neither effective settings nor authority.

The separate held standard-binding qualification executed the actual
signed Table/StorageTable 5.0.182 and Platform/Messaging ServiceBus 5.0.184
registrations with fictional in-memory settings only (5/5 local cases).
It observed one Table factory and one broker descriptor, default-off
semantic metadata, standard retry default and independent option/selector
binding under arbitrary nondevelopment names. It also positively observed
recognized development names postconfiguring both interactive options true
even when explicitly false, with the development broker descriptor selected;
the Functions environment input precedes the ASP.NET input in the inspected
shared behavior. Isolated explicit semantic opt-in exposed both public
Table factory metadata flags without changing the independently configured
retry setting. Ordinary binding rejected a malformed Boolean, but missing
required endpoint values were not rejected by generic registration alone.
These are concrete equivalence gaps requiring the owning configuration
migration, not proof that removing the current authority wrapper is safe.
This local fixture resolved options and public factory metadata only; it
did not create Table, Service Bus or broker clients, inspect actual hosted
settings, authorize an application, contact a provider, or exercise actual
SDK endpoint selection or mutations. The signed-source and previous
repository fixtures remain separate evidence.

### Remaining implementation and verification order

1. Establish the exact canonical existing deployment-owned configuration
   projection and actual scoped resource/identity evidence, independently
   reviewed and without exposing values. Preserve current Table endpoint,
   workload identity, explicit override precedence, noninteractive hosted
   behavior, retry and idle options, separate Notification selector, and
   existing Profile and assertion authorization. Missing, malformed,
   conflicting or unavailable configured dependencies must not silently
   select another account, identity or delegated route. Declared IaC alone
   cannot prove actual effective grants. Do not change existing grants,
   configuration or current authority checks as part of a fictional test.
2. In a held ordinary-builder candidate, demonstrate the actual standard
   signed registrations and effective options with only fictional settings,
   arbitrary deployment names and independently verified valid/invalid and
   precedence cases. Explicitly characterize the standard development
   defaults instead of assuming equivalence to the retained host binding.
   Verify the same intended noninteractive hosted resource selection and
   no fallback, without creating a real client or accessing a provider.
   Preserve default-off semantic mode until the complete caller boundary
   is separately qualified. Do not introduce another environment catalog,
   option parser or authorization mechanism.
3. Coordinate the separate delivered-code lifecycle, raw storage evidence,
   shared client and consumer cutover under #43/#45/#47/#48 in parallel.
   Keep the existing legacy reader/inspection boundaries until that
   migration has independent acceptance. The [owner's #61 adoption
   scope](https://github.com/niobium-nz/Niobium/issues/61#issuecomment-8143526465)
   permits current Profile and active-caller qualification before the
   broader login redesign when all existing active boundaries qualify;
   do not make #45 alone a prerequisite to #40/#61. The selected TEST and
   PROD packages and actual route metadata under #38 now have distinct
   normal native same-tier selected-package qualification and main release
   evidence. The final environment-neutral package, remaining project
   cleanup and descriptor/startup simplification remain separate. This held
   source does not change actual route, authority or deployed host binding.
4. Before #40/#61 can close, establish the actual same standard factory and
   full resolved package graph, exact application caller behavior and
   Functions error boundary. Cover present/confirmed missing rows, missing
   table, dependency denial/unavailability, precise stale/duplicate versus
   possibly committed writes, conditional concurrency/cancellation and
   unknown outcomes across Profile reads/writes, active Login/User and
   final required audit. Retain one ordinary authorization decision and
   no credential output on uncertain audit/verification. The existing
   [active-caller preparation](#active-caller-preparation-before-semantic-mode-adoption),
   [isolated positive Profile comparison](#isolated-positive-profile-endpoint-comparison)
   and [current typed-model comparison](#isolated-current-typed-loginuser-model-comparison)
   are concrete local and current-source native evidence, not whole-host
   acceptance. The separate raw storage/credential lifecycle evidence was merged in
   #55 as unregistered source and isolated fixtures, not a real store
   binding or authorization decision.
   Prove the actual effective semantic/retry setting in the
   reviewed host and native tests before removing the legacy Profile lookup;
   do not enable a global/library option or infer acceptance from local
   adapter success. Actual configuration, role, provider, runtime activation,
   deployment and real account operations are outside this held source.

Released #54 delivered the independent named-client correction and selected-artifact TEST qualification. The succeeding #55 [normal main release](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52419067777) passed both tiers with provision skipped and the legacy PROD package path still in use at that release. Its merged lifecycle groundwork remains unregistered. The subsequent #56 [normal main release](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52422471514) passed both TEST and PROD with their own selected archive and ordinary inherited provisioning/reconciliation; mandatory hosted verification remains. This does not establish provider-side artifact digests, a real delivery, blanket role authority, or the remaining #38 project cleanup. Actual standard authority/binding migration under #37, configured host semantic adoption under #40/#61, broader login lifecycle and consumer acceptance remain open. No active semantic-mode or authority change.

The subsequent [#57 normal main release](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52485980368) delivered the reviewed signed Identity 5.0.188 parser bridge, partial exact-key/UTC/historical observation, unregistered broker composition and synthetic/audit coverage. Its feature and PR Verify runs each passed 105 policy and 274 Core cases; the ordinary TEST/PROD release selected one separate archive per tier, skipped provisioning and passed existing Profile/key and tier-specific readiness checks. No active authentication, semantic mode, delivery registration, complete storage binding, actual mailbox delivery or downstream reader migration is inferred. The additional test-only composition above remains distinct from the completed release and does not close the remaining issue acceptance.
