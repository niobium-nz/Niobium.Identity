# Working in Niobium.Identity

Read [model names and contract ownership](docs/model-contracts.md) before adding or
changing a Table model, key, fingerprint, serialized shape or file reference.
Use business property names with EntityKey attributes. Models privately own their
representation; domains own business rules and transitions, flows coordinate,
and framework adapters map/persist. Keep existing key/wire values compatible and
follow the documented separate rollout for legacy public contract renames.

## PR review and delivery

Use the `feature/` prefix for new branches. Follow the [PR approval handoff](docs/pr-approval-handoff.md) for PRs
and reviewed merges into `main`. When `niobium-nz` authored the PR, request
`5he11` as reviewer. If the current head lacks a valid formal approval,
explicitly start a separate `pr_approver` agent or session to make an independent
GitHub review decision. Requesting a reviewer in GitHub only assigns the account.

Keep implementation and approval in separate sessions. The delivery session
owns verification, review fixes, the merge after approval, and monitoring the
resulting deployment. Preserve the restrictions on direct pushes to `main`,
fabricated status, self-approval, and production data changes.

## Azure resource naming

Use `rg-niobium-<service-slug>-<env>` for resource groups and
`<prefix>-<abbr>-<env>` for named service resources such as Functions and
vaults. Functions deployment packages use `<prefix>sts<env>` and application
data uses `<prefix>std<env>`. The `AzureWebJobsStorage` Blob and Table endpoints
in `infra/main.bicep` use the `std` account.
Identity uses the service slug `identity` and compact prefix `niobiumidentity`.
[Azure naming guide](https://github.com/niobium-nz/Niobium.DevOps/blob/f437f5a77dbec45296c0586b5bbe828d36eeb38b/docs/azure-resource-naming.md) · [Current DevOps documentation](https://github.com/niobium-nz/Niobium.DevOps/tree/main/docs)

## GitHub environment settings

Use the same variable or secret name for the same purpose in every GitHub
environment. Each environment owns its values. Use `TEST_` for inputs consumed only by tests, including read-only production checks.
Follow [the application contract](docs/profile-applications.md) and update the
[Profile settings guide](docs/identity-profile-environments.md#profile-grants)
and deployment tests when changing `PROFILE_APP_CLIENT_IDS`. Only list
workloads trusted across every logical app in that environment. Check the
authenticated client, operation and optional role. The consumer selects
its permitted apps. Keep the route App ID for storage and user assertions.
Email registration must work without a Profile grant or an app list.
Keep consumer-specific examples in the integration guides. Avoid consumer
names, business roles and App ID lists in Identity settings and authorization
logic. [TEST verification](docs/email-registration.md#test-inspection) reads
the synthetic Login code privately. Never store readable codes in production
Login or send them from automated production smoke checks.

## Niobium-wide integration environment boundary

For every Niobium service integration, keep the consumer's environment, workload identity,
provider endpoint, authorization grants, backing data and fixtures aligned. Fail closed on
missing or inconsistent routing; never fall back to production for TEST or copy production
grants/data to repair TEST. Maintainers changing a dependency must document the per-tier
mapping, how it is verified and what is not verified. This repository implements the
[Identity Profile environment contract](docs/identity-profile-environments.md).
