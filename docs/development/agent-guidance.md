# How Niobium.Identity agents find and enforce design rules

Start at [AGENTS.md](../../AGENTS.md) and the [task index](../README.md). Use the same process on a new task, after resuming and when handing work to another agent.

<a id="rule-documentation"></a>

<!-- rule:documentation -->
Keep each current rule in one guide. Route task phrases, symbols, code paths and tests to it. Check the decision and actual implementation before editing. Preserve historical evidence and mark superseded guidance. Add a regression case for a missed decision. Regenerate the index, project declarations and hook fingerprints, then run the documentation tests.
<!-- /rule -->

## 1. Supply guidance before design and edits

Verify the repository, branch, target, revision and working tree. From the repository root use a short description without private values. Include the intended repository-relative paths once known.

```sh
python3 scripts/doc_context.py --task "Change a Profile grant"
python3 scripts/doc_context.py scripts/profile_grants.py
```

A Profile grant trusts the workload across every logical app in the tier. Check the authenticated client and preserve the route App ID for partitioning and assertions.

Read the returned sections, trace relevant source and check the named tests. State the rule, affected behavior and regression check in the plan or handoff. Repeat the lookup when paths change. If nothing fits, use the index and improve the route. Keep private records, account details and credentials out of prompts and logs.

On [supported Codex clients](https://developers.openai.com/codex/hooks/), inspect the [hook commands](../../.codex/hooks.json), [lookup](../../scripts/doc_context.py), [catalog](../routes.json) and marked paragraphs. Trust this checkout and approve its two hooks through the normal client controls after review. In the CLI use `/hooks`. The commands use Git, a POSIX shell and Python 3.10 or newer. The prompt hook runs before planning. The patch hook reads file headers from `apply_patch` and supplies newly matched rules. It cannot intercept shell writes. Both hooks are advisory. They use a local lookup, emit only reviewed guide and catalog text, and check the script and rule fingerprints. The approved command reads the helper once, verifies its SHA-256 digest and runs those same bytes. An edit to the helper or routed rules requires a fresh review. Inspect the diff before regenerating the commands and renewing trust.

[Instruction discovery](https://developers.openai.com/codex/guides/agents-md/) depends on the launch directory. In cloud sessions, delegated work or clients without trusted hooks, run the lookup explicitly or pass the results from the launcher. The CLI shows the full match list when a hook truncates it.

## Review reuse before changing an existing design

<a id="rule-reuse-design"></a>

<!-- rule:reuse-design -->
Before substantive replacement, record the original flow and callers, exact shared package behavior, comparable sibling designs, proven gap and smallest reusable dependency or extension. Trace each added route, field, option, adapter and dependency to a requirement. Resolve unanswered business/protocol decisions with the owner, distinguish inference from decision, preserve compatibility, and review old and proposed designs independently before implementation.
<!-- /rule -->

The existing documentation lookup from #30 locates current implementation
rules. A successful lookup, passing new tests or an earlier approval does
not establish that the original design was understood or that the service
owns a new abstraction. [Identity #39](https://github.com/niobium-nz/Niobium.Identity/issues/39)
addresses this recurring problem. Start with a short proportional evidence
record:

1. Identify the original and current flow, callers and their observable
   contract, relevant framework API and resolved source version, and actual
   sibling service/feature examples. Check why the original was replaced.
2. Separate owner requirements, measured current behavior, remaining unknowns
   and engineering inference. Map each proposed new route, field, option,
   adapter and dependency to a requirement. Ask about unresolved business or
   protocol requirements rather than implementing an assumption. Prefer
   existing shared behavior; propose a shared extension only for a concrete
   gap.
3. Record what existing data, wire values, error/conditional behavior and
   consumers would change before deleting a handler or changing a contract.
   Review the old and proposed designs independently as well as the new
   exact-head code/tests. Preserve valid concurrency, recovery and privacy
   requirements from past corrections. Use the normal [PR gate](../pr-approval-handoff.md).

Two concrete review examples:

- The original email sender was a stub. Later code addressed delivery,
  concurrency and recovery, but this does not establish a need for a new
  service-owned transport. Before adding another delivery abstraction,
  trace Invoicing and Store's actual typed broker, the original and current
  Identity flow and the common expiry gap. Follow [messaging reuse](messaging-reuse.md),
  including the old TEST no-send history, current deployment and owner
  target separately.
- An inherited retrieval in the actual consumed package does not yet
  establish the missing-table versus missing-row behavior required by the
  Profile tests. Trace that evidence in [repository contracts](repository-contracts.md),
  agree the smallest shared improvement and verify its released package
  before removing the workaround. A test that only covers a new local
  adapter is insufficient.

A documentation-only correction or small compatible change need not invent
a design document. Record the actual affected rule and evidence in the
review handoff; group related changes and checks coherently. Update the
active owning guide and task routes as the implementation changes. Mark
superseded instructions rather than rewriting dated evidence.

## 2. Give each decision one current home

Use the [authentication contract](../authentication/authentication-contract.md) for protocol intent and the [Profile environment contract](../identity-profile-environments.md) for tier-specific evidence. Consumer examples illustrate a use case. Check current handler and regression tests before changing grants.

In the owning guide add a stable anchor such as `<a id="rule-example"></a>`. Below it put a short paragraph between a standalone `<!-- rule:example -->` and `<!-- /rule -->`. Add the same unique ID, human title, guide relative to docs, ordinary task phrases and symbols, repo-relative file globs and concrete checks to [routes.json](../routes.json). A star spans directories. Use precise patterns. Avoid blanket matches and unrelated checks. The lookup combines matches across projects. Keep proposals and historical instructions out of active rules.

## 3. Enforce navigation and behavior in CI

[Documentation tests](../../scripts/test_documentation.py) run in [the verification workflow](../../.github/workflows/verify.yml). They check guide ownership, source coverage, relevant matches, relative links, reachability, generated files and the hook command. [Project declarations](project-inventory.md) come from the project XML. Inspect the resolved graph separately. Add an executable regression test to the owning project when changing behavior. A route match cannot establish correctness or permission to operate a live service.

```sh
python3 -B scripts/generate_docs.py
python3 -B -m unittest discover -s scripts -p test_documentation.py
git diff --check
```

Review the complete diff, including generated commands. Exercise a matching task, a newly touched file and an unrelated request. When a miss occurs, fix the underlying guide or route and preserve the case in the suite. Follow the [review handoff](../pr-approval-handoff.md) for integration.
