# Copilot instructions

Follow [AGENTS.md](../AGENTS.md) and the instructions nearest each changed file.
Before design or edits, on resume, when scope changes and before handoff, run
`python3 scripts/doc_context.py --task 'short task description'` from the root.
Include repository-relative source and test paths. Keep private values out of prompts.
Read the matching [guides](../docs/README.md), verify behavior in source and tests
and report the rule, regression check, result and remaining uncertainty.

Keep email verification independent of Profile grants. Preserve exact app and
subject checks for user assertions and the separate trusted workload path.
Use local synthetic fixtures. The [review process](../docs/pr-approval-handoff.md)
also applies to documentation PRs, which can deploy to TEST.
