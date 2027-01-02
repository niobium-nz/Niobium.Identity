"""Keep design rules, links, automatic reminders and project facts synchronized."""
import fnmatch
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
import unittest
from collections import Counter
from pathlib import Path
from unittest.mock import patch
from urllib.parse import unquote

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import doc_context as context
import generate_docs as generated
from doc_context import ROOT


def anchors(text):
    ids = set(re.findall(r'<a (?:id|name)="([^"]+)"', text))
    for title in re.findall(r"^#{1,6} (.+)$", text, re.M):
        slug = re.sub(r"[^\w -]", "", title.lower().strip()).replace(" ", "-")
        candidate = slug
        suffix = 0
        while candidate in ids:
            suffix += 1
            candidate = f"{slug}-{suffix}"
        ids.add(candidate)
    return ids


class DocumentationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.routes = context.catalog()
        cls.files = generated.repository_files()
        cls.docs = {p: (ROOT / p).read_text(encoding="utf-8-sig")
                    for p in cls.files if p.endswith(".md")}

    def test_one_current_source_per_rule(self):
        blocks = Counter()
        for path, text in self.docs.items():
            entries = context.BLOCK.findall(text)
            self.assertEqual(len(entries), len(re.findall(r"^<!-- rule:", text, re.M)), path)
            self.assertEqual(len(entries), len(re.findall(r"^<!-- /rule -->", text, re.M)), path)
            blocks.update(i for i, _ in entries)
        self.assertEqual(blocks, Counter(rule["id"] for rule in self.routes))
        files = {p.casefold() for p in self.files}
        for rule in self.routes:
            with self.subTest(rule=rule["id"]):
                self.assertEqual(blocks[rule["id"]], 1)
                self.assertTrue(rule["terms"] and rule["paths"] and rule["tests"])
                self.assertIn("docs/" + rule["guide"], self.docs)
                self.assertNotRegex(rule["guide"], r"^(evidence/|backlog/bodies/)")
                self.assertTrue(10 <= len(rule["rule"].split()) <= 95)
                self.assertNotIn("<!--", rule["rule"])
                for term in rule["terms"]:
                    self.assertTrue(context.words(term).strip())
                for pat in rule["paths"]:
                    self.assertTrue(fnmatch.filter(files, pat.casefold()), pat)
                for path in rule["tests"]:
                    self.assertIn(path, self.files)

    def test_generated_navigation_hooks_and_dependencies(self):
        for path, expected in ((generated.INDEX, generated.task_index(self.routes)),
                               (generated.HOOKS, generated.hook_config(self.routes)),
                               (generated.INVENTORY, generated.project_inventory())):
            with self.subTest(file=path.name):
                self.assertEqual(path.read_text(encoding="utf-8"), expected,
                                 "Review changes and run python3 scripts/generate_docs.py")
        self.assertLessEqual((ROOT / "AGENTS.md").stat().st_size, 12288)
        agent = self.docs["AGENTS.md"]
        self.assertIn("Deployed TEST acceptance stops at notification handoff", agent)
        self.assertIn("never retrieve email or codes", agent)
        self.assertNotIn("inspect only their exact Login rows", agent)
        rollout = self.docs["docs/authentication/rollout-and-acceptance.md"]
        messaging = self.docs["docs/development/messaging-reuse.md"]
        self.assertIn("Deployed TEST verifies notification trigger/handoff only", rollout)
        self.assertIn("earlier deployed code inspection, redemption", rollout)
        self.assertNotIn("3. Request and redeem a TEST challenge", rollout)
        self.assertNotIn("Current TEST uses [private Login inspection]", rollout)
        self.assertNotIn("independent TEST inbox\nreceipt and new credential", rollout)
        self.assertNotIn("mailbox receipt remain open", messaging)
        self.assertIn("only handoff is required for deployed CI", messaging)
        self.assertNotIn("The current [TEST sign-up]", self.docs["docs/production-email-setup.md"])
        email = self.docs["docs/email-registration.md"]
        self.assertNotIn("actual TEST mailbox delivery remain separate", email)
        self.assertIn("reviewed staged Identity-first prelaunch deployment and handoff", email)

    def test_vault_inputs_keep_the_complete_github_name_in_both_environments(self):
        guide = self.docs["docs/development/deployment-settings.md"]
        names = ["IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY", "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY",
                 "PASSWORD_HASH_KEY", "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE",
                 "IDENTITYAPIOPTIONS__TOTPKEY"]
        expected = ["APPSETTING_KV_" + field for field in names]
        mappings = re.findall(r"^ *(APPSETTING_KV_\w+): +\${{ secrets\.(\w+) }} *$", guide, re.M)
        self.assertCountEqual([(name, name) for name in [expected[1], expected[2], expected[3], expected[1], expected[3], expected[4]]], mappings)
        self.assertCountEqual([expected[1], expected[3]], re.findall(
            r'^gh secret set (\w+) --repo "\$repo" --env test < "\$keydir/[^"]+"$', guide, re.M))
        self.assertIn("does not require preserving the previous material", " ".join(guide.split()))
        self.assertNotIn("Preserve the existing keys", guide)
        self.assertIn("APPSETTING_KV_", self.docs["AGENTS.md"])

    def test_owner_key_cutover_requirements_and_schema_handoff(self):
        guide = self.docs["docs/development/key-cutover-impact.md"]
        rule = next(r["rule"] for r in self.routes if r["id"] == "key-cutover")
        self.assertIn("Existing cryptographic key material need not be preserved", rule)
        self.assertIn("Key rotation and migration of existing data are out of scope", rule)
        for field in ("Credentials", "Proof", "protectedVerifier", "RegistrationPending",
                      "RegistrationID", "EmailChallengeConsumed", "AttemptsLeft", "LastIP",
                      "PartitionKey", "RowKey", "Disabled"):
            with self.subTest(field=field):
                self.assertRegex(guide, r"`(?:[A-Z][A-Za-z0-9]*\.)?" + re.escape(field) + r"`")
        self.assertIn("not a live-data inventory", guide)
        self.assertIn("local source candidate, not deployed", guide)
        self.assertIn("not necessarily invalidated", guide)
        for path in ("docs/development/deployment-settings.md", "docs/email-registration.md",
                     "docs/model-contracts.md", "docs/authentication/rollout-and-acceptance.md",
                     "AGENTS.md", "src/AGENTS.md"):
            with self.subTest(path=path):
                self.assertIn("key-cutover-impact.md", self.docs[path])
        for phrase in ("new keys", "key rotation", "no existing data migration", "affected tables",
                       "password reset", "TOTPKey", "LegacyEmailMigration"):
            with self.subTest(phrase=phrase):
                self.assertIn("key-cutover", {r["id"] for r in context.lookup(self.routes, phrase)})
        for path in ("src/Niobium.Identity.API.Core/PasswordLoginRequestHandler.cs",
                     "src/Niobium.Identity.API.Core/Login.cs",
                     "src/Niobium.Identity.API.Core/TOTPLoginLifecycle.cs",
                     "src/Niobium.Identity.API.Core/DeliveredLoginRepositoryStore.cs",
                     "src/Niobium.Identity.API.Core/DeliveredLoginRepositoryOutcomeAdapter.cs",
                     "docs/development/repository-contracts.md",
                     "docs/authentication/authentication-contract.md",
                     "docs/development/deployment-settings.md"):
            with self.subTest(path=path):
                self.assertIn("key-cutover", {r["id"] for r in context.lookup(self.routes, paths=[path])})

    def test_dated_signing_cutover_evidence_remains_distinct_from_held_acceptance(self):
        guide = self.docs["docs/authentication/rollout-and-acceptance.md"]
        anchor = 'id="signing-and-delivered-code-configuration-31-december-2026"'
        release = guide.split(anchor, 1)[1].split("## Original redesign dependency order", 1)[0]
        for run in ("52871458058", "52886813572", "52877462645",
                    "52892797035", "52892878284", "52893603452"):
            with self.subTest(run=run):
                self.assertIn(f"/actions/runs/{run}", release)
        text = " ".join(release.split())
        self.assertIn("143/143", text)
        self.assertIn("five designated read-only checks", text)
        self.assertIn("not a positive deployed synthetic username/password login", text)
        self.assertIn("independent TEST inbox receipt", text)
        self.assertIn("No production sign-in", text)
        settings = self.docs["docs/development/deployment-settings.md"]
        self.assertIn("4 TEST inputs, 3 PROD inputs in total", settings)
        self.assertIn('id="remaining-rollout-work"', settings)
        self.assertNotIn("three TEST writer inputs and two", settings)

    def test_selected_package_release_history(self):
        guide = self.docs["docs/development/build-and-test.md"]
        historical = guide.split("### Actual #55 normal main release", 1)[1]
        historical, released = historical.split("### Actual #56 both-tier selected-package release", 1)
        released, checkpoint = released.split("### Actual subsequent releases through #59", 1)
        checkpoint, _ = checkpoint.split("### Current corresponding both-tier selected-package qualification", 1)
        self.assertIn("legacy package/deploy path", historical)
        self.assertNotIn("still held", historical)
        for evidence, run, jobs in (
                (released, "52422471514", ("162161557045", "162161557577")),
                (checkpoint, "52509004495", ("162449683596", "162449683044"))):
            with self.subTest(run=run):
                self.assertIn(f"/actions/runs/{run}", evidence)
                rows = re.findall(
                    r"^\| (TEST|PROD) \| (\d+) \| (\d+) \| `([0-9a-f]{64})` \| `([0-9a-f]{64})` \|$",
                    evidence, re.M)
                self.assertEqual([(r[0], r[1]) for r in rows], list(zip(("TEST", "PROD"), jobs)))
                self.assertTrue(all(int(r[2]) > 0 for r in rows))
                self.assertNotEqual(rows[0][3], rows[1][3])
                self.assertNotEqual(rows[0][4], rows[1][4])
        workflow = (ROOT / ".github/workflows/azure-deploy.yml").read_text(encoding="utf-8")
        self.assertEqual(re.findall(r"^\s*IDENTITY_SELECTED_PACKAGE_MODE: '([^']+)'$", workflow, re.M),
                         ["test-v2-required", "prod-v2-required"])
        self.assertIn("selected ZIP", guide)
        self.assertNotIn("not an active workflow", guide)

    def test_relative_links_and_reachability(self):
        graph = {path: set() for path in self.docs}
        headings = {p: anchors(text) for p, text in self.docs.items()}
        for path, text in self.docs.items():
            prose = re.sub(r"^```.*?^```", "", text, flags=re.M | re.S)
            for ref in re.findall(r"\]\(([^\s)]+)\)", prose):
                if re.match(r"(?:[a-zA-Z]+:|//)", ref):
                    continue
                file, _, fragment = unquote(ref).partition("#")
                target = os.path.normpath(os.path.join(os.path.dirname(path), file)).replace("\\", "/") if file else path
                with self.subTest(path=path, link=ref):
                    self.assertTrue(target in self.files or target == "." or
                                    any(f.startswith(target + "/") for f in self.files), f"Missing {target}")
                    if fragment and target in headings:
                        self.assertIn(fragment, headings[target])
                if target in self.docs:
                    graph[path].add(target)
        todo = ["docs/README.md"]
        seen = set()
        while todo:
            page = todo.pop()
            if page not in seen:
                seen.add(page)
                todo.extend(graph[page])
        missing = sorted(p for p in self.docs if p.startswith("docs/") and p not in seen)
        self.assertEqual([], missing, "Connect new documentation to the task index")

    def test_source_paths_have_guidance(self):
        sources = (".cs", ".csproj", ".razor", ".py", ".cjs", ".mjs", ".sh", ".ps1",
                   ".bicep", ".bicepparam", ".yml", ".yaml")
        missing = sorted(p for p in self.files if p.endswith(sources) and not p.startswith("docs/")
                         and not context.lookup(self.routes, paths=[p]))
        self.assertEqual([], missing, "Review the matching guide and add a meaningful route")

    def test_before_design(self):
        cases = {
            "Modify an email challenge": [
                "email"
            ],
            "operator-assisted": ["email"],
            "TOTPKey": ["email"],
            "EmailCodeKey": ["email"],
            "InteractiveLoginRequestShape": ["login"],
            "typed logins array": ["login"],
            "IAppLoginClient": ["login"],
            "LegacyRegistrationEvidence": ["models"],
            "LegacyEmailMigration": ["models", "repository-reuse", "email"],
            "legacy marker compatibility": ["models"],
            "DeliveredCredentialRepresentation": ["models"],
            "DeliveredCredentialTableCompatibilityTests": ["models"],
            "versioned delivered credential": ["models"],
            "Project APPSETTING_KV_ settings when provision skipped": ["deployment-settings"],
            "GitHub environment secret naming": ["deployment-settings"],
            "Generate TEST signing keys": ["deployment-settings"],
            "PASSWORD_HASH_KEY": ["deployment-settings"],
            "IDTOKENPRIVATEKEY": ["deployment-settings"],
            "IDTOKENPUBLICKEY": ["deployment-settings"],
            "Review original design before a new adapter": ["reuse-design"],
            "Reuse existing design": ["reuse-design"],
            "CloudTableRepository": ["repository-reuse"],
            "LegacySendMetadataObservation": ["repository-reuse"],
            "ExistsAsync": ["repository-reuse"],
            "ErrorHandlingMiddleware": ["repository-reuse"],
            "IdentityHostAuthority": ["environment"],
            "messaging broker": ["messaging-reuse"],
            "RetrieveAsync missing table and RepositoryFailureException": ["repository-reuse"],
            "IEmailCodeSender and NotifyCommand message expiry": ["messaging-reuse"],
            "NotificationEmailCodeSender": ["messaging-reuse"],
            "NotificationDeliveryEnvelope": ["messaging-reuse"],
            "remaining notification lifetime": ["messaging-reuse"],
            "EstablishedNotificationDeliveryWindow": ["messaging-reuse"],
            "immutable issuance deadline": ["messaging-reuse"],
            "DeliveredNotificationCompatibilityTests": ["messaging-reuse", "models"],
            "DeliveredNotificationChannel": ["messaging-reuse"],
            "DeliveredNotificationChannelTests": ["messaging-reuse"],
            "NotificationQueueOptions": ["messaging-reuse", "environment"],
            "AzureWebJobsServiceBus__clientId": ["messaging-reuse"],
            "NotificationQueueOptions__FullyQualifiedNamespace": ["messaging-reuse"],
            "AddAppLoginHandlers": ["messaging-reuse", "login"],
            "CI requests one TEST login email": ["messaging-reuse"],
            "Confirm inbox receipt": ["messaging-reuse"],
            "EmailDeliveryDescriptor": ["email", "messaging-reuse"],
            "StorageTableOptions": ["environment"],
            "Profile grant": [
                "grants"
            ],
            "Handle duplicate logical names": ["profile"],
            "Conditional updates with stale ETag": ["profile"],
            "Preserve field spelling": ["profile"],
            "If-None-Match": [
                "profile"
            ],
            "token exchange": [
                "exchange"
            ],
            "feature branch": [
                "review"
            ],
            "Change the documentation routes": [
                "documentation"
            ]
        }
        for phrase, expected in cases.items():
            with self.subTest(task=phrase):
                self.assertLessEqual(set(expected), {r["id"] for r in context.lookup(self.routes, phrase)})
        self.assertFalse(context.lookup(self.routes, "Change punctuation in a greeting"))
        self.assertFalse(context.lookup(self.routes, paths=["../../other-repo/example.cs"]))

    def test_refactoring_source_routes(self):
        cases = {
            "infra/scripts/SetKeyVaultSecrets.ps1": {"deployment-settings", "environment"},
            "infra/scripts/AssertIdentitySigningInputs.ps1": {"deployment-settings", "environment", "key-cutover"},
            "infra/scripts/AssertIdentitySigningBindings.ps1": {"deployment-settings", "environment", "key-cutover"},
            "config/identity-profile-environments.json": {"deployment-settings", "environment"},
            "scripts/test_deployment_settings.py": {"deployment-settings"},
            ".github/workflows/azure-deploy.yml": {"deployment-settings", "environment", "review"},
            "src/Niobium.Identity.API.Core/LegacyEmailMigration.cs": {"models", "repository-reuse", "email"},
            "src/Niobium.Identity.API.Core.Tests/LegacyEmailMigrationTests.cs": {"models", "repository-reuse", "email"},
            ".github/workflows/request-test-email.yml": {"messaging-reuse", "environment", "review"},
            "scripts/request_test_email.py": {"messaging-reuse", "environment"},
            "scripts/test_request_test_email.py": {"messaging-reuse", "environment"},
            "src/Niobium.Identity.API.Core/ProfileRepository.cs": {"repository-reuse", "profile", "reuse-design"},
            "src/Niobium.Identity.API.Core/DeliveredLoginRepositoryStore.cs": {"repository-reuse", "email"},
            "src/Niobium.Identity.API.Core.Tests/TOTPKeyOptionsTests.cs": {"email"},
            "src/Niobium.Identity.API.Core/Authenticator.cs": {"repository-reuse"},
            "src/Niobium.Identity.API.Core/AppLoginHttp.cs": {"login"},
            "src/Niobium.Identity.API.Core.Tests/AppLoginHttpTests.cs": {"login"},
            "src/Niobium.Identity.API.Core.Tests/AppLoginClientInteropTests.cs": {"login"},
            "src/Niobium.Identity.API.Core/DeliveredLoginProofPolicy.cs": {"email"},
            "src/Niobium.Identity.API.Core.Tests/DeliveredLoginProofPolicyTests.cs": {"email"},
            "src/Niobium.Identity.API.Core/InteractiveAppLogin.cs": {"repository-reuse", "login"},
            "src/Niobium.Identity.API.Core.Tests/InteractiveAppLoginTests.cs": {"repository-reuse", "login"},
            "src/Niobium.Identity.API.Core.Tests/RepositoryFailureAdoptionTests.cs": {"repository-reuse"},
            "src/Niobium.Identity.API.Core.Tests/DeliveredLoginRepositoryBindingTests.cs": {"repository-reuse", "email"},
            "src/Niobium.Identity.API.Core.Tests/ProfileTypedFailureTests.cs": {"repository-reuse", "profile"},
            "infra/main.bicep": {"messaging-reuse", "environment", "deployment-settings"},
            "infra/function-app.bicep": {"messaging-reuse", "environment", "deployment-settings"},
            "scripts/check_identity_environment.py": {"messaging-reuse", "environment"},
            "src/Niobium.Identity.API.Core/DeliveredNotificationChannel.cs": {"notification", "messaging-reuse", "reuse-design"},
            "src/Niobium.Identity.API.Core.Tests/DeliveredNotificationChannelTests.cs": {"messaging-reuse"},
            "src/Niobium.Identity.API.Server/AppLoginRegistration.cs": {"email", "messaging-reuse", "environment", "login"},
            "src/Niobium.Identity.API.Core.Tests/AppLoginCompositionTests.cs": {"messaging-reuse", "environment", "login"},
            "src/Niobium.Identity.API.Server/Program.cs": {"environment", "build", "reuse-design"},
        }
        for path, expected in cases.items():
            with self.subTest(path=path):
                self.assertLessEqual(expected, {r["id"] for r in context.lookup(self.routes, paths=[path])})

    def test_actual_hooks_and_privacy(self):
        hooks = json.loads(generated.hook_config(self.routes))["hooks"]
        for event in [
            {"hook_event_name": "UserPromptSubmit", "prompt": "Review documentation routes sensitive-example"},
            {"hook_event_name": "PreToolUse", "tool_name": "apply_patch",
             "tool_input": {"command": "*** Update File: doc_context.py\n+sensitive-example"}},
        ]:
            name = event["hook_event_name"]
            # Use only the constructed command. Never execute arbitrary commands read from the config.
            command = hooks[name][0]["hooks"][0]["command"]
            run = subprocess.run(["sh", "-c", command], cwd=ROOT / "scripts", input=json.dumps(event),
                                 text=True, capture_output=True, check=True, timeout=5)
            output = json.loads(run.stdout)["hookSpecificOutput"]
            self.assertEqual(output["hookEventName"], name)
            self.assertIn("[documentation]", output["additionalContext"])
            self.assertNotIn("sensitive-example", output["additionalContext"])
        self.assertEqual(context.hook(self.routes, dict(event, tool_name="Bash")), {})
        self.assertIn("Also matched", context.render(self.routes, 1800))

    def test_hook_runs_only_the_verified_snapshot(self):
        # Simulate an editor saving a new version as the launcher finishes reading.
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "sample.py"
            original = b'print("first", __name__, __file__)'
            path.write_bytes(original)
            digest = hashlib.sha256(original).hexdigest()
            args = ["-c", str(path), digest, "--hook", "test"]
            read = Path.read_bytes

            def save_after_read(file):
                snapshot = read(file)
                file.write_bytes(b'print("second")')
                return snapshot

            with (patch.object(Path, "read_bytes", save_after_read),
                  patch.object(sys, "argv", args.copy()), patch("builtins.print") as output):
                exec(generated.HOOK_LAUNCHER, {})
                output.assert_called_once_with("first", "__main__", str(path))
                self.assertEqual(sys.argv, [str(path), "--hook", "test"])

            # The next invocation sees the edit and must stop before executing it.
            with patch.object(sys, "argv", args), patch("builtins.print") as output:
                with self.assertRaisesRegex(SystemExit, "Helper changed"):
                    exec(generated.HOOK_LAUNCHER, {})
                output.assert_not_called()

    def test_changed_guidance_requires_review(self):
        routes = [dict(r) for r in self.routes]
        routes[0]["rule"] += " Changed."
        self.assertNotEqual(context.fingerprint(routes), context.fingerprint(self.routes))
        self.assertNotEqual(generated.hook_config(routes), generated.hook_config(self.routes))


if __name__ == "__main__":
    unittest.main()
