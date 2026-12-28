# Reuse the shared deployment settings convention

This is the owner-required deployment pattern for Identity, not a claim that
the current Identity workflow has already adopted it. The existing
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

Identity's [current environment and registration guidance](../identity-profile-environments.md)
and [existing registration setup](../email-registration.md#operator-setup)
record its current accepted setting and reference checks. The [existing workflow](../../.github/workflows/azure-deploy.yml) is not evidence of adoption of this generic target.
The reviewed current mismatch is documented in the [#34 investigation](https://github.com/niobium-nz/Niobium.Identity/issues/34#issuecomment-8143431226): the existing host module supports generic references, but Identity's preparation hook does not distinguish secret-backed values with the required empty-placeholder branch, its generic writer lacks the sibling reference-refresh behavior, and the Publish block can skip provisioning. The generic
`APPSETTING_KV_` projection and synchronized Publish correction are
tracked by [Identity #34](https://github.com/niobium-nz/Niobium.Identity/issues/34).
This guide does not change or retire those current checks, move a secret,
authorize a new permission, or attest that the new workflow has deployed.

Before that implementation is accepted, trace the current and proposed
setting ownership and failure paths with [reuse-first review](agent-guidance.md#rule-reuse-design).
Use fictional settings to prove parameter placeholders, consistent mapping,
independent tier selection, skipped-provision updates, refresh failure and
cleanup on both success and failure. Recheck the actual effective runtime configuration without exposing
values; record exact release evidence separately. The [environment boundary](../identity-profile-environments.md#rule-environment)
and [delivery process](../pr-approval-handoff.md) remain in force.
