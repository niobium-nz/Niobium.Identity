# Profile authorization implementation and rollout

## What each ID controls

Identity accepts generic identifiers. It has no service-specific registration
list. The caller supplies a logical App ID and a Profile ID with each operation.
The historical route `/profile/{tenant}/{user}` means `/profile/{appId}/{profileId}`.
Both keys must be nonempty GUIDs.

| Value | Source | Purpose |
| --- | --- | --- |
| Entra directory and API audience | `IdentityAPIOptions.TenantID` and `ApplicationID` | Identify the directory and the API receiving an app-only access token. |
| Workload client ID | Entra `appid` (v1) or `azp` (v2) | Identify the authenticated server. The environment trusts only the clients in `PROFILE_APP_CLIENT_IDS`. |
| Logical App ID | Consumer and request route | Select the Login namespace, user assertion audience and Profile partition. |
| Profile ID | Consumer and request route | Select the row within that partition. A Profile need not represent a user. |

## Enforced boundaries

<a id="rule-grants"></a>

<!-- rule:grants -->
A direct assertion must match the route app and subject. A trusted Entra app-only caller needs an authenticated client ID, operation grant and any required role across every app in that tier. Reject invalid or duplicate policy. Keep consumer-specific permissions in the consumer.
<!-- /rule -->

**A listed backend is trusted across all Profile partitions in its environment.**
For example, backend clients B1 and B2 can both read the same profile in A1 or A2
when they have read access. The same row key in A1 and A2 still addresses
independent records. Never add a workload that must be confined to one
partition. Each backend must authenticate its own users and authorize the
business action, app and row before calling Identity.

1. Entra authenticates the workload and issues a token for the Profile API.
   [Identity](../../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs)
   validates the RS256 signature, expiry, tenant, token version, exact issuer
   and audience. The v1 audience is `api://<ApplicationID>`. V2 uses the
   API GUID. Both require `idtyp=app` and reject delegated scopes.
2. Identity checks the signed client ID against the environment's list and
   enforces the requested GET or PUT permission and any required role.
   This is authorization. The GUID is public and cannot authenticate a
   caller on its own. Entra can issue [roleless app-only tokens](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-client-creds-grant-flow#controlling-tokens-without-the-roles-claim).
   TEST and PROD share the directory and API audience. Those checks alone
   cannot distinguish which services should have Profile access in a tier.
   Keep separate client lists. This Profile grant conveys no direct Table permissions and no right to
   authenticate as a user.
3. The [Profile endpoint](../../src/Niobium.Identity.API.Server/Profile.cs)
   accesses the requested partition and row only after authorization. It
   returns non-cacheable responses. A denied operation never reaches storage.

**Direct users** still need a signed Identity assertion whose application
matches the route and whose subject matches the Profile ID. A consumer
access token cannot use this path. Trusted workload permissions never flow
to users. The [strict assertion parser](authentication-contract.md#assertion-contract)
verifies the signed application claim and audience. The authorizer then
checks the subject. This path supports both GET and PUT on that same pair.

**Email sign-up** accepts any nonempty logical App GUID independently of
workload permissions. Adding or removing a Profile client does not change
sign-up. [Email registration](../email-registration.md) binds the code and
Login to that app. Production delivery needs the corresponding Notification
template. Each consumer decides which application audiences it accepts.

## Durable field identity

The [Profile endpoint](../../src/Niobium.Identity.API.Server/Profile.cs)
uses ordinal case-insensitive comparison for logical field names. See the
[request and retry contract](../profile-applications.md#conditional-updates-and-field-casing).

1. Check for duplicate logical names before skipping any null or metadata
   property. Reject invalid input with 400 before reaching storage. A
   create-only insert keeps the submitted spelling of each business field.
2. For an authorized merge, read only the exact target internally. A
   write-only caller still cannot use GET. Match each existing field to
   its stored spelling. A new field keeps its submitted spelling.
3. Require an exact stored ETag and use it on the conditional write even
   when the caller supplies no precondition. A nonblank caller ETag must
   match exactly. Reject the wildcard. An unusable stored ETag or a failed
   lookup returns 503. Concurrent writes against the same observed version
   can produce one success and one 412.
4. Refuse ambiguous historical rows, including fields that conflict with
   reserved metadata. GET returns an ordinary non-cacheable 409 without
   a custom Profile marker. Merge returns 409 and preserves the row.
   Never infer ownership of conflicting fields or silently migrate records.

## Operator configuration

Use the [environment settings guide](../identity-profile-environments.md#profile-grants).
The [deployment script](../../scripts/profile_grants.py) parses one or more
comma-separated client GUIDs and projects an indexed entry per client. The
hosted workflow applies the same permissions and optional role to all clients.

| Runtime field under `IdentityAPIOptions.TrustedProfileClients:<index>` | Meaning |
| --- | --- |
| `ClientId` | Managed identity client ID |
| `CanRead` | Permit GET across apps |
| `CanWrite` | Permit PUT across apps |
| `RequiredRole` | Optional exact Entra application role in addition to client membership |

The [runtime policy](../../src/Niobium.Identity.API.Core/IdentityAPIOptions.cs)
denies all workload calls if a client entry is missing or repeated, lacks a
nonempty client GUID or operation, or supplies a blank required role. A
missing tenant or resource also denies workload calls. Runtime entries
can have different permissions. The deployment helper applies the same
flags and optional role to every listed client. The new setting namespace
prevents old partition-specific entries from silently granting wider access.
Configure [the optional `idtyp` claim](https://learn.microsoft.com/en-us/entra/identity-platform/optional-claims-reference)
on the Profile resource so Identity can distinguish app-only tokens.

## Verification

[Authorization tests](../../src/Niobium.Identity.API.Core.Tests/ProfileAuthorizationTests.cs)
cover signed v1/v2 callers, different environments, roles, invalid tokens
and direct user boundaries. [Endpoint tests](../../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
exercise multiple clients across apps, removal of a client, unchanged row keys,
concurrent inserts, historical field spelling, duplicate names including
nulls, a write-only workload denied GET, ambiguous rows left unchanged and
two merges racing without caller ETags. Follow [the Core test commands](../development/build-and-test.md#reproduce-verification-locally)
with `IDENTITY_AZURITE=true` and Azurite Table on loopback port 10002. Local checks use synthetic tokens
and disposable storage. Production checks never mutate profiles.
