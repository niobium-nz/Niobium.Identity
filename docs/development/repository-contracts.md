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
This candidate must pass fresh native full verification, including all
existing legacy/loopback regressions. The normal host fixture must still
observe semantic/retry flags false and the shared HTTP boundary registered.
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

## Coordinated host configuration and typed adoption gate

The owner approved [environment-neutral runtime configuration (#36)](https://github.com/niobium-nz/Niobium.Identity/issues/36#issuecomment-8143497733),
[standard configuration ownership (#37)](https://github.com/niobium-nz/Niobium.Identity/issues/37#issuecomment-8143520752)
and [ordinary Functions startup and artifact validation (#38)](https://github.com/niobium-nz/Niobium.Identity/issues/38#issuecomment-8143557478).
The intended configuration is owned by deployment and the normal provider,
not by requests, token claims or a deployment name. These are linked
implementation/acceptance gates, not an instruction to remove the current
authority checks before the configured binding and isolation are qualified.
The [held named discovery-client correction](../authentication/profile-workload-trust.md#rule-workload)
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
   do not make #45 alone a prerequisite to #40/#61. The selected package
   and actual route metadata under #38 require their own normal native
   TEST qualification and release impact review. This source does not
   change actual route, authority or deployed host binding.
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
   are concrete local evidence, not whole-host acceptance. The separately
   held raw storage/credential lifecycle evidence is not included in
   this current-model source. Prove the actual effective semantic/retry setting in the
   reviewed host and native tests before removing the legacy Profile lookup;
   do not enable a global/library option or infer acceptance from local
   adapter success. Actual configuration, role, provider, runtime activation,
   deployment and real account operations are outside this held source.

This candidate implements the independent named-client correction and prepares the selected-artifact TEST qualification. The actual standard authority/binding migration under #37, configured host semantic adoption under #40/#61, broader login lifecycle and consumer acceptance remain open. No active semantic-mode or authority change.
