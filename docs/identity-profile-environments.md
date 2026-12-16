# Identity Profile: keep the whole request in one environment

**Niobium-wide convention:** every service-to-service integration stays in the originating environment, from the caller and its workload identity through the receiving host, authorization policy, storage and fixtures. Missing or inconsistent configuration must fail closed. Do not fall back to a production/default service or copy a production row, token or grant to get TEST passing. Apply this rule when adding or changing any Niobium project. The checks described here cover this repository, not a fleet-wide audit. Invoicing's reviewed TEST change records the caller's endpoint and workload identity. [Invoicing TEST Profile routing](https://github.com/niobium-nz/Niobium.Invoicing/pull/79)

## What selects the data?

For Invoicing, the client selects the Identity URL and obtains an Entra app-only access token. The **host** routes the call to a particular Function App. That app's independent effective configuration selects **one Azure Table account**. It is not selected from the caller's JWT, route GUIDs, HTTP Host header or claimed environment. Within that account the provider reads the table named `Profile`:

| Origin | Canonical Identity hostname | Function App and resource group | Profile data account | Package account (not Profile) |
|---|---|---|---|---|
| TEST | `test.api.identity.niobium.co.nz` | `niobiumidentity-func-test` in `rg-niobium-identity-test` | `niobiumidentitystdtest` | `niobiumidentityststest` |
| PROD | `api.identity.niobium.co.nz` | `niobiumidentity-func-prod` in `rg-niobium-identity-prod` | `niobiumidentitystdprod` | `niobiumidentitystsprod` |

The [reviewed environment map](../config/identity-profile-environments.json) is consumed by the deployment preflight and the provider binary. The provider's [Profile function](../src/Niobium.Identity.API.Server/Profile.cs) uses **PartitionKey = logical App ID, RowKey = consumer-selected Profile ID**. Invoicing uses the management group GUID as the registered App ID and the biller GUID as the Profile ID. The Entra directory tenant, API resource and client ID serve separate purposes. See [the application contract](profile-applications.md). There is no test/prod segment in either key, and the same keys in two accounts can refer to two unrelated rows. Isolation happens *before* the lookup; adding a key prefix would change the persisted contract and is not the fix.

[Deployed Bicep](../infra/main.bicep) supplies `AzureWebJobsStorage__tableServiceUri` from the application data account. The [5.0.0 Table client factory](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Database.StorageTable/AzureTableClientFactory.cs) prefers `StorageTableOptions:FullyQualifiedDomainName` if present, otherwise uses `AzureWebJobsStorage:tableServiceUri`. Package storage is separate. Seeing the right hostname in DNS, or merely seeing the correct storage account in ARM, does **not** prove the running process selected the correct Table endpoint.

## Successful request

```mermaid
sequenceDiagram
    participant C as Invoicing TEST
    participant E as Entra workload token service
    participant H as Identity TEST / Profile
    participant T as TEST Profile Table
    C->>C: Authorize the business operation; select TEST integration
    C->>E: Request Profile resource as Invoicing TEST managed identity
    E-->>C: App-only token for the configured resource
    C->>H: GET TEST hostname /profile/{tenant}/{user}
    H->>H: Verify signature, issuer, audience, lifetime and app-only claims
    H->>H: Match caller client ID, route partition, Read, required role if configured
    H->>T: Read App ID and Profile ID from TEST account fixed at startup
    T-->>H: Fixture row, or missing
    H-->>C: 200 if present; 404 if absent
```

PROD follows the same sequence with its own host, provider configuration, calling identity, grants, data account and production records. Both deployments currently declare the **same** Entra directory/resource application in source. A valid token for that resource is **not** proof of environment, a right to fetch any Profile, or an invoice entitlement. Do not substitute the DNS name for the configured Entra audience or assume separate audiences exist.

The existing [workload authorizer](../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs) validates signed tokens and the version-specific issuer/audience, requires a single app-only identity and rejects delegated scopes. It authorizes the exact workload *client ID* (v1 `appid`, v2 `azp`), permitted Profile tenant, GET/PUT operation and any required app role. An empty or invalid ACL denies workloads. Each environment's approved grants are authoritative; there is no second caller database. Validate the app's managed identity **client ID**, not the deployment GitHub identity, the user's identity, a principal/object ID or the audience. The release workflow creates one entry per registered app for the configured workload. The authorizer evaluates each pair separately. These source declarations are not a readback of other grants. Do not copy the other environment's ACL. Until an inventory of all legitimate clients is approved, this change does not independently determine which environment each arbitrarily configured client belongs to. A mistaken explicit grant still needs operator detection and correction. For direct access, it binds the assertion to its application audience and the requested user. [Full authorization contract](authentication/profile-authorization-implementation.md).

## Profile grants

In [GitHub environments](https://github.com/niobium-nz/Niobium.Identity/settings/environments),
configure each environment independently. Use the same names in `test` and
`prod`. Keep registration data out of repository and organization defaults.
Use `TEST_` only for test fixtures, including read-only checks in production.
The Azure deployment uses the repository Actions variables `AZURE_CLIENT_ID`,
`AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`. A same-named Actions secret
also works when the variable is unset. Use one source per setting. These
identify the deployment context. The service uses its own managed identity
for API calls.

| Identity environment variable | Value for this environment | Runtime field per app |
| --- | --- | --- |
| `PROFILE_APP_CLIENT_ID` | Required client GUID of the caller's Azure managed identity | `ClientId` |
| `PROFILE_APP_ID` | One logical App GUID or a comma-separated list for that client | `ProfileTenants:0` |
| `PROFILE_APP_CAN_READ` | Optional, defaults to `true` | `CanRead` |
| `PROFILE_APP_CAN_WRITE` | Optional, defaults to `true` | `CanWrite` |
| `PROFILE_APP_REQUIRED_ROLE` | Optional exact app role required on every call | `RequiredRole` |

### Matching Invoicing to Identity

Configure just the first two variables for Invoicing. In Azure, open the
**user-assigned managed identity attached to the Invoicing Function App**.
Copy its **Client ID** into `PROFILE_APP_CLIENT_ID` in the matching Identity
environment. These read-only commands return that field in the selected Azure subscription.

```sh
az identity show -g rg-niobium-invoicing-test -n niobiuminvoicing-id-test --query clientId -o tsv
az identity show -g rg-niobium-invoicing-prod -n niobiuminvoicing-id-prod --query clientId -o tsv
```

The principal/object ID identifies the service principal for Azure RBAC.
The GitHub Actions client deploys code. The ChatGPT client initiates OAuth.
None of those values belongs in `PROFILE_APP_CLIENT_ID`. The Profile API's
Entra resource and directory remain `IdentityAPIOptions.ApplicationID` and `TenantID`.

For a single group, use **one existing management group GUID in two repositories**.
GitHub scopes environment variables to a repository. Each deployment needs
its own copy of the same logical App ID.

| Repository | Setting | What the service does with it |
| --- | --- | --- |
| Niobium.Invoicing | `IDENTITY_APPLICATION_ID` | Selects the default registered app for sign-in and validates the signed assertion audience. |
| Niobium.Identity | `PROFILE_APP_ID` | Registers the apps the calling workload can access. Each App ID selects a Profile partition. |

Check the GUID against the **intended environment's** existing group, the
app segment of the `Login` partition and, when present, the `Profile`
partition. Changing a setting does not move records. A new GUID can make
existing accounts or profiles appear missing. See [storage keys](profile-applications.md#how-identity-stores-registrations).

**For one group leave `IDENTITY_ADDITIONAL_APPLICATION_IDS` unset.**
The [Invoicing pilot workflow](https://github.com/niobium-nz/Niobium.Invoicing/blob/55398edb29d8f17b9ccdfe5abb3d6bf0ec451887/.github/workflows/azure-deploy.yml)
uses one application and separate fixed account and group bindings.
Changing an App ID neither enables public onboarding nor replaces those bindings.

Only after the [multi-group Invoicing rollout](https://github.com/niobium-nz/Niobium.Invoicing/issues/95)
has deployed both the new workflow and service in this environment, add a
second group if needed. Keep the same client and default app. Include both
GUIDs in `PROFILE_APP_ID` and add the second GUID to
`IDENTITY_ADDITIONAL_APPLICATION_IDS` in Invoicing. Verify both groups in TEST.
Identity accepts [email sign-up](email-registration.md) automatically for
each registered app. A user may have no Profile. Biller registration needs
both GET and PUT.

### Scope and verification

The release workflow configures one workload per environment. All its listed
apps share the same permissions and optional role. Use lowercase `true` or
`false` for permissions and enable at least one. Roles are case-sensitive,
with 1 to 120 letters, digits or `_.:-` characters. PUT allows both
[create-only writes](profile-applications.md#reading-and-creating-a-profile)
and updates. The [runtime](../src/Niobium.Identity.API.Core/IdentityAPIOptions.cs)
can enforce distinct workloads and rights independently. Before onboarding an
unrelated workload, extend the deployment to supply its own explicit pairs.
Adding its apps to the current client's list would grant the wrong caller access.

1. Check all registered apps and the calling identity in this environment.
   [Validation](../scripts/profile_grants.py) rejects missing, malformed and
   duplicate IDs before packaging. The [settings hook](../infra/scripts/SetAppSettings.ps1)
   generates indexed references under `IdentityAPIOptions.ProfileWorkloadClients`.
   [Bicep](../infra/function-app.bicep) replaces the entire app settings resource.
   Hand-edited entries will be lost.
2. For settings-only changes, dispatch **Azure Deployment** on the reviewed
   feature branch with `force_provision=true` for TEST. A main dispatch targets
   both TEST and PROD. Infrastructure and workflow changes also trigger provisioning.
   Each publish checks the complete deployed set before code deployment, even
   if provisioning was skipped. Missing, extra and incorrect entries stop publication.
   The runner needs permission to list settings and never prints their values.
3. In TEST check GET and PUT for the registered groups and denial for an
   unrelated group. To revoke one of two apps, remove its GUID, keep the
   remaining GUID and reprovision. Verify the old index disappeared, the
   removed app is denied and the retained app still works. The workflow
   requires at least one app.
4. Confirm production's own inputs before promotion. To roll back, restore
   that environment's previous approved settings and force provisioning
   of the reviewed revision. Recheck both access and denials.

## Failure and diagnosis

```mermaid
flowchart TD
    A[Identity deploy] --> B{Correct tier, RG and canonical custom host?}
    B -- No --> X[Stop before provisioning]
    B -- Yes --> C{Expected hostname bound and expected data endpoint exists?}
    C -- No --> Y[Stop before publishing code]
    C -- Yes --> D{Hosted site and both configured Table routes match?}
    D -- No --> Z[Worker refuses startup; no Profile read or write]
    D -- Yes --> I{Bearer present and valid for the exact operation?}
    I -- No --> F[401 missing bearer or 403 denied; no row lookup]
    I -- Yes --> R{Row exists in this account?}
    R -- No --> N[404 here; no cross-environment lookup]
    R -- Yes --> S[Return authorized response]
```

The [deployment gate](../scripts/check_identity_environment.py) checks the job's declared stage, resource-group name, prefix, custom hostname and explicitly projected Table routes at the start of provisioning (before the existing app-settings projection) and again in the project-level `predeploy` hook, even if provisioning is skipped. This separate routing check uses only ARM hostname-binding and storage-resource metadata immediately before code publication; missing/wrong bindings, a sibling tier's hostname bound here, or wrong storage metadata stop publication. The custom binding may be supplied by reviewed environment configuration; this check never guesses it.

At provider startup the [runtime guard](../src/Niobium.Identity.API.Core/ProfileEnvironmentBoundary.cs) pins the platform site to the map, cross-checks the existing Functions environment when it explicitly declares TEST or PROD, and verifies **both** the Functions Table route and any higher-priority SDK override. Only the same account's HTTPS root is accepted (the SDK's optional override also accepts its bare account hostname). No opposite-tier, package-account, query, credentials or arbitrary endpoint fallback. Known hosted sites are always pinned by platform site name, including when no explicit tier label is set; an unknown hosted site cannot pass without an explicit map update. Unhosted local development can use an emulator or separate development account, not either known hosted data account. The guard does not read a row or log the supplied endpoint. A token for PROD sent to TEST does not change routing: TEST applies its own ACL and reads only its own account if authorized.

## Verification, activation and rollback

1. Review the host/app/resource group/account map, Bicep outputs, consumer map and independent TEST/PROD workload grants together. Check approved caller *and* operations/partitions against the owning environment's identity metadata. Do not export app-setting inventories, bearer tokens, profile contents or mailbox details as proof. Where an ACL is managed outside IaC, establish how the approved **same-environment** settings will be retained through reprovisioning before allowing that release. Never insert a blanket grant or patch production authorization as a side effect of TEST repair.
2. Run `python3 -m unittest discover -s scripts -p 'test_*.py'` and the repository's Core tests. Cases cover both matching directions, wrong hosts/accounts, incomplete configuration, SDK override precedence, synthetic same-audience callers under distinct exact ACLs, unauthorized writes and missing grants. CI's verify workflow builds/tests feature branches without touching real Profiles. Deployment and running code are separate evidence.
3. Verify the built commit on the intended TEST host first. In a separately approved acceptance window use only its dedicated synthetic caller, logical App ID, Profile ID and fixtures. Confirm the expected read and denial evidence with sanitized diagnostics. If that fixture is absent or denied, report 404 vs 403 accurately; a consumer may wrap the downstream error as a 500. Never probe a real PROD customer, create an invoice to test routing, seed PROD data, or fake a successful status. ARM metadata checks cannot prove live effective permissions or a successful Profile data read.
4. Publication is not an inert documentation check: the Azure workflow's PR-to-main event deploys to shared TEST; a main push selects TEST and PROD jobs. The [project hooks](../azure.yaml) validate the routing assumptions. A code-only release may skip provisioning. Review the actual deployment steps before drawing conclusions about changed settings. Coordinate the shared windows first. Ordinary pushes to slash-bearing feature branches match the separate verify workflow's `feature/**`; do not rely on the deployment workflow's `"*"` (single-segment) branch glob to certify such a push. Verify actual event/runs, not assumptions. Only reviewed deployment of the new revision activates runtime enforcement.
5. On failure, stop the release and preserve tier, commit and safe error category. Repair *that environment's* reviewed binding, Table endpoint or exact ACL/fixture, then rerun the normal gate. If rollback is necessary, restore a previously verified same-tier revision/configuration through the normal reviews and re-check the same bindings. Do not remove guardrails, direct-push main, borrow the other environment's credentials, or widen grants as a shortcut.

On 12 December 2026 NZDT, read-only ARM metadata confirmed both listed custom bindings and both listed data-account HTTPS Table endpoints. The two Invoicing user-assigned managed-identity registrations have different client IDs; that does not attest which identity a running client used or which grants were active. This observation was not a read of either account's Profile rows, a complete ACL inventory, a deployed binary attestation or verification of active app-setting values. The new gates and synthetic tests require normal independent review and rollout before they can describe live behavior.
