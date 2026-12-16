# Profile authorization implementation and rollout

Identity authorizes requests using protocol claims and GUIDs. A consumer
defines the business meaning of its App IDs and Profile IDs. Identity does
not need a service name, host-to-app convention or consumer-specific code.

## What each ID controls

For a request to `/profile/A1/P1` from workload W, the server makes two decisions.

1. **Authentication.** Entra authenticates W and issues an access token for
   the Profile API. [Identity validates that token](../../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs)
   locally, including the signature, issuer, tenant, lifetime, app-only token
   type and API audience. The signed `appid` (v1) or `azp` (v2) identifies W.
2. **Authorization.** Identity checks whether W may perform the requested
   operation on A1. One token for the Profile API can accompany requests
   for different App IDs. The caller supplies A1 in the route. Its presence
   in that URL provides no authority.

| Value | Source | Use |
| --- | --- | --- |
| API audience | `IdentityAPIOptions.ApplicationID` | Identifies the API receiving the workload token. |
| W | `PROFILE_APP_CLIENT_ID` | Matches an authenticated workload against a grant. It is a public identifier. The API does not ask the caller to authenticate again. |
| A1 | `PROFILE_APP_ID` | Supplies the allowed logical app partitions for W. The API checks the requested app before reading or writing any row. |
| P1 | Route | Selects a row in A1. Each consumer defines its Profile keys. |

[The deployment script](../../scripts/profile_grants.py) emits indexed
`ProfileWorkloadClients` entries. [Policy validation](../../src/Niobium.Identity.API.Core/IdentityAPIOptions.cs)
rejects incomplete entries. The hosted workflow currently projects one
workload per environment and one or more App IDs for that workload.

**Email sign-up also uses these entries.** [EmailRegistrationPolicy.KeyFor](../../src/Niobium.Identity.API.Core/EmailRegistration.cs)
checks the union of registered apps when issuing and verifying an email
challenge. Removing the last grant for A1 disables those operations for A1.
No role or Profile row is required for the person signing up. The email
route is public and receives no workload token. In production the App ID
also selects the [Notification tenant](../../src/Niobium.Identity.API.Server/NotificationEmailCodeSender.cs).

## Can the deployment variables be removed?

The App ID must still travel with each request because it selects the
partition and the audience of a user assertion. The source of the authorization
data can change. Removing a required variable today stops the deployment.
It does not convert the service to a different trust model.

- A list of trusted clients alone gives every listed workload the same
  access across partitions unless a separate rule limits the requested app.
- Entra can authorize a workload through mandatory application roles. Check
  the assigned role on each request and ensure roles distinguish environments.
  A service-wide role alone does not bind a caller to A1. Entra can issue
  [app-only tokens without roles](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-client-creds-grant-flow#controlling-tokens-without-the-roles-claim).
  TEST and PROD currently share the API audience and directory.
- To remove GitHub's per-app setting while preserving isolation, a generic
  registration store could hold app GUIDs and workload permissions. Every
  registered app could support email sign-up independently of Profile
  grants. This would need a trusted onboarding and revocation process.
  There is no separate application registry in this release.

The [authorization tests](../../src/Niobium.Identity.API.Core.Tests/ProfileAuthorizationTests.cs)
use signed synthetic tokens to distinguish an allowed caller, an unknown
caller and a different app, including deployments with no required role.
[Endpoint tests](../../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
exercise independent callers and removal of a grant.

## Enforced boundaries

A central Identity assertion may access only its own user in the exact application audience/route partition. Validation uses the published Niobium 5.0.0 strict assertion parser, including the RSA lifetime fix. A consumer-issued access token is rejected.

A workload token must pass RS256 signature, exact tenant issuer, audience, lifetime and token-version checks. Entra v1 tokens use the configured `api://<ApplicationID>` audience and `appid`; v2 tokens use the application GUID audience and `azp`. Both require a unique `tid` equal to `TenantID`, `idtyp=app` and no delegated `scp` claim. Signing metadata is obtained using IdentityModel's configuration manager, with refresh/key-rollover support and no static cross-tenant key cache. Metadata requests never carry an end-user credential and do not follow redirects.

A valid token is still denied unless its client application is in `IdentityAPIOptions.ProfileWorkloadClients`, the requested Profile partition is explicitly listed, and the requested operation is granted. Duplicate client/App ID pairs, empty partitions, malformed policy and an empty allowlist fail closed. `RequiredRole`, when configured, additionally requires that exact app-role claim. Profile GET and PUT pass separate Read and Write operations. Both responses are non-cacheable.

The [Profile route](../profile-applications.md#how-identity-authorizes-profile-access)
uses the logical App ID and an app-defined Profile ID. A managed identity may occur in
multiple grants with different operations or required roles. Within a single
entry the listed applications share the same rights. A client/App ID pair
may appear only once across the entire configuration. See [per-environment
settings](../identity-profile-environments.md#profile-grants).

## Operator configuration required before activating the change

Keep the existing `IdentityAPIOptions.TenantID` and `ApplicationID` values.
The [deployment settings](../identity-profile-environments.md#profile-grants)
describe one workload and the apps it serves. The workflow generates a
runtime entry for each client and App ID pair. The table describes the
runtime fields. Configure the workflow inputs and leave the indexes to the deployment.

| Setting below `IdentityAPIOptions.ProfileWorkloadClients:<index>` | Meaning |
| --- | --- |
| `ClientId` | Actual caller application/client ID, not its service-principal object ID |
| `ProfileTenants:<index>` | Each actual Profile partition the caller is allowed to access; no wildcard |
| `CanRead` | Explicit permission for GET |
| `CanWrite` | Explicit permission for PUT; false for read-only consumers |
| `RequiredRole` | Optional additional app-role requirement; an ACL grant is still mandatory |

Configure the `idtyp` optional access-token claim on the Profile resource application so workload tokens can be positively identified as app-only. Do not remove the check to accommodate an unconfigured token. No actual caller registration, partition, secret or role assignment is invented by this change. Existing unregistered workloads will receive a denial; verify the complete allowlist in TEST before approving production rollout.

[Microsoft optional claims](https://learn.microsoft.com/en-us/entra/identity-platform/optional-claims-reference) documents `idtyp=app`. [IdentityModel validation parameters](https://learn.microsoft.com/en-us/dotnet/api/microsoft.identitymodel.tokens.tokenvalidationparameters) documents configuration-manager and algorithm/issuer/audience validation.

## Verification

`ProfileAuthorizationTests` exercises signed synthetic v1/v2 workload tokens, repeated validation, unknown callers, delegated tokens, wrong issuer/tenant/resource/version/key/algorithm, expiry, future tokens, app-role and partition restrictions, read-versus-write separation, invalid policy, exact user assertion audience, service-user token rejection, cancellation and metadata credential isolation. Tests do not contact Entra or read production profiles.

The Build and security regression tests workflow restores with vulnerability auditing enabled, builds the solution and runs Core and Profile endpoint tests on feature pushes and pull requests. To reproduce the storage test locally, run Azurite Table on loopback port 10002 and set `IDENTITY_AZURITE=true` when running the Core test project. The test creates and deletes a uniquely named emulator table. It verifies a missing update, competing inserts, different applications sharing a row GUID, ETag checks and direct creation by an owner. No live workload ACL assignment, deployment success or production verification is established by test source alone.

Existing Niobium direct package references are upgraded together to the published 5.0.0 baseline. The explicit Microsoft.Bcl.Cryptography 10.0.16 minimum is retained. No audit suppressions or local ProjectReference substitutions are introduced.
