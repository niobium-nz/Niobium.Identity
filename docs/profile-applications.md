# How applications share Niobium.Identity profiles

Niobium.Identity provides authentication and profile storage for multiple
applications. A **Profile grant** pairs the Azure managed identity client ID
of a calling application with that application's registered App ID. The
App ID is the partition key. A deployment must support many such pairs
at the same time.

This is the [design and documentation record](https://github.com/niobium-nz/Niobium.Identity/issues/12).
At `eef5e4e`, the authorizer supports multiple callers, but the deployment
workflow projects only one read-only pair. The field names below describe
the target configuration. Follow [the settings rename](https://github.com/niobium-nz/Niobium.Identity/issues/10)
and [multiple-pair deployment](https://github.com/niobium-nz/Niobium.Identity/issues/11)
before changing live settings.

## What Identity provides

The workload grant answers two questions. Which application is calling?
Which application's profiles may it read or update? Each registration keeps
the answers together with the permitted operations.

| Field | Source and purpose |
| --- | --- |
| `PROFILE_APP_CLIENT_ID` | The consuming service's managed identity **client ID**. Identity identifies the caller from the verified app-only token. |
| `PROFILE_APP_ID` | The consumer's registered App ID in Niobium.Identity. It selects the application's profile partition. |
| Read and write permissions | GET and PUT are separate permissions. Grant only the operations the consumer needs. An additional required role must also match. |

The Profile API has its own Entra resource identifier. That value tells
Entra which API will receive the token. It is distinct from both values in
the pair. The directory tenant, managed identity object ID, deployment
principal and OAuth client ID also have different roles.

### Request and storage contract

The [existing route](../src/Niobium.Identity.API.Server/Profile.cs) is
`/profile/{tenant}/{user}`. The route name `tenant` is historical.
A consumer reads it as `/profile/{appId}/{profileUserId}`.

| Route parameter | Meaning | Table key |
| --- | --- | --- |
| `tenant` | Registered consumer App ID | `PartitionKey` |
| `user` | User whose profile is requested within that application | `RowKey` |

[The repository registration](../src/Niobium.Identity.API.Core/DependencyModule.cs)
uses the physical table name `Profile`. Profiles for the same user under
different App IDs are independent rows. The environment selects the
storage account before lookup. There is no environment prefix on the keys.

[Identity authorizes the request](../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs)
before looking up a row.

- For a workload, validate the app-only token for this API, match its client
  ID to the requested App ID and enforce the operation and optional role.
  An unknown caller or unlisted pair has no access.
- For a direct own-profile request, validate the Identity assertion for
  the requested application and check the exact user. The assertion
  cannot authorize access to another user's row.

### Example with two registered applications

These symbolic examples describe a single environment. Client A has read
access to App A. Client B has read and write access to App B.

| Workload | Request | Outcome |
| --- | --- | --- |
| Client A | GET `/profile/AppA/U` | Read App A's profile for U |
| Client B | GET `/profile/AppB/U` | Read App B's separate profile for U |
| Client A | GET `/profile/AppB/U` | Deny the mismatched pair |
| Client B | PUT `/profile/AppA/U` | Deny the mismatched pair |
| Client A | PUT `/profile/AppA/U` | Deny the ungranted operation |
| Client B | PUT `/profile/AppB/U` | Permit the authorized update |

An implementation must match complete grants. Combining an independent
list of client IDs with a list of App IDs would also allow unregistered
combinations. Removing A's grant must leave B's permissions unchanged.

## What an integrating application needs to do

1. Register your application with Identity. Obtain its App ID. Find the
   client ID of the managed identity the deployed application actually
   uses. Give the Identity operator the pair and the operations needed in
   that environment. Repeat independently for TEST and production.
2. Authenticate users through Identity for your application. Validate the
   returned assertion, including its signature, issuer, audience and
   lifetime. Authorize each business action using your service's own
   ownership and membership rules. Adding a user must not require a new
   workload registration.
3. For a server-side Profile operation, determine which user's profile
   the action is allowed to access. Request an app-only token for the
   same environment's Profile API using your managed identity.
   The SDK's [`ProfileOptions.ProfileAppID`](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Platform.Profile/ServicePrincipalProfileService.cs#L41-L47)
   selects the Entra token resource. Keep that setting independent of
   `PROFILE_APP_ID`.
4. Call the [same-environment Identity endpoint](identity-profile-environments.md)
   using your registered App ID and the authorized user key. The
   [shared client](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Profile/GenericProfileService.cs#L20-L32)
   places the two arguments directly in the route. Keep access tokens,
   passwords and profile data out of logs.
5. In TEST, verify allowed requests, cross-application denials and the
   difference between an unauthorized request and a missing row. Do not
   retry against another application or environment.

For example, Invoicing can serve many billers through one application
grant. Invoicing determines who can act for a biller and which management
group owns its invoices. That management group must never be inferred from
the Profile partition. See the consumer work on
[public onboarding](https://github.com/niobium-nz/Niobium.Invoicing/issues/94)
and [Profile lookups](https://github.com/niobium-nz/Niobium.Invoicing/issues/95).
