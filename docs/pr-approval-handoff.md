# PR review and approval handoff

Use `feature/` branches for changes targeting `main`. The owner authorized
production deployment after reviewed merges during the pre-launch period.
Revisit the production approval policy before going live to customers.
This authority covers normal deployment. Keep production verification
read-only and preserve GitHub protections.
The delivery session stays responsible through verification, independent approval,
merge, and deployment. Native Codex code and security reviews publish findings.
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
   in the PR's **Azure Deployment** run. Check the native code and security
   review summaries for the same head, plus review submissions, inline threads,
   and conversation comments. Address actionable findings and repeat verification
   when the head changes. If a native review failed, use the bot's retry command
   and verify the new result for the current head.
3. If the current head lacks a valid formal approval, explicitly invoke a
   separate `pr_approver` agent or session. Give it the PR URL, base and head SHAs,
   complete diff, check and deployment links, native review summaries, and any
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

For native review, use **All PRs** and **On every push** for code review, and
**All PRs** and **Whenever code review runs** for security review. Verify the
automatic trigger from the bot's receipt for the actual pushed head.
[Codex review settings](https://chatgpt.com/settings/code-review)
