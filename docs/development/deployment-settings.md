# Reuse the shared deployment settings convention

Identity uses the shared deployment pattern in stages. Check the
[current rollout status](#identity-adoption-status) before changing inputs. The
[Invoicing settings flow](https://github.com/niobium-nz/Niobium.Invoicing/blob/9ddad322b1d90d0335d5a256c2bc6f5cd1af72fa/docs/delivery-and-operations.md#provisioning-and-settings-flow)
and [Notification provisioning guidance](https://github.com/niobium-nz/Niobium.Notification/blob/7ba6eb7d7da104a0f552d54f712cc1f647248b5a/docs/delivery-and-operations.md#provisioning-and-credentials)
are the verified shared examples. [Identity #35](https://github.com/niobium-nz/Niobium.Identity/issues/35) tracks this documentation and routing correction.

<a id="rule-deployment-settings"></a>

<!-- rule:deployment-settings -->
Use the existing generic APPSETTING_ and APPSETTING_KV_ deployment convention. Supply the same configuration names, independent values and matching resources per tier. Keep secret values out of generated deployment parameters, source, logs and test fixtures. Review the actual projection, reference resolution, skipped-provision path and cleanup before claiming adoption. Do not add service-specific secret plumbing for a missing shared capability.
<!-- /rule -->

## Responsibilities and setting names

A GitHub environment variable or secret is not automatically present in a
runner. Its reviewed environment configuration provides the inputs for that
tier. The deployment workflow projects them into runner configuration. The
application infrastructure owns application-resource-derived settings; the
reusable Function App module owns host settings and combines generic
application settings with them. Deployment, not application code, selects
the matching resource configuration.

The established convention is `APPSETTING_` for ordinary application
settings and **`APPSETTING_KV_`** (singular SETTING) for secret-backed
settings. The preparation hook removes `APPSETTING_` and passes generic
setting names and placeholders to Bicep. Secret-backed entries retain only
their names and empty placeholders in generated parameters. The host module
removes the remaining `KV_` marker from the app-setting name and converts
underscores to hyphens for the vault secret name. Azure's resolved app
setting follows standard .NET double-underscore nesting.

This example uses an invented, non-credential name. It illustrates the
same convention in both tiers; the two literal values below are invented
non-secret demonstration strings, not keys.

| Representation | TEST | PROD |
| --- | --- | --- |
| Runner input name | `APPSETTING_KV_EXAMPLE__SETTING` | `APPSETTING_KV_EXAMPLE__SETTING` |
| Generic parameter name | `KV_EXAMPLE__SETTING` (empty placeholder) | Same (empty placeholder) |
| App setting | `EXAMPLE__SETTING` (generated reference) | Same name, matching environment vault |
| Secret name | `EXAMPLE--SETTING` | Same name, matching environment vault |
| .NET option | `Example:Setting` | `Example:Setting` |
| Fictional environment-supplied example | `example-test-only` | `example-prod-only` |

No vault reference literal, credential value or real resource ID belongs in
these examples. The deployment-owned secret update and reference refresh use
the selected existing environment. Keep secrets out of parameter files even
temporarily; the established shared hooks separate value transfer from
resource provisioning.

## Failure and delivery evidence

The sibling hooks update the selected vault from the runner and refresh the
Function App references only after successful writes. A failed required update
or refresh fails delivery, rather than deploying a runtime with stale or
unresolved values. Cached references may outlive a vault update; verify
effective resolution, not just the existence of a secret. A successful
ordinary code deployment with provisioning skipped does not establish that
provision hooks ran, and a GitHub environment secret change need not alter
the source diff. The owner-required Identity target is synchronization and
reference refresh once on **every Publish**, including runs with provisioning
skipped. In provisioned runs retain the shared hook responsibility; for
skipped provisioning use a verified existing deployment binding, not a value
or resource from a prior job. A missing or wrong expected binding requires
reviewed provisioning instead of guessing or widening access. Repeated
updates can create new secret versions; the target's release evidence must
make that behavior explicit.

An interrupted sequence can leave part of the intended configuration
updated. Individual writes are not an atomic multi-setting transaction.
Refuse publication on required update or refresh failure, retain the
uncertain outcome and reconcile the intended setting set under the same
reviewed deployment before claiming current reference resolution.

Treat generated deployment parameters as temporary. The sibling cleanup
restores the original parameter file; normal completion does not establish
cleanup on every failure path. Verify restoration and absence of secret
values in leftovers or logs. Keep runtime secret inputs distinct from
`TEST_` fixture inputs; neither a synthetic test setting nor a missing
production value selects a different runtime authority.

## Identity adoption status

The [investigation for #34](https://github.com/niobium-nz/Niobium.Identity/issues/34#issuecomment-8143431226)
found that the old preparation hook asked Bicep to read every value, even
though the [Function App module](../../infra/function-app.bicep) builds a vault
reference from the name alone. Identity now uses the
[Invoicing placeholder branch](https://github.com/niobium-nz/Niobium.Invoicing/blob/d42054ed94f1d165b620158b2a09b621c4e55c76/infra/scripts/SetAppSettings.ps1#L43-L49).
Ordinary settings still use the environment reader.

### What the current workflow writes

The [deployment map](../../config/identity-profile-environments.json) lists
only the settings owned by the generic writer. The
[Publish jobs](../../.github/workflows/azure-deploy.yml) retain their existing
sources and vault names.

| Tier | Inputs to the generic writer during provisioning | Other inputs |
| --- | --- | --- |
| TEST | None | Signing and password settings still use fixed vault references. |
| PROD | `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY` and `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE` | The signing public key remains an ordinary setting. This writer has no PROD password input. |

The two PROD runner inputs read the corresponding GitHub environment
secrets named `APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY` and
`APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE`. Keep their
existing values. An ordinary provision can create new versions. Neither
job changes ownership of the [email key](../email-registration.md#operator-setup).

1. Publish excludes the `APPSETTING_KV_` inputs from the package command,
   including the build and tests, and unsets them before deploying the selected ZIP.
2. The [preprovision hooks](../../azure.yaml) check the selected environment
   and validate the full set of vault inputs before
   [generating parameters](../../infra/scripts/SetAppSettings.ps1).
   A missing, empty, unexpected or conflicting source stops provisioning.
3. The [postprovision writer](../../infra/scripts/SetKeyVaultSecrets.ps1)
   checks the provisioned site and vault names before any write. It sends
   each value as JSON on Azure CLI standard input and checks the versioned
   secret ID returned by the vault. A failure can leave earlier writes in
   place. Stop deployment and reconcile both values with their owners before
   retrying. A write receipt alone cannot prove the app resolved the new version.
4. [Cleanup](../../infra/scripts/ClearAppSettings.ps1) restores the original
   parameters. Publish refuses a pre-existing backup and retries restoration
   on shell exit if provisioning failed before cleanup. After a forced runner
   termination or an interrupted standalone provision, inspect the workspace
   and restore the original file before retrying. Keep temporary files private.

### Remaining rollout work

[Identity #34](https://github.com/niobium-nz/Niobium.Identity/issues/34) still
covers the TEST sources, reference refresh and effective version checks.
Skipping provisioning still skips the generic writer. Before changing
sources, confirm each environment holds its existing material and exclude
inherited GitHub defaults. Preserve the password key to keep existing
logins working. Follow the [environment boundary](../identity-profile-environments.md#rule-environment)
and [delivery process](../pr-approval-handoff.md). The later
[shared TOTP key change](https://github.com/niobium-nz/Niobium.Identity/issues/49)
requires a separate handoff. Its [approved Publish mapping](../email-registration.md#delivered-code-key-migration)
uses `APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY` for both the GitHub
environment secret and the runner variable. Keep each environment's existing
material. The current email key writer remains in place until that switch.
The signing and password sources keep their existing names.

Run the [hook tests](../../scripts/test_deployment_settings.py) and
[Publish tests](../../scripts/test_identity_selected_package.py) with fictional
inputs and PowerShell. They cover parameter content and restoration, package
isolation, input validation, the CLI request and partial failure. Keep
[release evidence](../authentication/rollout-and-acceptance.md) separate
from these local checks.
