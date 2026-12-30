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
the source diff. Identity synchronizes the configured inputs and refreshes references on
**every Publish**, including runs that skip provisioning. The shared
postprovision hook owns the provisioned path. For an existing deployment
verify the current site's bindings in the selected subscription before
writing. Repair a missing or wrong binding through reviewed provisioning.
Record version creation and resolution separately in the release evidence.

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
the names managed by the generic writer in `vaultSettings`. During the
transition, `referenceOnlySettings` identifies existing bindings to
check without writing their keys. The
[Publish jobs](../../.github/workflows/azure-deploy.yml) retain their existing
sources and vault names.

| Tier | Inputs to the generic writer on each Publish | Other inputs |
| --- | --- | --- |
| TEST | None | Signing and password settings still use fixed vault references. |
| PROD | `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY` and `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE` | The signing public key remains an ordinary setting. This writer has no PROD password input. |

The two PROD runner inputs read the corresponding GitHub environment
secrets named `APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY` and
`APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE`. Keep their
existing values. Every PROD Publish creates a new version of each. Neither
job changes ownership of the [email key](../email-registration.md#operator-setup).

1. [Publish](../../.github/workflows/azure-deploy.yml) checks the complete set
   of runner inputs before packaging. A missing input, empty secret, literal
   reference in a secret input or conflicting alias stops the run. The
   package command, build, tests and selected ZIP deployment run without
   `APPSETTING_KV_` inputs.
2. When provisioning, the [preprovision hooks](../../azure.yaml) repeat
   validation before [generating parameters](../../infra/scripts/SetAppSettings.ps1).
   The [postprovision hook](../../infra/scripts/SetKeyVaultSecrets.ps1)
   checks the fresh site and vault outputs. When provisioning is skipped,
   Publish calls that script with `-Existing` after the Profile grant check.
   That path ignores earlier provisioning outputs.
3. Both paths check the site and vault resource IDs, then compare each
   versionless binding with the expected vault and secret name. The CLI
   returns only setting names. A casing variant or a second spelling
   using `:` in place of `__` blocks the first write. Confirm the mapping
   before repairing a mismatch.
4. The hook submits only the managed secrets to the selected vault using
   Azure CLI standard input. It requests the versioned ID for each write.
   After all writes succeed it refreshes the site's Key Vault references
   once and polls the [App Service reference status](https://learn.microsoft.com/rest/api/appservice/web-apps/get-app-setting-key-vault-reference).
   Every binding must report `Resolved`. A reference checked without a
   write has no receipt. For writes, compare the active version with the
   vault receipt whenever App Service provides it. A stale or malformed
   version requires a subsequent exact match.

   If App Service omits the active version or returns an empty string,
   check [vault version metadata](https://learn.microsoft.com/cli/azure/keyvault/secret#az-keyvault-secret-list-versions)
   for that managed secret. Require a unique newest creation time, an
   enabled version and an exact match to the full receipt ID. A competing
   version, an ambiguous timestamp or a failed lookup stops publication.
   Report this evidence separately. It confirms the latest vault write.
   It cannot confirm which version App Service cached. Neither check
   reads secret material or proves individual worker usage.
5. Stop on a partial or uncertain write, a failed refresh or an unconfirmed
   version. Some versions can already have changed. Reconcile the entire
   set with the owners before retrying. [Cleanup](../../infra/scripts/ClearAppSettings.ps1)
   restores the original parameters. Publish refuses a pre-existing backup
   and retries restoration on shell exit if provisioning failed before
   cleanup. After a forced termination or interrupted standalone provision,
   check for a leftover backup and restore it before retrying.

### Remaining rollout work

[Identity #34](https://github.com/niobium-nz/Niobium.Identity/issues/34) still
covers transferring the three TEST references to GitHub environment
secrets. Confirm the existing material in the correct environment and
exclude inherited GitHub defaults. Move those names to `vaultSettings`
with the matching Publish projections and retire the temporary
reference-only list. Preserve the password key to keep existing logins
working. Exercise deployed signing and password login separately. Follow the [environment boundary](../identity-profile-environments.md#rule-environment)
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
isolation, both provisioning paths, a partial write, mismatched bindings,
refresh failure and stale versions. Keep
[release evidence](../authentication/rollout-and-acceptance.md) separate
from these local checks.
