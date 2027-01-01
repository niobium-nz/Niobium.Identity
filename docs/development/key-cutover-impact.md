# Identity key cutover requirements and owner handoff

## Scope of the owner decision

<a id="rule-key-cutover"></a>

<!-- rule:key-cutover -->
Existing cryptographic key material need not be preserved for the coordinated Identity refactoring. Fresh independent tier-specific inputs may go online as needed through the reviewed release. Key rotation and migration of existing data are out of scope. Document affected tables, fields and sign-in consequences from source. Preserve storage identity, account-link and authorization safety. This handoff does not authorize reading existing rows, backfill, resetting data, deleting records or changing live key material.
<!-- /rule -->

The owner decision of 31 December 2026 supersedes the earlier requirement to carry old signing,
password-hash and delivered-code key material through the configuration
changes in [#34](https://github.com/niobium-nz/Niobium.Identity/issues/34)
and [#49](https://github.com/niobium-nz/Niobium.Identity/issues/49),
and the earlier requirement for live legacy-data preparation under
[#47](https://github.com/niobium-nz/Niobium.Identity/issues/47) and
[#48](https://github.com/niobium-nz/Niobium.Identity/issues/48). Supplying
new inputs for the coordinated change is not a recurring key-rotation
requirement. Do not design rotation machinery or make existing-data
migration a release prerequisite. The normal [deployment controls](deployment-settings.md)
and [review and delivery process](../pr-approval-handoff.md) still apply.

For the current refactoring the owner chose email-only positive deployed
acceptance on 1 January 2027 NZDT. The first-password enrollment/reset
capability and positive deployed password proof are deferred, not
verified, in [#77](https://github.com/niobium-nz/Niobium.Identity/issues/77).
This decision neither changes current authentication behavior nor
requires resetting any account. The consequences for password logins
below remain relevant to the operator; existing password regression
coverage remains required.

## Affected tables and fields

Source/schema inventory at main `86f6e4ac6481b2a96bb3603624ee8ffac6eccf29`.
This is not a live-data inventory: actual row presence, affected users,
stored values, active sessions and exact deployed configuration were not
inspected. The physical application Table names are `Login`, `User` and
`Profile` per the [model contract](../model-contracts.md), [repository binding fixture](../../src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryBindingTests.cs)
and [Profile repository](../../src/Niobium.Identity.API.Core/ProfileRepository.cs).

| Table or artifact | Direct key-dependent field | Consequence if the corresponding new material is activated |
| --- | --- | --- |
| `Login`, username/password kind | `Credentials` | The current [password handler](../../src/Niobium.Identity.API.Core/PasswordLoginRequestHandler.cs) compares a verifier derived using the configured `PASSWORD_HASH_KEY`. A username/password verifier created with different key material will no longer authenticate with its old password. Affected password-only logins need a new credential through an authorized password provisioning/reset flow before they can sign in; this repository has not established a reset flow for them. No stored verifier is migrated or reset by replacing the key. |
| `Login`, email kind, current registered challenge path | `Proof` | The current [Login email model](../../src/Niobium.Identity.API.Core/Login.Email.cs) and [registration service](../../src/Niobium.Identity.API.Core/EmailRegistration.cs) verify outstanding challenges using the delivered-code key. Outstanding proofs made with different material no longer validate. Request and verify a fresh code under the new configuration, subject to existing rate and attempt limits. The key change does not clear rows or turn pending/reserved users into completed accounts. |
| `Login`, future app-scoped delivered-code path (held, not current registered route) | `Credentials` JSON member `protectedVerifier` | The [representation](../../src/Niobium.Identity.API.Core/DeliveredCredentialRepresentation.cs) and [held lifecycle](../../src/Niobium.Identity.API.Core/TOTPLoginLifecycle.cs) use the versioned credential with the same delivered-code policy. Active verifiers from different material would no longer validate; request fresh proof through the new owning flow once admitted. Older row formats can be rejected by the held implementation; do not claim that every returning account can use it without first qualifying the actual new flow. |
| Issued Identity assertions, not a Table field | Signature and matching verifier public key | [AuthenticationDomain](../../src/Niobium.Identity.API.Core/AuthenticationDomain.cs) issues the assertion using the shared token builder. A verifier configured only for a different signing pair rejects old assertions at validation. Users may need a new sign-in and consumers must use the matching public key. Separately issued consumer access/session tokens are a separate consumer-owned contract, not necessarily invalidated by this change. |

Deployments preceding #49 used the legacy Function setting
`IDENTITYAPIOPTIONS__EMAILCODEKEY`; the #49 writer requires only
`IDENTITYAPIOPTIONS__TOTPKEY`. The [dated 31 December deployment evidence](../authentication/rollout-and-acceptance.md#signing-and-delivered-code-configuration-31-december-2026)
qualifies the new binding in both tiers; source alone would not establish
that result. The [reader](../../src/Niobium.Identity.API.Core/IdentityAPIOptions.cs)
requires equal values when both names are present; a mismatched overlap
fails startup. The [proof policy](../../src/Niobium.Identity.API.Core/DeliveredLoginProofPolicy.cs)
expects the configured 32-byte delivered-code value in Base64 form,
independent of the password and assertion signing keys. The current registered routes and the future app-scoped
registration are distinguished in [the email guide](../email-registration.md#held-delivered-code-lifecycle-not-the-current-registered-path).
The existing source-specific mappings, with separately reviewed target names,
are in [deployment settings](deployment-settings.md#identity-adoption-status).

### Indirectly involved fields (not derived from the keys)

- Current email `Login.Challenge`, `SentAt`, `WindowStart`, `Sends`,
  `EmailChallengeConsumed`, `AttemptsLeft` and `TestEmailCode` (readable
  only in the existing isolated TEST inspection design) track issuance,
  budget, verification and fixture inspection. The approved #48 target
  retires `Challenge`, `Proof`, `SentAt`, `WindowStart`, `Sends`,
  `EmailChallengeConsumed` and `TestEmailCode` as model columns in favor of
  `Credentials` and retained `AttemptsLeft`; old physical columns are
  not implicitly removed from existing rows. A replacement key itself
  does not rewrite any of them. Normal requests or unsuccessful verification
  may update them through the existing conditional writer and may be limited
  until the existing cooldown or budget permits another challenge.
- The future delivered-code record also contains `format`, `version`,
  `operationId`, `originalIssuedAt`, `sendWindowStart`, `sendCount` and
  `resendNotBefore`; `Login.AttemptsLeft` is separate. These are not
  keyed verifier values. The existing held helper can write an inactive
  credential and zero attempts but is not a required or authorized migration.
  A pre-versioned historical `Login.Credentials` value (original email
  code/timestamp) is not the keyed password verifier or new delivered record.
  The current email challenge writer writes `Proof`, not the new versioned
  `Credentials` record. The [unregistered new flow](../../src/Niobium.Identity.API.Core/TOTPLoginLifecycle.cs)
  refuses a row if `Credentials` was not observed. With no separate legacy
  preparation, a null, empty or unrecognized old value does not qualify for
  a new issuance; none can verify a code as a versioned active credential.
  That also applies when the row has a valid committed `User` link. New key
  material alone does not make those rows compatible. This describes the
  held implementation, not observed sign-in failures or a reason to migrate rows.
- `Login.User`, `Login.RegistrationPending` and `Login.RegistrationID`,
  and `User.RegistrationID` are linkage/recovery metadata. They are not
  derived from keys. The approved #47 target removes the three registration
  marker columns from the model while keeping `Login.User` as the link and
  `User.ID` as the account ID. The ID becomes permanent only when the
  link commits. The current registered writer can create or finish a
  pending reservation only after valid proof; the held flow has different
  qualifications. A historical reservation is not necessarily a committed
  link. No bulk relink, marker rewrite or new account creation is implied. Historical marker treatment is recorded in
  [model contracts](../model-contracts.md#legacy-registration-marker-evidence---before-the-coordinated-migration).
- The normal [authentication domain](../../src/Niobium.Identity.API.Core/AuthenticationDomain.cs)
  can update `User.LastIP` after successful credential verification and before returning the sign-in response as an audit
  operation. Such updates and normal row timestamps/ETags are unrelated
  to key derivation and are not a migration.

### Unaffected by key replacement

`Login.PartitionKey`, `RowKey`, `Created`, `Timestamp`, `ETag` and the underlying storage
identity do not depend on these cryptographic keys. Neither do the User
storage keys (model `Prefix` and `ID`), `Created`, `Disabled`,
`FirstIP`, `Timestamp`, `ETag`, or any positively committed account link.
Profile's application/record keys, all
business fields, ownership and workload grants are independent of the three
key inputs. Existing OAuth mappings, if any, do not use these keyed
password/delivered-code verifiers in the [abstract OAuth handler](../../src/Niobium.Identity.API.Core/OAuthLoginRequestHandler.cs);
that handler is not one of the currently registered login methods. An
invalid assertion can deny access; it does not change Profile data or
permissions. The existing [Profile authorization](../authentication/profile-authorization-implementation.md)
and ordinary signed assertion validation remain mandatory. No broad
account reset, deletion of rows or change of application IDs is required
or authorized.

## Handoff for the owner before the reviewed configuration change

- Use independently supplied intended TEST and PROD material, with
  matching signing pair/verifier configuration and the documented settings
  convention. Do not transfer the old secret values just to satisfy this
  refactoring. Carry out any necessary fresh-input deployment only through
  the normal reviewed release, never by this documentation change.
- Expect old password verifiers and outstanding delivered proofs to stop
  matching when their respective keys differ; plan any required owner
  credential resets and fresh sign-ins. No existing-data migration or
  automatic reset is in scope. Old assertions may need renewed sign-in;
  assess independently issued consumer sessions separately.
- Before switching registered routes, still qualify the new normal flow
  with synthetic local/TEST fixtures, including first-use and returning
  users, authentication, delivery, authorization and rate/concurrency
  behavior. Do not replace refusal of unsupported legacy data with a
  guessed link, permission or inferred successful proof. If existing row
  shapes cannot work in the new path, hand that impact to the owner; do
  not silently add an existing-data migration.
- The source and configuration changes, their review, exact released
  revisions, effective per-tier settings and new sign-in evidence are
  separate from this documentation. No live key, password, code, account,
  session or row was inspected or changed in producing this handoff.
