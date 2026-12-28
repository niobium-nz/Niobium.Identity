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
The public Profile marker migration remains separately sequenced under
[#42](../profile-applications.md#reading-and-creating-a-profile).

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
require native full verification, including all existing legacy/loopback
regressions. The normal host fixture must still observe semantic/retry
flags false and the shared HTTP boundary registered. Do not claim the
Profile workaround is removed, that typed mode is active or that #40/#61
are complete.
