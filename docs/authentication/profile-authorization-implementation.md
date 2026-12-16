# Profile authorization implementation and rollout

This follow-up implements the caller-authorization boundary in the [Profile trust design](profile-workload-trust.md). It does not implement Invoicing's OAuth server or the central email challenge delivery stub.

## Enforced boundaries

A central Identity assertion may access only its own user in the exact application audience/route partition. Validation uses the published Niobium 5.0.0 strict assertion parser, including the RSA lifetime fix. An Invoicing access token is not an Identity assertion and is rejected.

A workload token must pass RS256 signature, exact tenant issuer, audience, lifetime and token-version checks. Entra v1 tokens use the configured `api://<ApplicationID>` audience and `appid`; v2 tokens use the application GUID audience and `azp`. Both require a unique `tid` equal to `TenantID`, `idtyp=app` and no delegated `scp` claim. Signing metadata is obtained using IdentityModel's configuration manager, with refresh/key-rollover support and no static cross-tenant key cache. Metadata requests never carry an end-user credential and do not follow redirects.

A valid token is still denied unless its client application is in `IdentityAPIOptions.ProfileWorkloadClients`, the requested Profile partition is explicitly listed, and the requested operation is granted. Duplicate client/App ID pairs, empty partitions, malformed policy and an empty allowlist fail closed. `RequiredRole`, when configured, additionally requires that exact app-role claim. Profile GET and PUT pass separate Read and Write operations. Both responses are non-cacheable.

The [Profile route](../profile-applications.md#how-identity-authorizes-profile-access)
uses the logical App ID and an app-defined Profile ID. Invoicing deliberately
uses each management group as its App ID. The managed identity may occur in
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
