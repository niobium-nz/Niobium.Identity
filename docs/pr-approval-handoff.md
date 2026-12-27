# PR review and approval handoff

Use `feature/` branches for changes targeting `main`. The owner authorized
production deployment after reviewed merges during the pre-launch period.
Revisit the production approval policy before going live to customers.
This authority covers normal deployment. Keep production verification
read-only and preserve GitHub protections.
The delivery session stays responsible through verification, independent approval,
merge, and deployment. Independent agents perform exhaustive code and distinct
security review on every pushed head, including touched code and affected context.
Record exact base/merge base/head and reviewer model/reasoning; any changed head
or integration comparison requires renewed review. Native automated reviews are
supplementary; all actual outstanding findings must still be reconciled.
The independent approver records the formal decision in GitHub.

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
   in the PR's **Azure Deployment** run when explicitly authorized to deploy TEST.
   Inspect actual exhaustive independent code and separate security review receipts
   for the exact comparison, plus any native review summaries, review submissions,
   inline threads and conversation comments. Address actionable findings and repeat
   verification on every pushed head. A stale review or unavailable review quota
   cannot substitute for a fresh authorized independent decision.
3. If the current head lacks a valid formal approval, explicitly invoke a
   separate `pr_approver` agent or session. Give it the PR URL, base and head SHAs,
   complete diff, check and deployment links, the independent exact-head code and
   security review receipts (including actual configured model/reasoning), and any
   outstanding findings. Ask for an independent decision. A GitHub reviewer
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
   the `prod` job's terminal result. Report the commit and result. Investigate
   any failure through the same feature branch process.

If the handoff fails, record the concrete reason and keep the PR open until a
valid current-head approval is available.

The independent review executor is required; optionally use native automatic
review on every push as additional evidence. Keep genuine separate `5he11`
review authorization, current required checks, and branch protection intact.
The delivery session checks workflow deployment triggers **before pushing**;
no branch push/PR deployment or main promotion outside the authorized tier,
scope and reviewed release. Local synthetic evidence does not establish a live
TEST or PROD acceptance.
