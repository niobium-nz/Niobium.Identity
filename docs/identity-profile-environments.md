# Identity Profile: keep the whole request in one environment

**Niobium-wide convention:** every service-to-service integration stays in the originating environment, from the caller and its workload identity through the receiving host, authorization policy, storage and fixtures. Missing or inconsistent configuration must fail closed. Do not fall back to a production/default service or copy a production row, token or grant to get TEST passing. Apply this rule when adding or changing any Niobium project. The checks described here cover this repository, not a fleet-wide audit.

## What selects the data?

The consumer selects the Identity URL and obtains an Entra app-only access token. The **host** routes the call to a particular Function App. That app's independent effective configuration selects **one Azure Table account**. It is not selected from the caller's JWT, route GUIDs, HTTP Host header or claimed environment. Within that account the provider reads the table named `Profile`:

| Origin | Canonical Identity hostname | Function App and resource group | Profile data account | Package account (not Profile) |
|---|---|---|---|---|
| TEST | `test.api.identity.niobium.co.nz` | `niobiumidentity-func-test` in `rg-niobium-identity-test` | `niobiumidentitystdtest` | `niobiumidentityststest` |
| PROD | `api.identity.niobium.co.nz` | `niobiumidentity-func-prod` in `rg-niobium-identity-prod` | `niobiumidentitystdprod` | `niobiumidentitystsprod` |

The [reviewed environment map](../config/identity-profile-environments.json) is consumed by the deployment preflight and the provider binary. The provider's [Profile function](../src/Niobium.Identity.API.Server/Profile.cs) uses **PartitionKey = logical App ID, RowKey = consumer-selected Profile ID**. The Entra directory tenant, API resource and client ID serve separate purposes. See [the application contract](profile-applications.md). There is no test/prod segment in either key, and the same keys in two accounts can refer to two unrelated rows. Isolation happens *before* the lookup; adding a key prefix would change the persisted contract and is not the fix.

[Deployed Bicep](../infra/main.bicep) supplies `AzureWebJobsStorage__tableServiceUri` from the application data account. The [5.0.0 Table client factory](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Database.StorageTable/AzureTableClientFactory.cs) prefers `StorageTableOptions:FullyQualifiedDomainName` if present, otherwise uses `AzureWebJobsStorage:tableServiceUri`. Package storage is separate. Seeing the right hostname in DNS, or merely seeing the correct storage account in ARM, does **not** prove the running process selected the correct Table endpoint.

## Successful request

```mermaid
sequenceDiagram
    participant C as Consumer TEST
    participant E as Entra workload token service
    participant H as Identity TEST / Profile
    participant T as TEST Profile Table
    C->>C: Authorize the action and select the TEST app
    C->>E: Request Profile resource as the TEST managed identity
    E-->>C: App-only token for the configured resource
    C->>H: GET TEST hostname /profile/{tenant}/{user}
    H->>H: Verify signature, issuer, audience, lifetime and app-only claims
    H->>H: Match caller client ID, Read and any required role
    H->>T: Read App ID and Profile ID from TEST account fixed at startup
    T-->>H: Fixture row, or missing
    H-->>C: 200 if present or 404 with the missing marker if absent
```

PROD follows the same sequence with its own host, provider configuration, calling identity, grants, data account and production records. Both deployments currently declare the **same** Entra directory/resource application in source. A valid token for that resource is **not** proof of environment, a right to fetch any Profile, or an invoice entitlement. Do not substitute the DNS name for the configured Entra audience or assume separate audiences exist.

The [workload authorizer](../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs)
checks the signed client ID, operation and any required role. A trusted
workload can select any logical app in this environment. A direct user
assertion stays bound to its own application and subject. See
[the authorization contract](authentication/profile-authorization-implementation.md).
An incorrect client entry can grant access to every partition. Check the
actual managed identity in each environment before adding it.

## Profile grants

In [GitHub environments](https://github.com/niobium-nz/Niobium.Identity/settings/environments),
configure each environment independently. Use the same names in `test` and
`prod`. Keep registration data out of repository and organization defaults.
Use `TEST_` only for test fixtures, including read-only checks in production.
The Azure deployment uses the repository Actions variables `AZURE_CLIENT_ID`,
`AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`. A same-named Actions secret
also works when the variable is unset. Use one source per setting. These
identify the deployment context. The owner chose one OIDC deployment
identity across environments to reduce maintenance. Each GitHub federation
subject must be authorized. The principal can exercise its combined Azure
permissions, so restrict who can publish and review its role assignments.
The running services retain their respective managed identities. Do not
copy the Actions client ID into the Profile client list.

| Identity environment variable | Value in each tier | Runtime field per client |
| --- | --- | --- |
| `PROFILE_APP_CLIENT_IDS` | Required comma-separated list of distinct managed identity client GUIDs. A single GUID works. | `ClientId` |
| `PROFILE_APP_CAN_READ` | Optional, defaults to `true` | `CanRead` |
| `PROFILE_APP_CAN_WRITE` | Optional, defaults to `true` | `CanWrite` |
| `PROFILE_APP_REQUIRED_ROLE` | Optional case-sensitive role required in addition to client membership | `RequiredRole` |

### Retired settings

Disregard the following names in historical instructions. [The current
workflow](../.github/workflows/azure-deploy.yml) reads the plural client
list directly. It does not fall back to any previous name.

| Historical name | Current treatment |
| --- | --- |
| `INVOICING_PROFILE_WORKLOAD_CLIENT_ID`, including earlier `TEST_` or `PROD_` variants, and `PROFILE_APP_CLIENT_ID` | Place the approved managed identity client GUID in `PROFILE_APP_CLIENT_IDS` for that tier. Review its wider access before doing so. A single GUID is valid. |
| `INVOICING_PROFILE_PARTITION_ID` and its environment-prefixed variants, `PROFILE_APP_ID` | Remove. The consumer chooses a logical App ID and sends it on the request. There is no provider-side partition list. |
| `PROFILE_APP_GRANTS` | Remove. [The deployment helper](../scripts/profile_grants.py) applies the same read and write defaults and optional role to every listed caller. |
| `EMAIL_REGISTRATION_APP_IDS` | Remove. Neither an email registration list nor the Profile caller list selects apps eligible for sign-up. |

The SDK option `ProfileOptions.ProfileAppID` still identifies the Entra API
resource for a workload token. In Identity the matching resource is
`IdentityAPIOptions.ApplicationID`. Keep both resource settings. Neither
is the consumer's logical App ID, which remains part of the request and
[storage contract](model-contracts.md#registration-and-profile-keys).

### Identifying a workload and its apps

Use the **client ID** of each service's managed identity in the current
Azure subscription. Its principal ID serves Azure RBAC. The deployment
principal, OAuth client and Profile resource have separate purposes.

```sh
az identity show -g "$CALLER_RESOURCE_GROUP" -n "$MANAGED_IDENTITY_NAME" --query clientId -o tsv
```

For two synthetic workloads the entire variable value could be
`11111111-1111-4111-8111-111111111111,22222222-2222-4222-8222-222222222222`.
Do not add quotes, brackets or logical App IDs. Every trusted client can
perform its permitted operations on every Profile partition in this tier.
The consumer chooses its supported apps. Adding a group requires no
Identity deployment. Email sign-up is independent of this list.

### Matching Invoicing to Identity

The [consumer example](profile-applications.md#matching-invoicing-to-identity)
covers the two repository settings, exact Azure lookup commands and rollout.
Only the caller client IDs are configured in Identity.

### Scope and verification

For a consumer that needs both GetProfile and SetProfile, leave both operation
flags unset to get the read/write defaults, or explicitly enable both.
The workflow applies the same permissions to the whole list. Use lowercase
`true` or `false` and enable at least one operation. Role names allow
1 to 120 letters, digits or `_.:-` characters. PUT allows both
[create-only writes](profile-applications.md#reading-and-creating-a-profile)
and updates.

1. Check client IDs against the intended environment. [Validation](../scripts/profile_grants.py)
   trims whitespace and normalizes GUID casing. It rejects missing, blank,
   zero, malformed or duplicate entries before packaging. The [settings hook](../infra/scripts/SetAppSettings.ps1)
   generates indexed `IdentityAPIOptions.TrustedProfileClients` entries.
   The [site module](../infra/function-app.bicep) merges app settings by default.
   After provisioning the workflow checks that every intended value is present,
   removes only obsolete indexed Profile settings and reads the policy back
   again. This includes old partition grants and optional roles removed from
   the configuration. A code-only run checks the policy without changing it.
   Unknown keys or aliases stop deployment for operator review.
2. For configuration-only changes run **Azure Deployment** with
   `force_provision=true` on the reviewed feature branch for TEST. A main
   dispatch targets both TEST and PROD. Workflow and infrastructure changes
   also trigger provisioning. Readback checks every value and rejects extra
   indexes, aliases and obsolete partition grants without logging values.
3. Verify in TEST that two approved clients can access distinct apps, an
   unlisted client is denied, and a direct user's assertion cannot cross
   apps. To revoke a client remove its GUID, keep at least one valid caller,
   reprovision and check the old index disappeared. Confirm the other caller
   still works. Revocation applies across all apps and leaves users and data intact.
4. To roll back, restore the matching reviewed revision and its same-tier
   configuration together. The new host ignores old grants. Provisioning
   new settings before publishing code can briefly deny workload calls on
   the previous host. Verify both tiers after deployment.

## Failure and diagnosis

```mermaid
flowchart TD
    A[Identity deploy] --> B{Correct tier, RG and canonical custom host?}
    B -- No --> X[Stop before provisioning]
    B -- Yes --> C{Expected hostname bound and expected data endpoint exists?}
    C -- No --> Y[Stop before publishing code]
    C -- Yes --> D{Hosted site and both configured Table routes match?}
    D -- No --> Z[Worker refuses startup before Profile access]
    D -- Yes --> I{Bearer present and valid for the exact operation?}
    I -- No --> F[401 for missing bearer or 403 for denied access]
    I -- Yes --> V{Operation}
    V -- GET --> R{Row exists in this account?}
    R -- No --> N[404 with missing marker]
    R -- Yes --> S[Return authorized response]
    V -- Create --> Created["If-None-Match: * returns 201 on creation or 412 on conflict"]
    V -- Merge --> M[Check existing row and the JSON ETag if supplied]
```

The [deployment gate](../scripts/check_identity_environment.py) checks the job's declared stage, resource-group name, prefix, custom hostname and explicitly projected Table routes at the start of provisioning (before the existing app-settings projection) and again in the project-level `predeploy` hook, even if provisioning is skipped. This separate routing check uses only ARM hostname-binding and storage-resource metadata immediately before code publication; missing/wrong bindings, a sibling tier's hostname bound here, or wrong storage metadata stop publication. The custom binding may be supplied by reviewed environment configuration; this check never guesses it.

At provider startup the [runtime guard](../src/Niobium.Identity.API.Core/ProfileEnvironmentBoundary.cs) pins the platform site to the map, cross-checks the existing Functions environment when it explicitly declares TEST or PROD, and verifies **both** the Functions Table route and any higher-priority SDK override. Only the same account's HTTPS root is accepted (the SDK's optional override also accepts its bare account hostname). No opposite-tier, package-account, query, credentials or arbitrary endpoint fallback. Known hosted sites are always pinned by platform site name, including when no explicit tier label is set; an unknown hosted site cannot pass without an explicit map update. Unhosted local development can use an emulator or separate development account, not either known hosted data account. The guard does not read a row or log the supplied endpoint. A token for PROD sent to TEST does not change routing: TEST applies its own ACL and reads only its own account if authorized.

## Verification, activation and rollback

1. Review the host/app/resource group/account map, Bicep outputs, consumer map and independent TEST/PROD workload grants together. Check approved caller *and* operations against the owning environment's identity metadata. Do not export app-setting inventories, bearer tokens, profile contents or mailbox details as proof. Where an ACL is managed outside IaC, establish how the approved **same-environment** settings will be retained through reprovisioning before allowing that release. Never insert a blanket grant or patch production authorization as a side effect of TEST repair.
2. Run `python3 -m unittest discover -s scripts -p 'test_*.py'` and the repository's Core tests. Cases cover both matching directions, wrong hosts/accounts, incomplete configuration, SDK override precedence, synthetic same-audience callers under distinct exact ACLs, unauthorized writes and missing grants. CI's verify workflow builds/tests feature branches without touching real Profiles. Deployment and running code are separate evidence.
3. Verify the built commit on the intended TEST host first. In a separately approved acceptance window use only its dedicated synthetic caller, logical App ID, Profile ID and fixtures. Confirm the expected read and denial evidence with sanitized diagnostics. If that fixture is absent or denied, report 404 vs 403 accurately; a consumer may wrap the downstream error as a 500. Never probe a real PROD customer, create an invoice to test routing, seed PROD data, or fake a successful status. ARM metadata checks cannot prove live effective permissions or a successful Profile data read.
4. Publication is not an inert documentation check: the Azure workflow's PR-to-main event deploys to shared TEST; a main push selects TEST and PROD jobs. The [project hooks](../azure.yaml) validate the routing assumptions. A code-only release may skip provisioning. Review the actual deployment steps before drawing conclusions about changed settings. Coordinate the shared windows first. Ordinary pushes to slash-bearing feature branches match the separate verify workflow's `feature/**`; do not rely on the deployment workflow's `"*"` (single-segment) branch glob to certify such a push. Verify actual event/runs, not assumptions. Only reviewed deployment of the new revision activates runtime enforcement.
5. On failure, stop the release and preserve tier, commit and safe error category. Repair *that environment's* reviewed binding, Table endpoint or exact ACL/fixture, then rerun the normal gate. If rollback is necessary, restore a previously verified same-tier revision/configuration through the normal reviews and re-check the same bindings. Do not remove guardrails, direct-push main, borrow the other environment's credentials, or widen grants as a shortcut.

On 12 December 2026 NZDT, read-only ARM metadata confirmed both listed custom bindings and both listed data-account HTTPS Table endpoints. The two Invoicing user-assigned managed-identity registrations have different client IDs; that does not attest which identity a running client used or which grants were active. This observation was not a read of either account's Profile rows, a complete ACL inventory, a deployed binary attestation or verification of active app-setting values. See [later release evidence](authentication/rollout-and-acceptance.md#registration-release-evidence) for TEST usage and remaining checks.
