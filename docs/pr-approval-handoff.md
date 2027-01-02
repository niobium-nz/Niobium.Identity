# PR review and approval handoff

Use `feature/` branches for changes targeting `main`. The owner authorized
production deployment after reviewed merges during the pre-launch period.
Revisit the production approval policy before going live to customers.
This authority covers normal deployment. Keep production verification
read-only and preserve GitHub protections.
The delivery session stays responsible through verification, independent approval,
merge, and deployment. Independent agents perform exhaustive code and distinct
security review on every pushed head, including touched code and affected context.
Record the base, merge base and head SHAs and each reviewer's actual model
and reasoning effort. Renew both reviews for a new head or changed integration
comparison. Native automated reviews are supplementary. Reconcile all
outstanding findings.
The independent approver records the formal decision in GitHub.

## Standing TEST direction

The owner confirmed on 28 December 2026 NZDT that TEST is disposable:
its data and test messages are synthetic, and a broken TEST deployment is
not an owner-approval concern. Perform legitimate isolated TEST work,
including ordinary deployments, fixture creation, test messages and cleanup,
autonomously without repeated owner approval. Preserve environment boundaries,
independent review, native technical acceptance and separate production scope.

## Deployment triggers

Inspect the actual event and proposed merge commit before delivery. The
[verification workflow](../.github/workflows/verify.yml) and [Azure Deployment](../.github/workflows/azure-deploy.yml)
apply to documentation changes too.

| Event | Expected runs |
| --- | --- |
| Push to `feature/**` | Verification. The deployment push glob `*` matches a single segment and omits slash-bearing branch names. |
| PR targeting `main` | Verification and deployment to shared TEST. |
| Push to `main` after merge | TEST and PROD jobs can start independently. Both results matter. |
| Manual Azure Deployment | TEST, plus PROD on `main`. Review the [provisioning effects](identity-profile-environments.md#scope-and-verification) first. |

The [manual TEST login email request](development/messaging-reuse.md#request-one-test-login-email-from-ci)
is independent of deployment. It runs only on a fresh confirmed dispatch
from `main` after TEST readiness, records notification handoff only and leaves receipt and login completion unverified. No real code or inbox retrieval.

The older [Azure Pipelines definition](../azure-pipelines.yml) targets
`master` and an earlier project name. Use the GitHub checks below for
the current solution.

## Current-head review

<a id="rule-review"></a>

<!-- rule:review -->
Use feature/ branches. Check deployment authorization before pushing. Require exhaustive independent code review and distinct security review for every pushed head and changed comparison. Native reviews are supplementary. Resolve all findings. Verify the build, standing-authorized isolated TEST deployment and formal current-head approval. Start a separate pr_approver session when approval is missing. Recheck the merge tree and monitor the reviewed main deployment through production.
<!-- /rule -->

1. Open or update a ready PR from a feature branch. Confirm the authenticated
   author and request a different reviewer. Use `5he11` for PRs authored by
   `niobium-nz`, and request `niobium-nz` when another account authored the PR.
   Verify the reviewer request is recorded. This is the default assignment.
   Any one valid current-head approval accepted by GitHub is sufficient.
   A TEST environment reviewer and **Prevent self-review** are separate
   optional deployment settings. Honor any configured protections. The PR
   author cannot supply the independent approval.
2. Inspect the workflows for the current head. Require the successful `verify`
   job in **Build and security regression tests** and the successful `test` job
   in the PR's **Azure Deployment** run. Ordinary isolated TEST deployment and
   testing are standing-authorized and do not require individual owner approval.
   Inspect actual exhaustive independent code and separate security review receipts
   for the exact comparison, plus any native review summaries, review submissions,
   inline threads and conversation comments. Address actionable findings and repeat
   verification on every pushed head. A stale review or unavailable review quota
   cannot substitute for a fresh authorized independent decision.
3. If the current head lacks a valid formal approval, explicitly invoke a
   separate `pr_approver` agent or session. Give it the PR URL, base, merge base
   and head SHAs,
   complete diff, check and deployment links, the independent exact-head code and
   security review receipts (including actual configured model/reasoning), and any
   outstanding findings. Include the applicable [design rules and checks](development/agent-guidance.md). Ask for an independent decision. A GitHub reviewer
   request assigns the account. The delivery session starts the review agent.
4. The approver verifies the authorized GitHub identity and its repository
   permissions. It independently inspects the diff and evidence and submits an
   `APPROVE` or `REQUEST_CHANGES` review against the exact head. Approve only
   after the required evidence is complete and the change is ready. The
   delivery session verifies the recorded author, decision, and commit in
   GitHub. One valid current-head approval is sufficient.
5. Before merging, verify the current `main` base, the tested merge tree, the
   current-head approval, resolved review threads, and all required checks.
   Merge through GitHub using the expected head SHA and an authorized connection.
   The `5he11` connection may merge once these conditions are satisfied. Run
   verification and obtain a fresh decision if the proposed merge tree changes.
6. Follow the main push's **Azure Deployment** run for the merge commit through
   the terminal results of both `test` and `prod`. Report the commit and results. Investigate
   any failure through the same feature branch process.

If the handoff fails, record the concrete reason and keep the PR open until a
valid current-head approval is available.

Keep genuine separate `5he11`
review authorization, current required checks, and branch protection intact.
The delivery session checks workflow deployment triggers **before pushing**.
Keep branch pushes, PR deployments and main promotions within the authorized tier,
scope and reviewed release. Local synthetic evidence does not establish a live
TEST or PROD acceptance.
