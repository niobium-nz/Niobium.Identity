# Reuse the shared deployment settings convention

Identity uses the shared deployment pattern in stages. Check the
[current rollout status](#identity-adoption-status) before changing inputs. The
[Invoicing settings flow](https://github.com/niobium-nz/Niobium.Invoicing/blob/9ddad322b1d90d0335d5a256c2bc6f5cd1af72fa/docs/delivery-and-operations.md#provisioning-and-settings-flow)
and [Notification provisioning guidance](https://github.com/niobium-nz/Niobium.Notification/blob/7ba6eb7d7da104a0f552d54f712cc1f647248b5a/docs/delivery-and-operations.md#provisioning-and-credentials)
are the verified shared examples. [Identity #35](https://github.com/niobium-nz/Niobium.Identity/issues/35) tracks this documentation and routing correction.

<a id="rule-deployment-settings"></a>

<!-- rule:deployment-settings -->
For every Key Vault setting, use the same full APPSETTING_KV_ name for the GitHub environment secret and the Publish variable. Use APPSETTING_ for ordinary settings. Follow the key-cutover decision: preserving existing cryptographic material is not required for this refactoring; use the reviewed fresh-input handoff, with no key rotation or existing-data migration. Use independent values and matching resources per tier. Keep secret values out of parameters, source, logs and fixtures. Review reference resolution, skipped provisioning and cleanup. Use the generic hooks.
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
| GitHub environment secret and runner input | `APPSETTING_KV_EXAMPLE__SETTING` | `APPSETTING_KV_EXAMPLE__SETTING` |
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

## GitHub environment secret names

**Copy the complete name, including `APPSETTING_KV_`, to both sides of
the mapping.** Store each value in the corresponding GitHub environment.
A repository default with the same name could supply another tier's input.
The generic hook writes the selected vault. Bicep supplies a versionless
reference to the Function App. The app receives the resolved setting
without either deployment prefix.

### TEST signing and password settings

Use these names for the deployed [#34 signing and password configuration](https://github.com/niobium-nz/Niobium.Identity/issues/34); see the [dated release evidence](../authentication/rollout-and-acceptance.md#signing-and-delivered-code-configuration-31-december-2026).

```yaml
APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY: ${{ vars.APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY }}
APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE: ${{ secrets.APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE }}
APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY: ${{ secrets.APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY }}
APPSETTING_KV_PASSWORD_HASH_KEY: ${{ secrets.APPSETTING_KV_PASSWORD_HASH_KEY }}
```

| GitHub environment secret and Publish variable | Key Vault secret | Function App setting |
| --- | --- | --- |
| `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE` | `IDENTITYSERVICEOPTIONS--IDTOKENPRIVATEKEYPASSCODE` | `IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE` |
| `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY` | `IDENTITYSERVICEOPTIONS--IDTOKENPRIVATEKEY` | `IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY` |
| `APPSETTING_KV_PASSWORD_HASH_KEY` | `PASSWORD-HASH-KEY` | `PASSWORD_HASH_KEY` |

TEST and PROD use the same signing configuration: an encrypted RSA PKCS#8 private key, a separate passphrase, and an ordinary environment variable containing only the matching SubjectPublicKeyInfo public PEM. The key material and passphrase must be independent per tier. Test the same signing and verification code; never share a private key or passphrase with a verifier. The [token builder](https://github.com/niobium-nz/Niobium/blob/152ec113e6c434f7e16af75e2411b016dd0d979f/Niobium.Platform.Identity/BearerTokenBuilder.cs#L57-L71)
and [verifier](https://github.com/niobium-nz/Niobium/blob/152ec113e6c434f7e16af75e2411b016dd0d979f/Niobium.Platform.Identity/PrincipalParser.cs#L12-L25)
import the PEM directly. The [password handler](../../src/Niobium.Identity.API.Core/PasswordLoginRequestHandler.cs)
uses the exact UTF-8 text of `PASSWORD_HASH_KEY`. Even a trailing newline
changes password verification.

<a id="existing-test-deployment"></a>

### Existing TEST deployment and fresh inputs

The owner has superseded the prior preserve-existing-material requirement.
Follow the [key-cutover requirements and table/field handoff](key-cutover-impact.md).
A missing GitHub secret says nothing about the current vault entry. Do not
retrieve existing key material merely to prepare this refactoring; the
authorized custodian can supply new independent material for the reviewed
configuration change. Keep secret values private. Key rotation and
migration of existing data are out of scope.

<a id="generate-fresh-test-keys-only-for-initial-setup-or-planned-rotation"></a>

### Generate fresh TEST inputs for the reviewed cutover

Changing the signing pair requires matching verifier configuration,
including
[Invoicing](https://github.com/niobium-nz/Niobium.Invoicing/blob/6041b35a94384bb2188c74906f1fd3b59f67b300/docs/configuration-and-development.md).
Old assertions may fail. Existing password verifiers made with a
different password hash key will no longer match. The handoff identifies
affected records and possible resets or new sign-ins; do not migrate them.
Keep the TOTP key separate. The existing generation example below is for
the authorized custodian preparing the reviewed inputs, not a rotation
procedure or permission to modify a running service.

Run in Bash on the custodian's machine with a supported OpenSSL. This prepares only the TEST signing pair. Leave existing password and delivered-code settings unchanged.

```bash
set +x
set -euo pipefail
umask 077
keydir="$(mktemp -d "$HOME/niobium-identity-test.XXXXXXXX")"
openssl rand -hex 32 | tr -d '\r\n' > "$keydir/passphrase.txt"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 |
  openssl pkcs8 -topk8 -v2 aes-256-cbc -v2prf hmacWithSHA256 -iter 200000 \
    -passout "file:$keydir/passphrase.txt" -out "$keydir/private.pem"
openssl pkey -in "$keydir/private.pem" -passin "file:$keydir/passphrase.txt" -check -noout
openssl pkey -in "$keydir/private.pem" -passin "file:$keydir/passphrase.txt" -pubout -out "$keydir/public.pem"
printf 'Private working directory is %s\n' "$keydir"
```

### Supply the approved TEST inputs

In the matching GitHub Actions TEST environments, set or overwrite only these four entries. Use the same public file unchanged in both repositories. Staging entries does not deploy; coordinate the reviewed source and intended signing inputs before allowing either workflow to run. If any command fails, stop and reconcile. Securely retain the encrypted private key and passphrase separately.

```bash
set +x
set -euo pipefail
repo=niobium-nz/Niobium.Identity
gh secret set APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY --repo "$repo" --env test < "$keydir/private.pem"
gh secret set APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE --repo "$repo" --env test < "$keydir/passphrase.txt"
gh variable set APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY --repo "$repo" --env test < "$keydir/public.pem"
gh variable set IDENTITY_ASSERTION_PUBLIC_KEY --repo niobium-nz/Niobium.Invoicing --env test < "$keydir/public.pem"
```

Verify the environment names and the agreed public key distribution.
Remove temporary files after the approved material is secured. Do not
leave the only copy in temporary storage. Uploading a GitHub secret does
not update a running Function App. A subsequent configuration change
needs the reviewed deployment and an actual TEST sign-in; the recorded
31 December release is evidence only for that activation.

### PROD and shared TOTP settings

| GitHub environment secret and Publish variable | Key Vault secret | Function App setting |
| --- | --- | --- |
| `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE` | `IDENTITYSERVICEOPTIONS--IDTOKENPRIVATEKEYPASSCODE` | `IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE` |
| `APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY` | `IDENTITYAPIOPTIONS--TOTPKEY` | `IDENTITYAPIOPTIONS__TOTPKEY` |

The current PROD configuration uses an encrypted private key and its
passcode; an intended encrypted private key must have its matching
passcode and corresponding verification public key. The owner does not
require preserving the previous material for the coordinated change.
The current workflow uses an ordinary verification public key in both
tiers and has no generic PROD password writer. Use the same two signing
vault inputs in the corresponding PROD environment. The difference in
currently provisioned password credentials is a configuration fact, not
a different signing implementation.

```yaml
APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY: ${{ secrets.APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY }}
APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE: ${{ secrets.APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE }}
```

The deployed #49 configuration applies this convention to the separate [TOTP setting transition](../email-registration.md#delivered-code-key-migration)
in each tier. New independent material is acceptable; the current reader
requires equality if both setting names are present. No rotation machinery
or existing-data migration is required.

```yaml
APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY: ${{ secrets.APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY }}
```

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

The [deployment map](../../config/identity-profile-environments.json) and
[Publish jobs](../../.github/workflows/azure-deploy.yml) now contain the #34
source-name mapping qualified by the [31 December release](../authentication/rollout-and-acceptance.md#signing-and-delivered-code-configuration-31-december-2026).
Five #34 vault inputs across the two environments use matching full GitHub
environment secret and runner names. #49 adds one independent delivered-code
key in each tier (4 TEST inputs, 3 PROD inputs in total); the TEST
reference-only list is empty. Both tiers project the public verifier through
the same ordinary variable name.

| Tier | Inputs to the generic writer on each successful Publish | Other inputs |
| --- | --- | --- |
| TEST | `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE`, `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY`, `APPSETTING_KV_PASSWORD_HASH_KEY`, `APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY` | The public half comes from the matching GitHub `test` environment variable. #49 uses one new delivered-code reference. |
| PROD | `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY`, `APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE`, `APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY` | The public half is an ordinary setting from the matching GitHub `prod` environment variable; it is not a vault writer input. There is no PROD password input. |

Before the deployed cutover, TEST verified three fixed references without
writing them, and the PROD runner inputs used the older GitHub environment
secret names `APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY` and
`APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE`. The
current workflow does not fall back to these older sources or to old TEST
reference-only inputs when a new input is missing. Every managed write
creates a new version even when supplied material is unchanged. The integrated #49 migration removes the old [email key](../email-registration.md#operator-setup) writer. It does not read or delete the legacy vault object.

**Release prerequisites and rollback.** The owner has approved the
configuration source change with fresh independent tier material permitted;
rotation and existing-data migration are not requirements. Before opening
the PR, confirm intended TEST inputs and matching public-key configuration
of its verifiers: a PR to main starts the TEST deployment, not only the
build job. Before the normal main merge, confirm both environments'
intended inputs and all affected verifiers. A changed private pair requires
its matching public key; PROD's public setting is still ordinary, so a
fresh PROD private pair must not be activated independently of the
corresponding reviewed public setting and consumer configuration. The
generic input validator now invokes the separate [Identity signing preflight](../../infra/scripts/AssertIdentitySigningInputs.ps1)
before the vault hook's resource lookups and writes in the ValidateOnly,
postprovision and provisioning-skipped paths (ordinary workflow Azure
login takes place earlier). The helper imports the intended direct
signing configuration using the same built-in .NET PEM import APIs as
the shared runtime and compares the matching public components. It accepts
the expected single compact or multiline PEM, requires both RSA components
to be at least 2048 bits for the runtime's RS256 signing, checks the
matching encrypted private key/passcode in each tier, and refuses malformed
or mismatched inputs and incompatible symmetric signing settings with
fixed diagnostics. No key material is written to a file, command
argument, or output by this preflight. This checks the intended direct
settings, not actual deployed worker or consumer trust readiness.
The [effective-signing-binding check](../../infra/scripts/AssertIdentitySigningBindings.ps1)
then checks the existing settings snapshot on provisioned and skipped-
provisioning paths before the generic managed write. It refuses a deployed
symmetric signing setting in either tier, duplicate passcode bindings,
or missing/ambiguous/incompatible direct public
settings. The generic vault writer retains its existing reference,
placeholder, write, receipt and refresh responsibilities. The
[synthetic signing fixture](../../src/Niobium.Identity.API.Core.Tests/InteractiveAppLoginTests.cs)
uses the ordinary shared assertion builder/parser with independent
invented pairs to check that a newly signed assertion requires the matching
consumer verifier. It does not inspect any real key, consumer or session.

Keep workflow, environment map and validation hook on the same reviewed
revision. A rollback to the previous checkout would restore the legacy
source names and reference-only map, **not** undo prior writes or
reestablish old key material. An older PROD workflow would write its legacy source values
again on a successful run. Any staged rollback therefore requires confirming
its own intended, matching configuration before using that workflow,
without automatically recovering old values or retrying an uncertain
partial write. Do not infer that a failed code deployment means no setting
effect: synchronization and reference refresh occur before selected-package
upload. Keep previous and intended versions distinguished in release
evidence; the documented [normal PR/merge triggers](../pr-approval-handoff.md#deployment-triggers)
still apply. This does not imply permission to activate or restore material
as part of source-only work.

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
   versionless binding with the expected vault and secret name. The same
   CLI query returns only the total row count, setting names and matched
   reference names, except a single bounded, exact-name, string-typed
   ordinary public verifier candidate gated by the public PEM labels.
   The total must be an integer within the verifier's conservative 1–4096
   row range and equal the projected name count; a missing or null name
   dropped by JMESPath otherwise hides a row. Private-labelled
   material is excluded. No additional app-settings lookup is needed.
   The hook captures that public candidate in process, uses .NET's public
   PEM import and compares its canonical public components to the
   intended ordinary public setting, without embedding a key in the
   command, saving it, or emitting it in output. It discards the captured
   value after verification. Missing, duplicate, malformed or different
   verifier data and incompatible symmetric or passcode aliases
   block the first managed write. A casing variant or a second spelling
   using `:` in place of `__` also blocks the first write. This is a
   point-in-time configured host check, not proof of active worker
   configuration or independently deployed consumer trust. Confirm the
   mapping before repairing a mismatch.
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

<a id="remaining-rollout-work"></a>

### Release status and remaining rollout work

[Identity #75](https://github.com/niobium-nz/Niobium.Identity/pull/75)
and [Invoicing #196](https://github.com/niobium-nz/Niobium.Invoicing/pull/196)
qualified the changed signing configuration in TEST and PROD. The
[exact release evidence](../authentication/rollout-and-acceptance.md#signing-and-delivered-code-configuration-31-december-2026)
distinguishes public-key equality, native vault verification, real TEST email
sign-in through the existing consumer, and limited read-only PROD checks.
The generic writer has four TEST and three PROD inputs, including the shared
TOTP input in each tier. Future changes still require intended independent
values, correct environment names, and the corresponding verifiers.

[Identity #34](https://github.com/niobium-nz/Niobium.Identity/issues/34)
has the signing configuration and deployed consumer evidence. The separate
positive deployed synthetic username/password test remains open; the real
TEST integration suite uses email proof. Although the supported local
password tests pass and the TEST password key reference was qualified by
the native release, a fresh deployed password fixture requires a legitimate
provisioning path. The [owner handoff](key-cutover-impact.md) identifies
the affected fields; do not recover existing credentials or change rows to
manufacture acceptance.

[The shared TOTP configuration migration](https://github.com/niobium-nz/Niobium.Identity/issues/49)
is complete. Its [Publish mapping](../email-registration.md#delivered-code-key-migration)
uses `APPSETTING_KV_IDENTITYAPIOPTIONS__TOTPKEY` for both the environment
secret and runner variable in each tier. The retired legacy Function
binding is distinct from its old vault object. Preserve the refusal of any
legacy binding before writes; the later shared login and delivery protocol
work is a separate coordinated activation.

Follow the [environment boundary](../identity-profile-environments.md#rule-environment),
[delivery process](../pr-approval-handoff.md), and
[GitHub environment secret names](#github-environment-secret-names) for every
subsequent release. No existing-data migration or rotation system is required.

Run the [hook tests](../../scripts/test_deployment_settings.py) and
[Publish tests](../../scripts/test_identity_selected_package.py) with fictional
inputs and PowerShell. They cover parameter content and restoration, package
isolation, both provisioning paths, a partial write, mismatched bindings,
refresh failure and stale versions. Keep
[release evidence](../authentication/rollout-and-acceptance.md) separate
from these local checks.

### Fresh production signing setup when the old passphrase is unavailable

Do not recover or copy the old passphrase. A different passphrase by itself
does not open the existing encrypted private key. This is one coordinated
setup, not a key-rotation service or a migration of stored users.

1. **Prepare, without activating.** In the approved production secret-management
   process, generate one fresh production-only signing pair and a matching
   new passphrase. Keep the private key encrypted, retain the new material
   securely, and stage only the encrypted private key and passphrase under
   the two **renamed** `APPSETTING_KV_` GitHub `prod` environment secrets
   listed above. First recheck *both* renamed entries by name and all
   queued, running or eligible releases that could consume them. Obtain
   authorization for the exact replacement of each existing entry; GitHub
   cannot reveal the previous values. Staging does not itself deploy, but
   a release could consume these inputs. Do not change legacy secret names, delete vault versions, or send private material in Git,
   logs, or chat.
2. **Prepare the public verifier.** The legacy workflow had a committed
   PROD key. Current main instead maps a GitHub `prod`
   **environment variable** named `APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY`
   directly into the ordinary Publish setting of the same name, without
   a literal fallback or Key Vault write. In repository Settings →
   Environments → `prod` → Environment variables, supply only the public
   half of the fresh pair. Do not use a private key, passphrase, repository
   default or organization variable. GitHub's `vars` context does not prove
   where a value originated: verify the variable is present in the intended
   environment and that no inherited default can fill in for it. Missing
   or mismatched material fails the existing signing preflight before any
   managed write. Staging or source CI does not change running trust.
   Inventory the authorized consumers before releasing. Invoicing's
   [PROD workflow](https://github.com/niobium-nz/Niobium.Invoicing/blob/6041b35a94384bb2188c74906f1fd3b59f67b300/.github/workflows/azure-deploy.yml#L637-L705)
   supplies `IDENTITY_ASSERTION_PUBLIC_KEY`; its
   [deployment mapping](https://github.com/niobium-nz/Niobium.Invoicing/blob/6041b35a94384bb2188c74906f1fd3b59f67b300/scripts/deployment_identity.py#L95-L137)
   reads this GitHub `prod` **environment variable**, not a secret,
   and sets the effective verifier on the configured sign-in path. Supply
   multiline SubjectPublicKeyInfo (`PUBLIC KEY`) PEM with real line breaks;
   do not copy the old compact Identity workflow literal. Inspect
   any path that retains Invoicing's configured fallback separately. A
   source default is not evidence of effective trust. No relying service
   needs the private key or passphrase.
3. **Prove the match before switching.** Validate freshly prepared material
   in the custodian's authorized isolated process; the reviewed pre-write
   check validates the same private key, passphrase and ordinary public half
   before managed writes in Publish. The workflow has no standalone
   validation-only deployment dispatch. Do not open a PR or run full Publish
   merely to validate inputs: success continues to provision or write vault
   values. An
   independent check must match that same public
   half with each intended consumer verifier; compare the canonical public
   key bytes (or their SHA-256 fingerprints), not PEM whitespace or names.
   Share only the match result and revision. Check TEST separately with its
   own material before the PR deployment. Source CI alone proves none of
   these environment matches.
4. **Release together and verify.** Agree the production change window and
   the issuer/consumer deployment order before merging: a change at only
   one end can temporarily break sign-in. Avoid intervening releases that
   could pick up a staged public setting early. Where simultaneous pickup
   is unavailable, plan for a sign-in interruption rather than disabling
   signature, issuer, or audience validation. Changing an environment
   variable alone does not trigger provisioning. When the public key must
   change, use the reviewed provisioning path; a code-only Publish must
   refuse to write private inputs if the deployed public key still differs.
   Exercise sign-in only in the
   isolated TEST fixture. Verify the production release and its effective
   issuer/consumer settings read-only; do not use a production login,
   send email or write application data as a smoke test. Old assertions may
   require a fresh sign-in by the user. If a prerequisite or check fails,
   stop and use an independently verified recovery plan. A code revert
   alone does not restore an earlier vault version; do not promise
   rollback that depends on knowing the missing passphrase.
