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
reporting is disabled. Do not add another consumer-specific repository
implementation or delete the workaround merely because the replacement
operation is available in the released package.

[Niobium #57](https://github.com/niobium-nz/Niobium/issues/57) tracks the
equivalent shared retrieval behavior. [Niobium #60](https://github.com/niobium-nz/Niobium/issues/60)
tracks method-level failure guidance. [Identity #40](https://github.com/niobium-nz/Niobium.Identity/issues/40)
must adopt the verified shared operation after the
[package/consumer handoff](https://github.com/niobium-nz/Niobium/issues/61).
The compatibility-only package baseline does not enable this operation,
change any callers or constitute that handoff.

## Public Profile HTTP contract is a separate boundary

Do not confuse raw provider errors with an actual response from the public
Profile API. The [current deployed Profile marker contract](../profile-applications.md#reading-and-creating-a-profile)
is retained until the separately reviewed migration. The owner-approved
[Identity #42 public contract](https://github.com/niobium-nz/Niobium.Identity/issues/42#issuecomment-8143522130)
requires a received Profile GET 404 to mean Missing (or null for the
nullable client), without interpreting a marker or body. A route-generated
404 follows that same public contract; route health belongs in deployment
verification. That is a consumer response decision, not a new authorization
or write permission. Denial, conflict, failure without a response, typed
dependency failures and conditional write results remain distinct.
A missing underlying storage table remains a service failure and must not
be converted into a public missing-row response. Client-package adoption
and consumer migration remain pending; no marker or behavior is removed by
this guide.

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
