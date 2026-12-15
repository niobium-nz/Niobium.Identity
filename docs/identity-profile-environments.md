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

The existing [workload authorizer](../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs) validates signed tokens and the version-specific issuer/audience, requires a single app-only identity and rejects delegated scopes. It authorizes the exact workload *client ID* (v1 `appid`, v2 `azp`), permitted Profile tenant, GET/PUT operation and any required app role. An empty or invalid ACL denies workloads. Each environment's approved grants are authoritative; there is no second caller database. Validate the app's managed identity **client ID**, not the deployment GitHub identity, the user's identity, a principal/object ID or the audience. The release workflow currently configures one read-only grant. The runtime permits multiple explicit grants. These source declarations are not a readback of other grants. Do not copy the other environment's ACL. Until an inventory of all legitimate clients is approved, this change does not independently determine which environment each arbitrarily configured client belongs to. A mistaken explicit grant still needs operator detection and correction. For direct access, it binds the assertion to its application audience and the requested user. [Full authorization contract](authentication/profile-authorization-implementation.md).

## Profile grants

Each grant associates a workload client ID with a registered App ID,
allowed operations and any required role. `IdentityAPIOptions.ProfileWorkloadClients`
can contain W/A1 and W/A2 independently. Grant read on each to permit GET
without PUT. Revoke W/A1 by retaining only W/A2, then verify W/A1 and W/A3
fail while W/A2 continues to work. A different caller needs separate entries.
A registration server needs explicit write access to create profiles.
The [release workflow update](https://github.com/niobium-nz/Niobium.Identity/issues/11)
tracks deploying this full collection with application-neutral names.

### Existing single-grant deployment

In the [Identity repository environments](https://github.com/niobium-nz/Niobium.Identity/settings/environments),
use the same name for a shared variable or secret. Each environment supplies
its own value. Use `TEST_` for test-only inputs regardless of the environment under test.
Keep grants out of repository and organization defaults.

| Required variable in each environment | Value |
| --- | --- |
| `INVOICING_PROFILE_WORKLOAD_CLIENT_ID` | The client ID of that environment's Invoicing Function App workload identity |
| `INVOICING_PROFILE_PARTITION_ID` | Its approved Profile tenant partition in the same Identity environment |

The [deployment workflow](../.github/workflows/azure-deploy.yml) requires both
values before packaging or provisioning. If either is missing or blank, restore
the approved pair in that Identity environment. This existing grant authorizes GET only in that partition. Check both TEST and PROD
deployments when changing these inputs. The ChatGPT client ID has a separate
purpose and confers no Profile grant.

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

The [deployment gate](../scripts/check_identity_environment.py) checks the job's declared stage, resource-group name, prefix, custom hostname and explicitly projected Table routes at the start of provisioning (before the existing app-settings projection) and again in the project-level `predeploy` hook, even if provisioning is skipped. This second check uses only ARM hostname-binding and storage-resource metadata immediately before code publication; missing/wrong bindings, a sibling tier's hostname bound here, or wrong storage metadata stop publication. The custom binding may be supplied by reviewed environment configuration; this check never guesses it.

At provider startup the [runtime guard](../src/Niobium.Identity.API.Core/ProfileEnvironmentBoundary.cs) pins the platform site to the map, cross-checks the existing Functions environment when it explicitly declares TEST or PROD, and verifies **both** the Functions Table route and any higher-priority SDK override. Only the same account's HTTPS root is accepted (the SDK's optional override also accepts its bare account hostname). No opposite-tier, package-account, query, credentials or arbitrary endpoint fallback. Known hosted sites are always pinned by platform site name, including when no explicit tier label is set; an unknown hosted site cannot pass without an explicit map update. Unhosted local development can use an emulator or separate development account, not either known hosted data account. The guard does not read a row or log the supplied endpoint. A token for PROD sent to TEST does not change routing: TEST applies its own ACL and reads only its own account if authorized.

## Verification, activation and rollback

1. Review the host/app/resource group/account map, Bicep outputs, consumer map and independent TEST/PROD workload grants together. Check approved caller *and* operations/partitions against the owning environment's identity metadata. Do not export app-setting inventories, bearer tokens, profile contents or mailbox details as proof. Where an ACL is managed outside IaC, establish how the approved **same-environment** settings will be retained through reprovisioning before allowing that release. Never insert a blanket grant or patch production authorization as a side effect of TEST repair.
2. Run `python3 -m unittest discover -s scripts -p 'test_*.py'` and the repository's Core tests. Cases cover both matching directions, wrong hosts/accounts, incomplete configuration, SDK override precedence, synthetic same-audience callers under distinct exact ACLs, unauthorized writes and missing grants. CI's verify workflow builds/tests feature branches without touching real Profiles. Deployment and running code are separate evidence.
3. Verify the built commit on the intended TEST host first. In a separately approved acceptance window use only its dedicated synthetic caller, logical App ID, Profile ID and fixtures. Confirm the expected read and denial evidence with sanitized diagnostics. If that fixture is absent or denied, report 404 vs 403 accurately; a consumer may wrap the downstream error as a 500. Never probe a real PROD customer, create an invoice to test routing, seed PROD data, or fake a successful status. ARM metadata checks cannot prove live effective permissions or a successful Profile data read.
4. Publication is not an inert documentation check: the Azure workflow's PR-to-main event deploys to shared TEST; a main push selects TEST and PROD jobs. The [project hooks](../azure.yaml) validate the routing assumptions. A code-only release may skip provisioning. Review the actual deployment steps before drawing conclusions about changed settings. Coordinate the shared windows first. Ordinary pushes to slash-bearing feature branches match the separate verify workflow's `feature/**`; do not rely on the deployment workflow's `"*"` (single-segment) branch glob to certify such a push. Verify actual event/runs, not assumptions. Only reviewed deployment of the new revision activates runtime enforcement.
5. On failure, stop the release and preserve tier, commit and safe error category. Repair *that environment's* reviewed binding, Table endpoint or exact ACL/fixture, then rerun the normal gate. If rollback is necessary, restore a previously verified same-tier revision/configuration through the normal reviews and re-check the same bindings. Do not remove guardrails, direct-push main, borrow the other environment's credentials, or widen grants as a shortcut.

On 12 December 2026 NZDT, read-only ARM metadata confirmed both listed custom bindings and both listed data-account HTTPS Table endpoints. The two Invoicing user-assigned managed-identity registrations have different client IDs; that does not attest which identity a running client used or which grants were active. This observation was not a read of either account's Profile rows, a complete ACL inventory, a deployed binary attestation or verification of active app-setting values. The new gates and synthetic tests require normal independent review and rollout before they can describe live behavior.
