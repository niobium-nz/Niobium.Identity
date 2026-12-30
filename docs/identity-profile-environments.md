# Identity Profile: keep the whole request in one environment

The Niobium integration policy applies to each service dependency. Document
the mapping for every tier, how it was verified and what remains unknown.
This guide covers the Identity provider. Check the consumer separately.

## What selects the data?

<a id="rule-environment"></a>

<!-- rule:environment -->
Keep the workload, endpoint, grants, data and fixtures in one tier. Deployment checks the environment map and supplies the data account and workload identity. The worker validates ordinary settings and uses the shared Table factory. Keep authorization independent. Use the std account for application data and sts for packages. Never borrow production data or credentials to repair TEST.
<!-- /rule -->

The consumer selects the Identity URL. Its workload obtains an Entra
app-only token for the Profile API. The Function App's effective configuration
selects one Table account before lookup. A JWT, HTTP Host header or route GUID
cannot select the data account.

| Origin | Canonical Identity hostname | Function App and resource group | Profile data account | Deployment package account |
|---|---|---|---|---|
| TEST | `test.api.identity.niobium.co.nz` | `niobiumidentity-func-test` in `rg-niobium-identity-test` | `niobiumidentitystdtest` | `niobiumidentityststest` |
| PROD | `api.identity.niobium.co.nz` | `niobiumidentity-func-prod` in `rg-niobium-identity-prod` | `niobiumidentitystdprod` | `niobiumidentitystsprod` |

Deployment preflight uses the [environment map](../config/identity-profile-environments.json).
The worker has no site catalog.
The [Profile Function](../src/Niobium.Identity.API.Server/Profile.cs)
uses the logical App ID as partition and the consumer's Profile ID as row key.
The same keys in different accounts can address unrelated rows. Preserve
the [key contract](profile-applications.md) without a tier prefix.

### Azure resource naming

Use `rg-niobium-<service-slug>-<env>` for resource groups and
`<prefix>-<abbr>-<env>` for named resources such as Functions and vaults.
Identity uses service slug `identity` and prefix `niobiumidentity`. Use
`<prefix>sts<env>` for Functions deployment packages and `<prefix>std<env>`
for application data. See the [Azure naming guide](https://github.com/niobium-nz/Niobium.DevOps/blob/f437f5a77dbec45296c0586b5bbe828d36eeb38b/docs/azure-resource-naming.md)
and [current DevOps documentation](https://github.com/niobium-nz/Niobium.DevOps/tree/main/docs).

[Bicep](../infra/main.bicep) supplies the `AzureWebJobsStorage` Blob and
Table endpoints from the data account. The [5.0.182 Table client factory](https://github.com/niobium-nz/Niobium/blob/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5/Niobium.Database.StorageTable/AzureTableClientFactory.cs)
prefers a nonblank `StorageTableOptions:FullyQualifiedDomainName` over
`AzureWebJobsStorage:tableServiceUri`. Identity rejects that override at startup.
DNS and ARM metadata alone cannot establish the effective SDK endpoint.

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
    H->>T: Read App ID and Profile ID from TEST configured account
    T-->>H: Fixture row, or missing
    H-->>C: 200 for a valid row, ordinary 404 for absence or ordinary 409 for ambiguity
```

PROD follows the same sequence with its own host, provider configuration, calling identity, grants, data account and production records. Both deployments currently declare the **same** Entra directory/resource application in source. A valid token for that resource is **not** proof of environment, a right to fetch any Profile, or an invoice entitlement. Do not substitute the DNS name for the configured Entra audience or assume separate audiences exist.

The [workload authorizer](../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs)
checks the signed client ID, operation and any required role. A trusted
workload can select any logical app in this environment. A direct user
assertion stays bound to its own application and subject. See
[the authorization contract](authentication/profile-authorization-implementation.md).
An incorrect client entry can grant access to every partition. Check the
actual managed identity in each environment before adding it.

## Deployment settings convention

Follow the [shared APPSETTING_KV_ convention](development/deployment-settings.md) for the owner-required generic deployment design. That guide distinguishes the sibling implementation from Identity's current gap (#34). The checks below describe the current deployed behavior; the design correction does not waive the same-environment boundary or prove new configuration has been deployed.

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
   zero, malformed or duplicate entries before packaging. The same script projects
   indexed `IdentityAPIOptions.TrustedProfileClients` entries. The
   [settings hook](../infra/scripts/SetAppSettings.ps1) generates the
   Bicep parameter references from the projected environment variables.
   The [site module](../infra/function-app.bicep) merges app settings by default.
   After provisioning the workflow checks that every intended value is present,
   removes only obsolete indexed Profile settings and reads the policy back
   again. This includes old partition grants and optional roles removed from
   the configuration. A code-only run checks the policy without changing it.
   Unknown keys or aliases stop deployment for operator review.
2. For configuration-only changes run **Azure Deployment** with
   `force_provision=true` on the reviewed feature branch for TEST. A main
   dispatch targets both TEST and PROD. Changes to `infra/` or `.github/workflows/azure-deploy.yml` also
   trigger provisioning. A change to another workflow alone does not. Readback checks every value and rejects extra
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
    C -- Yes --> D{Valid data endpoint, single route and workload settings?}
    D -- No --> Z[Worker refuses startup before Profile access]
    D -- Yes --> I{Bearer present and valid for the exact operation?}
    I -- No --> F[401 for missing bearer or 403 for denied access]
    I -- Yes --> V{Operation}
    V -- GET --> R{Row exists in this account?}
    R -- No --> N[Ordinary 404 for absence]
    R -- Yes --> K{Unambiguous fields?}
    K -- Yes --> S[Return authorized response]
    K -- No --> A409[Ordinary 409 for ambiguity]
    R -- Lookup failure --> L503[503 unavailable]
    V -- Create --> Created["If-None-Match: * returns 201 on creation or 412 on conflict"]
    V -- Merge --> M[Read the authorized row and preserve field spelling]
    M -- Ambiguous --> C409[409 without mutation]
    M -- Lookup failure or unusable ETag --> L503
    M -- Missing --> U404[404: requested write failed]
    M -- Valid --> W[Compare any caller tag and merge against the observed ETag]
    W -- Version conflict --> V412[412 precondition failed]
```

1. The [deployment gate](../scripts/check_identity_environment.py) checks
   stage, resource group, prefix, custom hostname and projected Table routes
   before provisioning and again in `predeploy`, even on code-only runs.
   Before publication it checks ARM hostname bindings and storage metadata.
   A missing expected binding, an opposite-tier binding or a wrong data
   endpoint stops publication. The existing predeploy hook also compares
   configured setting names and matches for the data URI, managed
   credential and attached client ID. A stale override, alias or mismatch
   blocks both code-only and provisioned releases. Only names leave the
   CLI and the check prints no values. It cannot establish effective grants.
2. [Core registration](../src/Niobium.Identity.API.Core/DependencyModule.cs)
   validates the data endpoint and selector before serving requests. A
   renamed Function App uses the same settings. A wrong account with
   effective permissions can still accept a request. Restrict each
   workload to its intended account and check inherited permissions.
   An access failure does not authorize trying another account.
3. The provider checks the token against the selected environment's policy.
   A denied request cannot redirect the lookup to another tier. Distinguish
   401 and 403 from the [ordinary GET 404](profile-applications.md#reading-and-creating-a-profile),
   which means absence. A write 404 is a failed write. A consumer may report
   a downstream denial or dependency failure as 500; do not treat these as absence.

## Verification, activation and rollback

1. Compare the map, Bicep outputs, consumer configuration and caller grants.
   Check both the managed identity and its operations in each environment.
   Establish how external grants survive reprovisioning. Keep app settings,
   bearer tokens, identities, profile contents and mailboxes out of evidence.
2. Run the [Python and Core checks](development/build-and-test.md#reproduce-verification-locally).
   Test mismatched deployment plans, invalid settings, Table overrides, missing grants, cross-tier
   callers with a common audience and unauthorized writes.
3. Coordinate shared TEST use. Inspect the [delivery triggers](pr-approval-handoff.md#deployment-triggers)
   and [project hooks](../azure.yaml). Provisioning can change settings,
   references and role assignments. In the #49 candidate a code-only release
   requires the correct preexisting bindings; it does not create an old email
   key or migrate settings. Each Publish writes the supplied managed inputs
   and refreshes the configured references. See [what the deployment can
   verify](development/deployment-settings.md#failure-and-delivery-evidence).
4. Verify the deployed TEST revision first. In an approved acceptance window
   use only dedicated synthetic callers, logical apps, Profile IDs and fixtures.
   Record sanitized read and denial results. Never probe a production customer,
   seed production data or issue invoices to diagnose routing.
5. On failure stop the release. Preserve tier, commit and safe error category.
   Repair the same tier's binding, Table route, exact grant or fixture and
   rerun the normal gate. Roll back code and configuration together through
   [review](pr-approval-handoff.md). Preserve protections and avoid widening
   access.

### Historical metadata check

On 12 December 2026 NZDT, read-only ARM metadata confirmed both listed custom
bindings and data-account HTTPS Table endpoints. The two Invoicing managed
identities had distinct client IDs. This check left running identity,
active grants, deployed binaries, app settings and Profile data unverified.
See [later release evidence](authentication/rollout-and-acceptance.md#registration-release-evidence)
for TEST usage and remaining checks.

## Runtime settings and packaged delivery

Bicep supplies `AzureWebJobsStorage__tableServiceUri` and
`AzureWebJobsStorage__clientId`. The Functions providers bind the corresponding
sections. Only the deployment hooks should transform runner setting names.
The HTTPS data endpoint must be a service root with no credentials, query
or fragment. The workload selector is a nonempty GUID. A local loopback
endpoint can omit the managed identity. Keep the client noninteractive and
remove any `StorageTableOptions__FullyQualifiedDomainName` override before
release. The worker uses the signed Table factory directly. Reads retain
the configured retry policy and writes use one attempt. See
[the repository contract](development/repository-contracts.md).

Apply configuration changes with a normal worker restart. The shared
factory reads the provider when constructing clients and can select a
different cache entry after a change. Its credential chain can include
ambient identities. Verify the effective workload and its account-scoped
grants separately. No environment name or Profile authorization rule
provides storage isolation. Keep local credentials scoped to disposable data.

Until the consumer login migration the deployment still projects a
[delivery descriptor](email-registration.md#configured-delivery-and-consumer-presentation).
Packaging and predeploy verify the tier, subscription, tenant, workload
and resources. The staged [ordinary Notification settings source](development/messaging-reuse.md#app-login-registration)
uses the same matching stage guard and existing assigned identity, with a
separate Service Bus selector and typed-broker namespace. Both inputs
are infrastructure-owned; only predeploy after provisioning (or existing
configuration on a skipped run) requires their positive metadata readback
alongside the Table settings. Packaging before provisioning still uses
the existing descriptor without requiring new host settings. The current
host does not register the held broker merely because options are present.
Startup requires the packaged workload to match the configured client. Only the operator-assisted package selects existing
fixture keys and inspection. The descriptor cannot select the Table
endpoint. Verify the [direct queue sender role](development/messaging-reuse.md#verify-access-to-the-existing-notification-queue)
in each tier. The TEST grant alone does not enable delivery.
