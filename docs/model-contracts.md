# Business names and model contract ownership

The owner's rule of 14 November 2026 applies to Identity as well as other Niobium
projects. Read the [framework explanation and examples](https://github.com/niobium-nz/Niobium/blob/main/docs/model-contracts.md).

Use names that describe the value represented by a Table model property, then
annotate its storage role with `EntityKeyKind.PartitionKey` or `RowKey`.
The shared repository writes the required physical column names. Do not call a
composite authentication scope merely a tenant, and do not introduce Azure SDK
mapping into authentication business code.

Models own identity encoding, normalized lookup values, serialized formats and
file-path conventions. Keep implementation helpers private behind meaningful
factory/lookup/comparison operations. Domains own authentication policy, allowed
transitions and persistence decisions. Flows coordinate them and adapters
map and persist the records. A private encoding helper
must not become a hidden authorization or credential-access decision.

The mapper enumerates public instance properties, including computed values.
JSON attributes are not Table exclusions. Avoid duplicate key aliases, preserve
materialization requirements, and verify old rows through the actual adapter.

## Registration and Profile keys

<a id="rule-models"></a>

<!-- rule:models -->
Use business property names with EntityKey attributes. Models own encoding and normalization, domains own transitions and framework adapters map storage. Preserve existing Login, User and Profile keys, wire values and public names. Plan compatibility separately for legacy renames.
<!-- /rule -->

App-scoped authentication checks the [User model](../src/Niobium.Identity.API.Core/User.cs)
for a positively mapped `Disabled` value. Existing writes retain the public
Boolean and its default. The internal presence check is outside the mapper's
public property set. An omitted column cannot establish an enabled account.
The [signed repository tests](../src/Niobium.Identity.API.Core.Tests/InteractiveAppLoginTests.cs)
verify the stored shape and an incomplete row.

The existing Login properties `PartitionKey` and `RowKey` are legacy names.
Keep the key builders and wire values. The User model illustrates business
names with `Prefix` and `ID`.
A logical application is the scope selected when registering a login.
Several applications may share one deployed service.

| Model | Storage key and relationship |
| --- | --- |
| [Login](../src/Niobium.Identity.API.Core/Login.cs) | Partition `<numeric authentication kind>\|<app.ToKey()>`, trimmed login identifier as row key. `User` stores the user GUID. |
| [User](../src/Niobium.Identity.API.Core/User.cs) | The first eight hexadecimal characters of the GUID form the partition. The full GUID is the row key. |
| [Profile](../src/Niobium.Identity.API.Server/Profile.cs) | The partition is the logical App ID. Within it the consumer chooses a unique Profile GUID. GET and PUT take both nonempty GUIDs as `/profile/{tenant}/{user}`, meaning `/profile/{appId}/{profileId}`. |

[Verified email](email-registration.md) starts with a pending Login row.
The historical `synthetic|<email>` inspection namespace is retired; the local typed candidate accepts only ordinary normalized email and never generates or adopts that prefix. Existing rows are not migrated. The [lookup order](email-registration.md#existing-email-accounts) preserves exact older spelling and user links before the normalized row; new keys keep the local part and lowercase the domain. [TOTP lifecycle](../src/Niobium.Identity.API.Core/TOTPLoginLifecycle.cs) creates or confirms the User only after the exact conditional proof is consumed. [Interactive app login](../src/Niobium.Identity.API.Core/InteractiveAppLogin.cs) signs only the matching active subject and application. For example email under A1 stores `60|A1` and `person@example.invalid` with `User = U1`; username uses kind 90. No actual new route or account migration is claimed.

For `U1 = 1a2b3c4d-1111-4000-8000-000000000001` the User partition is
`1a2b3c4d`. Multiple logins can point to U1. There need be no Profile.
Conversely `(A1, C1)` can represent a customer with neither Login nor User,
and `(A2, C1)` is an independent row. These labels stand for GUIDs.
The [provider and consumer examples](profile-applications.md) show optional
`(A1, U1)`, a website `(A1, W1)` and how Invoicing uses the group as A1.
Keep Profile IDs unique across profile kinds within each application.

A direct assertion authorizes its own matching subject and application.
A [trusted workload](authentication/profile-authorization-implementation.md) has its granted operations across all apps in the environment.
The consumer authorizes the underlying business action. See
[grant names](https://github.com/niobium-nz/Niobium.Identity/issues/10),
[multiple applications](https://github.com/niobium-nz/Niobium.Identity/issues/11)
and [provider and consumer responsibilities](https://github.com/niobium-nz/Niobium.Identity/issues/12)
for the design history. The [current policy](identity-profile-environments.md#profile-grants)
supersedes earlier proposals to store client-to-partition pairs.

## Legacy registration marker evidence - before the coordinated migration

The owner-approved [#47 recovery design](https://github.com/niobium-nz/Niobium.Identity/issues/47#issuecomment-8143626339)
and [#48 model design](https://github.com/niobium-nz/Niobium.Identity/issues/48#issuecomment-8143627554)
retain completed Login-to-User links and described separate classification of
old pending, partially created and unresolved rows before retiring the
marker-aware writers/readers. The owner has since excluded existing-data
migration from the coordinated refactoring; the
[key-cutover handoff](development/key-cutover-impact.md) supersedes the
live inventory/preparation requirement. The evidence shapes and existing
implementation are unchanged: a
nonempty `Login.User` on a pending row can be a *reservation*, not a
completed link. The agreed target removes `Login.RegistrationPending`,
`Login.RegistrationID` and `User.RegistrationID` from the model, keeps
`Login.User` and `User.ID`, and makes the ID permanent when the link
commits. No migration or reconciliation of existing rows is required.
The current nonnullable `RegistrationPending` model alone
cannot distinguish an absent stored flag from explicit false; the
[actual shared mapper](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/Niobium.Database.StorageTable/DBEntityHelper.cs)
assigns observed stored properties and does not reconstruct missing markers.

The internal [legacy registration evidence classifier](../src/Niobium.Identity.API.Core/LegacyRegistrationEvidence.cs)
takes explicit field presence and supplied User read evidence only. It
returns a fixed evidence shape, not a new link, an authorization or a
migration action. A known missing field is distinct from a malformed or unobserved field and
from the default value. An intentionally inapplicable User read is also
explicitly supplied; a confirmed absence is not an uncertain or unobserved read. Both positive and
absent User observations must name the exact requested User ID.

| Evidence shape | Interpretation for a future inventory |
| --- | --- |
| Explicit empty Login.User, no marker, missing/false flag | Unlinked-shaped evidence only; no account decision or new ID. |
| Missing flag and marker, nonempty Login.User with matching User read | Pre-marker-shaped reference; preserve it, without inferring actual chronology. |
| Explicit false, nonempty Login.User with matching User read | Nonpending-shaped reference; preserve it. Retain a present Login marker that differs from or is absent on the User separately; several Logins may reference one User. |
| Explicit true, valid marker, empty Login.User and no User observation | Pending without reservation, not a committed link. |
| Explicit true, valid marker and nonempty reservation, confirmed User absence or exact User/marker agreement | Two separate pending evidence shapes; neither is a committed link. |
| Missing/invalid or contradictory required evidence, mismatched/unknown User | Unresolved; preserve the evidence and existing reference, never infer absence, replacement or completion. |

[Fictional tests](../src/Niobium.Identity.API.Core.Tests/LegacyRegistrationEvidenceTests.cs)
exercise these distinctions and never access storage. If a separate actual
inventory is ever authorized, it must prove row/key provenance, complete
projections, read outcome and consistency, preserve unresolved evidence, and use the
actual adapter for compatibility and interruption checks. The classifier
does not validate an active account, credentials or authority. It neither
reads nor changes a Login/User, and does not change the current marker-aware
recovery, model, runtime registration or migration state.

### Preparing historical email rows

[LegacyEmailMigration](../src/Niobium.Identity.API.Core/LegacyEmailMigration.cs)
is an existing internal maintenance implementation for the earlier #47/#48
design, recorded here for source and synthetic regression context only.
Under the [updated owner requirement](development/key-cutover-impact.md),
the operation below is not a live migration plan or release prerequisite.
Do not run it against existing data, infer completed links or perform
cleanup as part of the refactoring. The
[original handler](https://github.com/niobium-nz/Niobium.Identity/blob/fbdd935543b9518b8ff34b36bb993bd84ee01036/src/Niobium.Identity.API.Core/TOTPLoginRequestHandler.cs)
stored the code and UTC timestamp in `Credentials`. The
[later writer](https://github.com/niobium-nz/Niobium.Identity/blob/69345aef68ebbf5c8961aeb2a179d537ada17c61/src/Niobium.Identity.API.Core/EmailRegistration.cs)
merged a separate issuance ID, send times and limits into the same row.
That merge can leave the earlier string intact. Only the later send can
supply the metadata for an **inactive** record in the versioned format.

| Observed email row | Offline handling |
| --- | --- |
| Original credential alone | Inspection records `RecognizedOriginalCredential` for the exact historical syntax. Hold the link for reconciliation. No issuance ID or send budget can be inferred from the timestamp. |
| Later send with `Credentials` omitted | Apply the account, expiry and send checks below, including the pending reservation rules. |
| Original credential retained alongside a later send | Also require an explicit false pending flag, a matching enabled User, no registration marker on either row and the original UTC timestamp strictly before the later send window. Replace the string with the inactive record using only the later metadata. |
| Other stored value or incomplete evidence | Leave the row unchanged. This includes empty, malformed and already versioned values. |

Recognition uses the shared TOTP syntax and the exact UTC format written
by the original handler. It never validates the old digits as a login,
emits them in the inspection or carries them into the new record.

The following describes the pre-existing, now out-of-scope maintenance
contract; it does not instruct execution during this cutover.

1. Before any live use, retire incompatible writers and drain in-flight
   requests. Review the inventory in the correct tier. Keep row keys,
   ETags, identifiers and stored values private. Never derive a migration
   list from a sign-in request. No HTTP endpoint, deployment step or
   account scan invokes this operation.
2. Call `InspectAsync` on the exact stored email key, preserving its spelling.
   It reads the full Login and the exact referenced User when present,
   then uses the classifier above. A missing reserved User can be
   recovered after fresh proof. Preserve completed references, including
   pre-marker links. Hold disabled or uncertain accounts, mismatched
   markers, ambiguous unlinked rows and missing completed accounts for
   reconciliation.
3. Every candidate needs a nonempty issuance GUID from the later writer,
   complete send metadata and at least ten elapsed minutes
   since that send. The first send must start the window. A pending,
   consumed Login must already have a reservation. An empty or unrecognized
   stored string, another login kind or incomplete history cannot qualify.
   Resolve these cases separately without resetting the budget.
4. Pass the eligible inspection and the same key to `PrepareAsync` on the
   same instance. It repeats the reads, compares the account evidence
   and conditionally merges `Credentials` and zero `AttemptsLeft` at the
   reviewed ETag. Retain the old GUID as private operation identity, UTC
   send time, window, count and original one-minute delay. The verifier is
   null. The shared adapter checks the changed version and written fields
   before the migration confirms unchanged link and reservation metadata.
5. Stop on conflict or uncertainty and inspect again. Never replay the
   merge or infer success from a timeout. Require a fresh request and
   verified credential before resolving any pending reservation. No
   messages, assertions or new Users are produced by the migration.

A sparse merge leaves old columns in place. Retire old readers and arrange
separate cleanup of historical readable fixture data. Do not resume an
old writer over prepared rows. The [loopback tests](../src/Niobium.Identity.API.Core.Tests/LegacyEmailMigrationTests.cs)
use the legacy typed writer and the same Table adapter. They do not
establish that any deployed writer is retired or any live row is prepared.

## Versioned delivered-credential representation - pending coordinated adoption

Under [#48](https://github.com/niobium-nz/Niobium.Identity/issues/48#issuecomment-8143627554),
the owning delivered-code lifecycle must preserve its already established
private operation identity, original UTC issuance instant and send budget in
the existing `Login.Credentials` string, alongside only its protected verifier
when one is usable. The current model and registered readers/writers remain
unchanged. The approved target retains `AttemptsLeft` as the only additional
verification column, retires the dedicated challenge/proof, timing, send
counter, consumed and TEST inspection columns and reuses `Credentials`
by kind. This does not delete physical columns from existing rows.
Username and other kinds retain their own representations; the
codec cannot establish the owning Login kind, application or identity.

The internal [versioned representation](../src/Niobium.Identity.API.Core/DeliveredCredentialRepresentation.cs)
uses an explicit JSON format discriminator and version, with immutable
supplied operation/issuance/window/count and explicit nullable resend-not-before metadata. The stored instants must
explicitly specify UTC and fit the timestamp precision without truncation.
Version 1 checks the
canonical opaque 64-hex-digit shape used by the current protected verifier,
not its cryptographic protection or provenance. A raw code is not that
shape. The current accepted issuance window/count must be internally
consistent; the representation does not read a clock, derive or renew an
expiry, establish an issuance or apply rate/attempt policy. The actual
owning lifecycle must establish the protected value independently.

A known representation without a usable verifier serializes a **non-null**
outer string retaining the same metadata and an explicit null inner verifier.
A no-usable representation may retain the resend delay (for example, after
exhaustion) or explicitly omit it in the successful-proof write candidate.
Only the owning verified conditional write establishes success; neither
shape infers that outcome. It has no success flag or attempts property; `AttemptsLeft` remains the
separate intended model field. A supplied null outer value, supplied empty outer value, unrecognized/legacy
value, unsupported version and malformed known format are distinct read
shapes; none is converted, adopted or treated as proof. Supplied null or
empty text does not establish physical storage absence or provenance.
A valid known representation is only structural evidence, never a
verification result or migration action. Do not log or expose the value,
identity, timestamps or verifier.

The [fictional representation tests](../src/Niobium.Identity.API.Core.Tests/DeliveredCredentialRepresentationTests.cs)
cover exact shape, round trip, absence and malformed/foreign/unknown cases.
No actual credential is generated, verified, read, persisted or transmitted;
current registered callers, credential verification, account linkage and
legacy recovery are unchanged. The additional
[local repository adapter compatibility fixture](../src/Niobium.Identity.API.Core.Tests/DeliveredCredentialTableCompatibilityTests.cs)
uses only invented rows in the explicitly enabled disposable loopback Table
emulator and the existing shared adapter in legacy default mode. It checks
the actual null-merge control versus explicit non-null representation
overwrite, stale ETag rejection, preserved other fields, and raw missing
marker versus explicit false despite the typed default. A pending reserved
User remains pending-shaped evidence. This does not test real credentials,
actual account/authorization decisions or a data migration. The [held owning lifecycle and strict fictional concurrency/interruption tests](email-registration.md#delivered-code-lifecycle-local-coordinated-candidate-not-deployed)
consume the representation through explicit read/write outcomes. The
[additional isolated semantic generic dictionary fixture](development/repository-contracts.md#isolated-semantic-dictionary-qualification-for-held-delivered-lifecycle)
qualifies exact raw field-presence preservation, distinct row/table
absence outcomes and sparse conditional merge in the disposable local
emulator without materializing omitted legacy flags. Neither fixture
establishes a registered outcome-port binding, production read authority
or real business/credential state. Actual owning policy/audit, whole-host
semantic qualification and consumer adoption remain separate gates before
changing the model or activating any new path. Legacy inventory and
existing-row migration are no longer required; report any incompatibility
of actual source-defined row shapes to the owner. Do not infer absence,
successful proof or a new account from unsupported legacy data.

Any future rename of legacy public members requires its own compatibility
rollout preserving lookup ranges, normalization, serialized values and
the consumed Profile and OpenID APIs. Exercise old and new keys using the
[typed email and signed assertion](../src/Niobium.Identity.API.Core.Tests/InteractiveAppLoginTests.cs)
and [Profile endpoint](../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
fixtures on [loopback Azurite](development/build-and-test.md#reproduce-verification-locally).
The current key contract requires no migration.
