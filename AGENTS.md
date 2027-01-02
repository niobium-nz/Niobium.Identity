# Working in Niobium.Identity

## Start, resume and hand off

1. Confirm the repository, branch, target base, HEAD and `git status --short`. Preserve unrelated work. Read any instructions in the directories you plan to change.
2. **Before design or edits**, run `python3 scripts/doc_context.py --task 'short task description'` from the repository root. Use public terms only. Include planned repository-relative paths and tests, for example `python3 scripts/doc_context.py src/Niobium.Identity.API.Server/Profile.cs`. Repeat on resume, scope changes and before handoff. Follow the [agent guidance](docs/development/agent-guidance.md) even when a hook supplied a reminder.
3. Read each matched section and inspect its callers, current implementation and regression checks. For missing matches consult the [task index](docs/README.md) and improve the route. State the rule, behavior to preserve and regression check in the plan and handoff. Distinguish owner decisions, implementation and dated evidence. Report discrepancies before changing behavior. Keep documentation work separate from runtime fixes.

## Design and verification

- Before a substantive replacement, follow [reuse-first design review](docs/development/agent-guidance.md#rule-reuse-design). Record original callers, actual package behavior, sibling implementations, the gap and smallest shared extension. Resolve business requirements before changing contracts. Route repository changes to [repository contracts](docs/development/repository-contracts.md) and Notification work to [shared messaging](docs/development/messaging-reuse.md).

- Keep [Identity headless](docs/authentication/architecture.md). Consumers own their supported applications, business authorization, login UI and exchange endpoints. Identity signs assertions for one logical App ID. Keep consumer names, roles and app lists out of Identity policy and settings.
- [Verified email](docs/email-registration.md) works for any nonempty App GUID independently of Profile grants. Use synthetic TEST fixtures. Use the same ordinary [shared messaging composition](docs/development/messaging-reuse.md) for TEST and PROD. Deployed TEST acceptance stops at notification handoff: never retrieve email or codes, redeem codes or claim receipt/login. Full code verification and consumer outcomes belong to isolated synthetic tests. Never store readable login codes or send production smoke emails.
- Check the [application contract](docs/profile-applications.md) and [workload policy](docs/authentication/profile-authorization-implementation.md). List only clients trusted across all apps in that tier. Check the authenticated client, operation and optional role. Keep route App IDs for storage and direct user assertions. Update [settings](docs/identity-profile-environments.md#profile-grants) and deployment tests with `PROFILE_APP_CLIENT_IDS` changes.
- Read [model contracts](docs/model-contracts.md) before changing a Table model, key, fingerprint, serialized shape or file reference. Use business names with EntityKey attributes. Models own representation, domains own transitions, flows coordinate and adapters persist. Preserve storage identity, public contracts, account-link and authorization safety throughout the cutover. A stored verifier need not remain usable after a key change; no existing-data migration is required. Follow the separate compatibility rollout for legacy public names. The [key-cutover decision](docs/development/key-cutover-impact.md) does not require preserving existing cryptographic material or migrating existing data.

<a id="azure-resource-naming"></a>
<a id="github-environment-settings"></a>
<a id="niobium-wide-integration-environment-boundary"></a>

## Environment safety

- Follow the [environment boundary and Azure naming](docs/identity-profile-environments.md) across Niobium integrations. Keep workload, endpoint, grants, data and fixtures in one tier. Fail closed on mismatches. Never borrow PROD data or grants for TEST. Document the per-tier mapping, checks and remaining gaps for dependency changes. Use consistent GitHub variable and secret names across tiers, with `TEST_` reserved for test inputs including read-only production checks. For each Key Vault input use the identical full `APPSETTING_KV_` name in the GitHub environment and Publish. See [secret names and source migration](docs/development/deployment-settings.md#github-environment-secret-names). Treat current exceptions as migration work.
- Keep credentials, tokens, codes, mailbox and profile data out of commands, prompts, examples, logs and evidence. Inspect scripts before running them. Use [local verification](docs/development/build-and-test.md), update the owning guides and tests, review the complete diff and run `git diff --check`. Report actual results, skips and limits.

## PR review and delivery

Use `feature/` branches and the [PR approval handoff](docs/pr-approval-handoff.md) for changes targeting `main`. Check deployment triggers and authorization **before pushing**. Even documentation PRs can deploy to shared TEST. Follow the [standing TEST direction](docs/pr-approval-handoff.md#standing-test-direction); do not ask for individual approval for isolated TEST work. Main pushes can deploy TEST and PROD. Stay within the authorized tier, scope and reviewed release. Never push directly to main, bypass protection, fabricate status, self-approve or change production data for verification.

For every pushed head and changed integration comparison, require exhaustive independent code review and a distinct security review covering the changes and affected context. Record the base, merge base, head and each reviewer's actual model and reasoning effort. Native automated reviews are supplementary. Address all outstanding findings.

When `niobium-nz` authored the PR, request `5he11`. Otherwise request `niobium-nz`. Verify assignment. If the current head lacks valid formal approval, explicitly start a separate `pr_approver` agent or session for an independent GitHub decision. The delivery session owns verification, review follow-up, fixes, the reviewed merge and deployment monitoring.
