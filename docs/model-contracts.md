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
Only generated TEST addresses matching the [reserved fixture format](email-registration.md#test-inspection)
use `synthetic|<email>` as the Login identity. For ordinary email in both
environments the [lookup order](email-registration.md#existing-email-accounts)
preserves existing row keys and user links. New keys keep the local part
and lowercase the domain.
The [registration service](../src/Niobium.Identity.API.Core/EmailRegistration.cs)
creates the User only after it consumes a valid code.
[Authenticator](../src/Niobium.Identity.API.Core/Authenticator.cs) resolves
the account from `Login.User`. For example, the email method under A1 stores
`60|A1` and `person@example.invalid` with `User = U1`. The username method
uses kind 90. These are key examples. Check supported handlers and actual
challenge delivery separately before offering an authentication method.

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

Any future rename of legacy public members requires its own compatibility
rollout preserving lookup ranges, normalization, serialized values and
the consumed Profile and OpenID APIs. Exercise old and new keys using the
[email registration](../src/Niobium.Identity.API.Core.Tests/EmailRegistrationTests.cs)
and [Profile endpoint](../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
fixtures on [loopback Azurite](development/build-and-test.md#reproduce-verification-locally).
The current key contract requires no migration.
