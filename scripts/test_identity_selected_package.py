"""Invented CI file/metadata and command output fixtures only; no azd or provider."""
import hashlib
from itertools import takewhile
from contextlib import redirect_stdout
import io
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import identity_selected_package as evidence
from test_selected_identity_package import entries
from verify_identity_publish import PublishError

VERSION = f"azd version {evidence.VERSION} (commit {evidence.COMMIT}) (stable)\n".encode()
PACKAGE_HELP = b"Usage:\n  azd package <service> [flags]\nFlags:\n      --output-path string   File or folder path\n"
DEPLOY_HELP = b"Usage:\n  azd deploy <service> [flags]\nFlags:\n      --from-package string   Explicit package\n"


class CliContractTests(unittest.TestCase):
    def test_exact_known_release_and_positive_named_service_flags(self):
        evidence.validate_cli(VERSION, PACKAGE_HELP, DEPLOY_HELP)
        for version, package, deploy in (
            (VERSION.replace(b"1.41.0", b"1.42.0"), PACKAGE_HELP, DEPLOY_HELP),
            (VERSION.replace(evidence.COMMIT.encode(), b"0" * 40), PACKAGE_HELP, DEPLOY_HELP),
            # The release tag's source ID is not the actual release binary's build ID.
            (VERSION.replace(evidence.COMMIT.encode(), b"20a390287411ee0d807f006915abce1cbe540e6f"),
             PACKAGE_HELP, DEPLOY_HELP),
            (VERSION.replace(b"(stable)", b"(daily)"), PACKAGE_HELP, DEPLOY_HELP),
            (VERSION, PACKAGE_HELP.replace(b"--output-path string", b"--other string"), DEPLOY_HELP),
            (VERSION, PACKAGE_HELP, DEPLOY_HELP.replace(b"--from-package string", b"--other string")),
            (VERSION, PACKAGE_HELP.replace(b"<service>", b"<other>"), DEPLOY_HELP),
            (VERSION, PACKAGE_HELP + b"x" * 65536, DEPLOY_HELP),
        ):
            with self.assertRaises(PublishError):
                evidence.validate_cli(version, package, deploy)


    def test_canonical_unsupported_version_diagnostic_never_raw_output(self):
        actual = VERSION.replace(b"1.41.0", b"1.42.0")
        out = io.StringIO()
        with redirect_stdout(out), self.assertRaisesRegex(PublishError, "version, commit or channel is unsupported"):
            evidence.validate_cli_version(actual)
        self.assertEqual(f"Identity installed azd version 1.42.0, commit {evidence.COMMIT}, channel stable.\n",
                         out.getvalue())
        for unsupported in (VERSION.replace(b"1.41.0", b"1.42.0-fictional.label+fictional.build"),
                            VERSION.replace(b"(stable)", b"(daily)")):
            out = io.StringIO()
            with redirect_stdout(out), self.assertRaisesRegex(PublishError, "version, commit or channel is unsupported"):
                evidence.validate_cli_version(unsupported)
            self.assertNotIn("fictional", out.getvalue())
            self.assertIn(evidence.COMMIT, out.getvalue())
        for malformed in (b"fictional unparsed output\n" + VERSION, VERSION + b"fictional extra\n",
                          VERSION.replace(b"1.41.0", b"01.41.0"),
                          VERSION.replace(b"1.41.0", b"1.42.0-a..b"),
                          VERSION.replace(b"1.41.0", b"1.42.0-01"), b"x" * 257):
            with self.subTest(size=len(malformed)):
                out = io.StringIO()
                with redirect_stdout(out), self.assertRaisesRegex(PublishError, "version output is not canonical"):
                    evidence.validate_cli_version(malformed)
                self.assertEqual("", out.getvalue())

    def test_fixed_missing_flag_category_does_not_emit_help_contents(self):
        for package, deploy, expected in (
            (b"Usage:\n  azd package <service> [flags]\nfictional unparsed help",
             DEPLOY_HELP, evidence.CLI_OUTPUT_PATH_MISSING),
            (PACKAGE_HELP, b"Usage:\n  azd deploy <service> [flags]\nfictional unparsed help",
             evidence.CLI_FROM_PACKAGE_MISSING),
        ):
            out = io.StringIO()
            with redirect_stdout(out), self.assertRaises(PublishError) as refusal:
                evidence.validate_cli(VERSION, package, deploy)
            self.assertEqual(expected, str(refusal.exception))
            self.assertNotIn("fictional unparsed help", out.getvalue())
            self.assertIn(evidence.COMMIT, out.getvalue())

    def test_read_only_probe_refuses_unsupported_version_before_other_help(self):
        fake = Path("/fictional-azd")
        actual = VERSION.replace(b"1.41.0", b"1.42.0")
        result = subprocess.CompletedProcess([str(fake), "version"], 0, actual, b"fictional stderr")
        out = io.StringIO()
        with patch("identity_selected_package.subprocess.run", return_value=result) as call, redirect_stdout(out):
            with self.assertRaises(PublishError) as refusal:
                evidence.probe_cli(fake, Path("/fictional-private-state"))
        self.assertEqual(evidence.CLI_VERSION_UNSUPPORTED, str(refusal.exception))
        self.assertEqual(1, call.call_count)
        self.assertEqual([str(fake), "version"], call.call_args.args[0])
        self.assertNotIn("fictional stderr", out.getvalue())


@unittest.skipUnless(os.name == "posix", "Explicit selected-package qualification uses the hosted Linux job")
class SelectedEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        base = Path(self.temp.name).resolve()
        self.root = base / "checkout"
        self.root.mkdir()
        self.runner = base / "runner"
        self.runner.mkdir()
        self.state = self.runner / "identity-selected.fictional"
        self.state.mkdir(mode=0o700)
        self.binary = base / "invented-azd"
        self.binary.write_bytes(b"fictional tool identity only")
        self.binary.chmod(0o700)
        # No real executable is invoked. Model the independently expected
        # archive-member digest for our invented inert file in this fixture.
        self.binary_digest = hashlib.sha256(self.binary.read_bytes()).hexdigest()
        self.digest_pin = patch.object(evidence, "BINARY_SHA256", self.binary_digest)
        self.digest_pin.start()
        self.addCleanup(self.digest_pin.stop)
        self.env = {
            evidence.MODE: "test-v2-required", evidence.DIRECTORY: str(self.state),
            evidence.BINARY: str(self.binary), "RUNNER_TEMP": str(self.runner),
            "AZURE_ENV_NAME": "test", "GITHUB_RUN_ID": "123", "GITHUB_RUN_ATTEMPT": "1", "GITHUB_JOB": "test",
            "GITHUB_REF": "refs/heads/fictional-feature",
            "GITHUB_REPOSITORY": "niobium-nz/Niobium.Identity", "GITHUB_SHA": "f" * 40,
        }
        self.revision = "f" * 40

    def binding(self, root, env):
        self.assertEqual(root, self.root)
        return {"source": self.revision, "run": env["GITHUB_RUN_ID"],
                "attempt": env["GITHUB_RUN_ATTEMPT"], "job": env["GITHUB_JOB"],
                "service": evidence.SERVICE}

    def probe(self, binary, state):
        self.assertEqual(binary, self.binary)
        self.assertEqual(state, self.state)
        evidence.validate_cli(VERSION, PACKAGE_HELP, DEPLOY_HELP)

    def prepare(self):
        evidence.prepare(self.root, self.env, binding=self.binding, probe=self.probe)

    def build_fictional(self, retired=None):
        p = self.root / evidence.RETIRED_PROJECTION
        p.parent.mkdir(parents=True, exist_ok=True)
        archive = self.state / evidence.PACKAGE
        with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as z:
            for name, value in entries() + [(evidence.MARKER_NAME, (self.state / evidence.MARKER_NAME).read_bytes())] + ([] if retired is None else [(retired, b"fictional legacy descriptor")]):
                member = zipfile.ZipInfo(name)
                member.create_system = 3
                member.compress_type = zipfile.ZIP_DEFLATED
                member.external_attr = (stat.S_IFREG | 0o644) << 16
                z.writestr(member, value)
        archive.chmod(0o600)
        return archive, p

    def phase(self, action, env=None):
        evidence.selected_phase(self.root, self.env if env is None else env, action, binding=self.binding)

    def selected(self):
        self.prepare()
        archive, projection = self.build_fictional()
        self.phase("select")
        return archive, projection

    def test_exact_sequence_then_owned_marker_cleanup(self):
        archive, projection = self.selected()
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(),
                         evidence.read_record(self.state / "selection.json")["package"]["sha256"])
        for action in evidence.PHASES:
            self.phase(action)
        keys = [evidence.read_record(self.state / f"{action}.json")["selectionSha256"]
                for action in evidence.PHASES]
        self.assertEqual(1, len(set(keys)))
        self.assertFalse(projection.exists())
        evidence.cleanup(self.root, self.env, binding=self.binding)
        self.assertFalse((self.root / evidence.MARKER).exists())
        self.assertTrue(archive.is_file())

    def production_env(self):
        return {**self.env, evidence.MODE: "prod-v2-required", "AZURE_ENV_NAME": "prod",
                "GITHUB_JOB": "prod", "GITHUB_REF": "refs/heads/main"}

    def test_production_own_explicit_tier_sequence_then_exact_cleanup(self):
        self.env = self.production_env()
        archive, projection = self.selected()
        prepared = evidence.read_record(self.state / "prepared.json")
        self.assertEqual("prod", prepared["tier"])
        self.assertEqual("prod", prepared["binding"]["job"])
        self.assertFalse(projection.exists())
        for action in evidence.PHASES:
            self.phase(action)
        selected = evidence.read_record(self.state / "selection.json")
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(), selected["package"]["sha256"])
        self.assertEqual(hashlib.sha256(evidence.canonical(prepared)).hexdigest(), selected["contextSha256"])
        evidence.cleanup(self.root, self.env, binding=self.binding)
        self.assertFalse((self.root / evidence.MARKER).exists())

    def test_tier_context_cannot_be_reused_with_the_same_checkout_and_package(self):
        self.selected()
        valid_prod = self.production_env()
        with self.assertRaises(PublishError):
            self.phase("workflow-predeploy", valid_prod)
        self.assertFalse((self.state / "workflow-predeploy.json").exists())
        with self.assertRaises(PublishError):
            evidence.cleanup(self.root, valid_prod, binding=self.binding)
        self.assertTrue((self.root / evidence.MARKER).is_file())
        self.phase("workflow-predeploy")

    def test_production_context_cannot_be_relabelled_as_test(self):
        test = dict(self.env)
        self.env = self.production_env()
        self.selected()
        with self.assertRaises(PublishError):
            self.phase("workflow-predeploy", test)
        self.assertFalse((self.state / "workflow-predeploy.json").exists())
        self.phase("workflow-predeploy")

    def test_wrong_or_missing_mode_tier_job_or_production_ref_refuse_before_probe(self):
        invalid = (
            {**self.env, "AZURE_ENV_NAME": "prod"},
            {**self.env, "GITHUB_JOB": "prod"},
            {**self.env, evidence.MODE: "prod-legacy"},
            {**self.env, evidence.MODE: "test-required"},
            {**self.production_env(), evidence.MODE: "prod-required"},
            {**self.production_env(), "GITHUB_REF": "refs/heads/fictional-feature"},
            {**self.production_env(), "GITHUB_JOB": "test"},
            {**self.production_env(), "AZURE_ENV_NAME": "test"},
            {k:v for k,v in self.production_env().items() if k != "GITHUB_REF"},
            {k:v for k,v in self.production_env().items() if k != evidence.MODE},
        )
        for env in invalid:
            with self.subTest(mode=env.get(evidence.MODE)), patch.object(self, "probe") as probe, self.assertRaises(PublishError):
                evidence.prepare(self.root, env, binding=self.binding, probe=probe)
            probe.assert_not_called()
            self.assertFalse((self.root / evidence.MARKER).exists())
            self.assertFalse(any(self.state.iterdir()))

    def test_old_or_mixed_descriptor_contract_refuses(self):
        self.env = self.production_env()
        self.prepare()
        for name in ("identity-email-delivery.json", "Identity-email-delivery.generated.json"):
            self.build_fictional(name)
            with self.assertRaises(PublishError):
                self.phase("select")
            self.assertFalse((self.state / "selection.json").exists())
        archive, retired = self.build_fictional()
        retired.write_bytes(b"fictional stale descriptor")
        with self.assertRaises(PublishError):
            self.phase("select")
        retired.unlink()
        self.phase("select")
        self.phase("workflow-predeploy")
        self.assertEqual(evidence.CONTRACT, evidence.read_record(self.state / "selection.json")["contract"])

    def test_v1_prepared_record_cannot_be_promoted_to_v2(self):
        self.prepare()
        self.build_fictional()
        marker = self.root / evidence.MARKER
        prepared = self.state / "prepared.json"
        value = evidence.read_record(prepared)
        del value["contract"]
        for path in (marker, prepared):
            path.write_bytes(evidence.canonical(value))
        with self.assertRaises(PublishError):
            self.phase("select")
        self.assertFalse((self.state / "selection.json").exists())

    def test_order_and_repeat_refuse_without_next_marker(self):
        self.selected()
        for action in ("project-predeploy", "service-predeploy", "complete", "select"):
            with self.subTest(action=action), self.assertRaises((PublishError, OSError)):
                self.phase(action)
        self.phase("workflow-predeploy")
        with self.assertRaises(PublishError):
            self.phase("workflow-predeploy")
        with self.assertRaises((PublishError, OSError)):
            self.phase("service-predeploy")
        self.assertFalse((self.state / "service-predeploy.json").exists())

    def test_receipt_requires_complete_exact_test_selection_and_cannot_be_repeated(self):
        archive, _ = self.selected()
        with self.assertRaises(PublishError):
            evidence.export_deployment_receipt(self.root, self.env, binding=self.binding)
        for phase in evidence.PHASES:
            evidence.selected_phase(self.root, self.env, phase, binding=self.binding)
        evidence.export_deployment_receipt(self.root, self.env, binding=self.binding)
        receipt = evidence.read_record(Path(self.env["RUNNER_TEMP"]) / "identity-v2-deployment-receipt.json")
        self.assertEqual({"contract", "tier", "source", "run", "attempt", "job", "service", "packageSha256", "releaseMarker"}, set(receipt))
        self.assertEqual("test", receipt["tier"])
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(), receipt["packageSha256"])
        expected = evidence.release_marker(self.binding(self.root, self.env), "test")
        self.assertEqual(expected, receipt["releaseMarker"])
        with self.assertRaises(PublishError):
            evidence.export_deployment_receipt(self.root, self.env, binding=self.binding)

    def test_marker_is_domain_bound_to_exact_source_run_attempt_job_and_tier(self):
        context = self.binding(self.root, self.env)
        expected = evidence.release_marker(context, "test")
        for changed in ({"source": "a" * 40}, {"run": "124"}, {"attempt": "2"}):
            self.assertNotEqual(expected, evidence.release_marker({**context, **changed}, "test"))
        self.assertNotEqual(expected, evidence.release_marker({**context, "job": "prod"}, "prod"))
        for changed in ({"source":"A"*40}, {"run":"01"}, {"attempt":1}, {"service":"other"}, {"job":"prod"}):
            with self.assertRaises(ValueError):
                evidence.release_marker({**context, **changed}, "test")

    def test_marker_changed_after_prepare_refuses_before_package_selection(self):
        self.prepare()
        self.build_fictional()
        (self.state / evidence.MARKER_NAME).write_bytes(b"0" * 64)
        with self.assertRaises(PublishError):
            evidence.selected_phase(self.root, self.env, "select", binding=self.binding)

    def test_binary_drift_refuses_after_initial_workflow_check(self):
        archive, projection = self.selected()
        self.phase("workflow-predeploy")
        self.binary.write_bytes(b"different fictional tool")
        with self.assertRaises(PublishError):
            self.phase("project-predeploy")
        self.assertFalse((self.state / "project-predeploy.json").exists())

    def test_retired_projection_reappearing_refuses_before_workflow_check(self):
        archive, projection = self.selected()
        projection.write_bytes(b"fictional stale descriptor")
        with self.assertRaises(PublishError):
            self.phase("workflow-predeploy")
        self.assertFalse((self.state / "workflow-predeploy.json").exists())

    def test_selected_archive_content_drift_refuses_before_next_hook(self):
        archive, _ = self.selected()
        self.phase("workflow-predeploy")
        with archive.open("ab") as file:
            file.write(b"fictional changed bytes")
        with self.assertRaises(PublishError):
            self.phase("project-predeploy")
        self.assertFalse((self.state / "project-predeploy.json").exists())

    def test_same_bytes_new_epoch_is_not_same_file(self):
        archive, _ = self.selected()
        data = archive.read_bytes()
        archive.unlink()
        archive.write_bytes(data)
        archive.chmod(0o600)
        with self.assertRaises(PublishError):
            self.phase("workflow-predeploy")

    def test_explicit_binding_drift_refuses(self):
        self.selected()
        self.revision = "e" * 40
        with self.assertRaises(PublishError):
            self.phase("workflow-predeploy")
        self.revision = "f" * 40
        wrong = {**self.env, "GITHUB_RUN_ATTEMPT": "2"}
        with self.assertRaises(PublishError):
            self.phase("workflow-predeploy", wrong)

    def test_hook_dropped_mode_or_context_cannot_silently_skip(self):
        self.selected()
        # A missing explicit mode or state variable cannot turn the
        # existing checkout marker into ordinary developer mode.
        for missing in (evidence.MODE, evidence.DIRECTORY, evidence.BINARY):
            changed = dict(self.env)
            del changed[missing]
            with self.assertRaises((PublishError, KeyError)):
                self.phase("project-predeploy", changed)
        marker = self.root / evidence.MARKER
        marker.unlink()
        with self.assertRaises(OSError):
            self.phase("project-predeploy")

    def test_only_unqualified_local_hook_may_skip_and_no_legacy_hosted_mode_exists(self):
        self.phase("project-predeploy", {})
        self.phase("service-predeploy", {"AZURE_ENV_NAME": "prod"})
        self.assertFalse(any(self.state.iterdir()))
        for env in ({evidence.MODE: "prod-legacy", "AZURE_ENV_NAME": "prod"},
                    {evidence.MODE: "prod-legacy", "AZURE_ENV_NAME": "test"},
                    {evidence.MODE: "unknown"},
                    {"GITHUB_ACTIONS": "true"}, {"GITHUB_JOB": "prod"}, {"GITHUB_RUN_ID": "123"}):
            with self.subTest(env=env), self.assertRaises(PublishError):
                self.phase("service-predeploy", env)

    def test_wrong_executable_digest_refuses_before_version_or_help_and_marker(self):
        output = io.StringIO()
        with patch.object(evidence, "BINARY_SHA256", "1" * 64), \
                patch.object(self, "probe") as probe, redirect_stdout(output):
            with self.assertRaises(PublishError) as refusal:
                self.prepare()
        self.assertEqual(evidence.CLI_BINARY_UNSUPPORTED, str(refusal.exception))
        self.assertEqual(f"Identity installed azd executable SHA256 {self.binary_digest}.\n", output.getvalue())
        probe.assert_not_called()
        self.assertFalse((self.root / evidence.MARKER).exists())
        self.assertFalse(any(self.state.iterdir()))

    def test_prepare_refuses_existing_marker_and_nonprivate_state(self):
        self.state.chmod(0o755)
        with self.assertRaises(PublishError):
            self.prepare()
        self.state.chmod(0o700)
        marker = self.root / evidence.MARKER
        marker.write_bytes(b"fictional preexisting marker")
        with self.assertRaises(PublishError):
            self.prepare()
        self.assertEqual(b"fictional preexisting marker", marker.read_bytes())

    def test_prepare_refuses_package_created_before_selected_command(self):
        def unexpected(binary, state):
            self.probe(binary, state)
            (state / evidence.PACKAGE).write_bytes(b"fictional unexpected prior file")
        with self.assertRaises(PublishError):
            evidence.prepare(self.root, self.env, binding=self.binding, probe=unexpected)
        self.assertFalse((self.root / evidence.MARKER).exists())

    def test_cleanup_refuses_unmatched_marker(self):
        self.prepare()
        marker = self.root / evidence.MARKER
        marker.write_bytes(b"{}")
        with self.assertRaises(PublishError):
            evidence.cleanup(self.root, self.env, binding=self.binding)
        self.assertTrue(marker.is_file())


def publish_shell(workflow):
    # Keep the actual indented block for the shell fixtures, including blank
    # lines and nested commands. A following YAML step is outside the script.
    _, body = workflow.split("\n        run: &publish |\n")
    return "".join(takewhile(lambda line: not line.strip() or line.startswith("          "),
                             body.splitlines(keepends=True)))


class WorkflowSourceTests(unittest.TestCase):
    def test_publish_shell_stops_at_the_next_step_or_job(self):
        commands = "          first\n\n            nested\n          last\n"
        for after in ("      - name: Next\n        run: later", "  prod:\n    steps:"):
            workflow = "      - name: Publish\n        run: &publish |\n" + commands + after
            self.assertEqual(commands, publish_shell(workflow))

    def test_both_hosted_tiers_use_distinct_explicit_selected_modes(self):
        workflow = (evidence.ROOT / ".github/workflows/azure-deploy.yml").read_text()
        self.assertEqual(1, workflow.count("IDENTITY_SELECTED_PACKAGE_MODE: 'test-v2-required'"))
        self.assertEqual(1, workflow.count("IDENTITY_SELECTED_PACKAGE_MODE: 'prod-v2-required'"))
        self.assertEqual(1, workflow.count('run: &publish |'))
        self.assertEqual(1, workflow.count('run: *publish'))
        package = workflow.index('package niobiumidentity --output-path')
        selection = workflow.index('identity_selected_package.py select')
        provision = workflow.index('azd provision --no-state --no-prompt')
        final = workflow.index('identity_selected_package.py workflow-predeploy')
        deploy = workflow.index('deploy niobiumidentity --from-package')
        complete = workflow.index('identity_selected_package.py complete')
        self.assertTrue(package < selection < provision < final < deploy < complete)
        self.assertEqual(0, workflow.count("azd package --no-prompt"))
        self.assertEqual(0, workflow.count("azd deploy --no-prompt"))
        self.assertEqual(2, workflow.count("test-v2-required|prod-v2-required)"))
        self.assertNotIn("prod-legacy)", workflow)
        self.assertNotIn("azd package --no-prompt", workflow)
        self.assertNotIn("azd deploy --no-prompt", workflow)
        self.assertIn("if: github.ref == 'refs/heads/main'", workflow)
        # Workflow edits still select the normal infra-change detector in
        # each job; the staged TEST package route does not bypass PROD.
        self.assertEqual(2, workflow.count('git diff --name-only "$BASE_SHA" "$GITHUB_SHA" -- infra/ .github/workflows/azure-deploy.yml'))
        self.assertEqual(2, workflow.count('git diff-tree --no-commit-id --name-only -r "$GITHUB_SHA" -- infra/ .github/workflows/azure-deploy.yml'))
        self.assertIn('azd provision --no-state --no-prompt', workflow)
        self.assertIn('python3 scripts/profile_grants.py --reconcile', workflow)

    def test_shared_publish_shell_one_named_package_and_deploy_with_inert_tools(self):
        workflow = (evidence.ROOT / ".github/workflows/azure-deploy.yml").read_text()
        publish = publish_shell(workflow)
        # Only this fixed shell body is run. All provider/script commands
        # resolve to private non-forwarding stubs; no real azd or Azure CLI.
        stub = r'''import os, pathlib, sys
args = sys.argv[1:]
tool = pathlib.Path(sys.argv[0]).name
events = pathlib.Path(os.environ["FIXTURE_EVENTS"])
tier = os.environ["AZURE_ENV_NAME"]
required = {
    "test": ("IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY", "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE", "PASSWORD_HASH_KEY", "IDENTITYAPIOPTIONS__TOTPKEY"),
    "prod": ("IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY", "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE", "IDENTITYAPIOPTIONS__TOTPKEY"),
}[tier]
expected = {"APPSETTING_KV_" + name: "fixture-only-" + tier + "-" + name for name in required}
def projected():
    return {name: value for name, value in os.environ.items() if name.startswith("APPSETTING_KV_")}
def record(name):
    with events.open("a") as f:
        f.write(name + "\n")
def insist(value):
    if not value:
        raise SystemExit(91)
def package():
    state = pathlib.Path(os.environ["IDENTITY_SELECTED_PACKAGE_DIR"]).resolve()
    insist(state.parent == pathlib.Path(os.environ["RUNNER_TEMP"]).resolve()
            and state.name.startswith("identity-selected."))
    return state / "identity.zip"
if tool == "azd":
    if args[:1] == ["package"]:
        insist(not any(name.startswith("APPSETTING_KV_") for name in os.environ))
        path = package()
        insist(args == ["package", "niobiumidentity", "--output-path", str(path), "--no-prompt"] and not path.exists())
        marker = path.with_name("identity-release.marker")
        insist(os.environ.get("IDENTITY_RELEASE_MARKER_PATH") == str(marker)
                and marker.read_bytes() == b"a" * 64)
        path.write_bytes(b"fictional selected archive bytes")
        record("package")
    elif args == ["provision", "--no-state", "--no-prompt"]:
        insist("IDENTITY_RELEASE_MARKER_PATH" not in os.environ)
        insist(projected() == expected)
        record("provision")
        if os.environ.get("FIXTURE_REFUSE") == "provision":
            pathlib.Path("infra").mkdir()
            pathlib.Path("infra/main.bicepparam.backup").write_text("original")
            raise SystemExit(19)
    elif args[:1] == ["deploy"]:
        insist("IDENTITY_RELEASE_MARKER_PATH" not in os.environ)
        insist(not any(name.startswith("APPSETTING_KV_") for name in os.environ))
        path = package()
        insist(args == ["deploy", "niobiumidentity", "--from-package", str(path), "--no-prompt"]
                and path.read_bytes() == b"fictional selected archive bytes")
        record("deploy")
    else:
        raise SystemExit(91)
elif tool == "pwsh":
    insist(args[:2] == ["-NoProfile", "-File"])
    if args[2:] == ["./infra/scripts/ClearAppSettings.ps1"]:
        insist(pathlib.Path("infra/main.bicepparam.backup").read_text() == "original")
        record("restore-parameters")
    else:
        insist(args[2] == "./infra/scripts/SetKeyVaultSecrets.ps1" and args[3:] in (["-ValidateOnly"], ["-Existing"]))
        record(args[3])
        if args[3] == "-ValidateOnly" and projected() != expected:
            # Model refusal only; the separate real PowerShell hook fixtures
            # exercise exact input validation against a non-forwarding CLI.
            raise SystemExit(19)
        insist(projected() == expected)
        if os.environ.get("FIXTURE_REFUSE") == args[3]:
            raise SystemExit(19)
elif tool == "python3":
    if args == ["scripts/profile_grants.py"]:
        record("project-grants")
        print("FICTIONAL_GRANTS=present")
    elif args == ["scripts/email_registration.py"]:
        record("project-registration")
        print("FICTIONAL_REGISTRATION=present")
    elif args[:1] == ["scripts/identity_selected_package.py"] and len(args) == 2:
        phase = args[1]
        insist(phase in ("prepare", "select", "workflow-predeploy", "complete", "export-deployment-receipt", "cleanup"))
        record(phase)
        if phase != "cleanup":
            insist(not projected())
        if phase == "prepare":
            insist(os.environ["IDENTITY_SELECTED_PACKAGE_MODE"] == tier + "-v2-required"
                    and os.environ["GITHUB_JOB"] == tier
                    and (tier != "prod" or os.environ["GITHUB_REF"] == "refs/heads/main"))
            if os.environ.get("FIXTURE_REFUSE") == phase:
                raise SystemExit(19)
            insist("IDENTITY_RELEASE_MARKER_PATH" not in os.environ)
            package().with_name("identity-release.marker").write_bytes(b"a" * 64)
        elif phase != "cleanup":
            insist(package().read_bytes() == b"fictional selected archive bytes")
    elif args in (["scripts/profile_grants.py", "--reconcile"], ["scripts/profile_grants.py", "--verify"],
                  ["scripts/email_registration.py", "--verify"],
                  ["scripts/email_registration.py", "--check-test-route"], ["scripts/check_notification_sender.py", "test"]):
        if args[0] == "scripts/email_registration.py":
            insist(not projected())
        record(pathlib.Path(args[0]).stem + ":" + args[1])
    else:
        raise SystemExit(91)
else:
    raise SystemExit(91)
'''
        forced = "${{ inputs.force_provision }}"
        changed = "${{ steps.infra-changes.outputs.changed }}"
        self.assertEqual(1, publish.count(forced))
        self.assertEqual(1, publish.count(changed))
        required = {
            "test": ("IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY", "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE", "PASSWORD_HASH_KEY", "IDENTITYAPIOPTIONS__TOTPKEY"),
            "prod": ("IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY", "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE", "IDENTITYAPIOPTIONS__TOTPKEY"),
        }
        scenarios = [(tier, provision, None, False) for tier in required for provision in (False, True)]
        scenarios += [(tier, True, None, True) for tier in required]
        scenarios += [(tier, True, "missing-input", False) for tier in required]
        scenarios += [("test", False, "prepare", False), ("prod", False, "prepare", False),
                      ("test", False, "-ValidateOnly", False), ("test", True, "provision", False),
                      ("prod", False, "-Existing", False), ("prod", True, "provision", False),
                      ("prod", True, "existing-backup", False)]
        for tier, provision, refuse, force in scenarios:
            with self.subTest(tier=tier, provision=provision, refuse=refuse, force=force), tempfile.TemporaryDirectory() as tmp:
                tmp = Path(tmp).resolve()
                tools = tmp / "bin"; tools.mkdir()
                runner = tmp / "runner"; runner.mkdir()
                events = tmp / "events"
                for name in ("python3", "azd", "pwsh"):
                    target = tools / name
                    target.write_text(f"#!{sys.executable}\n" + stub)
                    target.chmod(0o700)
                env = {"PATH": str(tools) + ":/usr/bin:/bin", "HOME": str(tmp),
                       "RUNNER_TEMP": str(runner), "FIXTURE_EVENTS": str(events),
                       "IDENTITY_SELECTED_PACKAGE_MODE": tier + "-v2-required", "AZURE_ENV_NAME": tier,
                       "GITHUB_JOB": tier, "GITHUB_REF": "refs/heads/main" if tier == "prod" else "refs/heads/fictional"}
                env.update({ "APPSETTING_KV_" + name: "fixture-only-" + tier + "-" + name
                             for name in required[tier] })
                if refuse == "missing-input":
                    # Earlier source names are not a fallback when the new
                    # exact environment projection is incomplete.
                    name = required[tier][0]
                    env["APPSETTING_" + name] = env.pop("APPSETTING_KV_" + name)
                if refuse == "existing-backup":
                    (tmp / "infra").mkdir()
                    backup = tmp / "infra/main.bicepparam.backup"
                    backup.write_text("unrelated")
                if refuse:
                    env["FIXTURE_REFUSE"] = refuse
                shell = publish.replace(forced, "true" if force else "false").replace(changed, "true" if provision and not force else "false")
                result = subprocess.run(["/bin/bash", "-ec", shell], cwd=tmp, env=env, capture_output=True, text=True)
                self.assertNotIn("fixture-only-", result.stdout + result.stderr)
                if refuse == "existing-backup":
                    self.assertNotEqual(0, result.returncode)
                    self.assertEqual("unrelated", backup.read_text())
                    self.assertEqual(["project-grants", "project-registration"], events.read_text().splitlines())
                    continue
                self.assertEqual(19 if refuse else 0, result.returncode, result.stderr)
                expected = ["project-grants", "project-registration", "-ValidateOnly", "prepare", "package", "select"]
                expected += ["provision", "profile_grants:--reconcile"] if provision else ["profile_grants:--verify", "-Existing"]
                expected += ["email_registration:--verify",
                             "workflow-predeploy", "deploy", "complete"]
                if tier == "test":
                    expected.extend(["email_registration:--check-test-route", "check_notification_sender:test", "export-deployment-receipt"])
                failure_phase = "-ValidateOnly" if refuse == "missing-input" else refuse
                if failure_phase:
                    expected = expected[:expected.index(failure_phase) + 1]
                if failure_phase == "provision":
                    expected.append("restore-parameters")
                if failure_phase != "-ValidateOnly":
                    expected.append("cleanup")
                self.assertEqual(expected, events.read_text().splitlines())

    def test_current_mandatory_checks_and_hook_order_retained(self):
        config = (evidence.ROOT / "azure.yaml").read_text()
        project_verify = config.index("scripts/verify_delivery_binding.py")
        resources = config.index('scripts/check_identity_environment.py "$AZURE_ENV_NAME" --verify-resources')
        project_gate = config.index("scripts/identity_selected_package.py project-predeploy")
        service_gate = config.index("scripts/identity_selected_package.py service-predeploy")
        self.assertTrue(project_verify < resources < project_gate < service_gate)
        self.assertNotIn("project_email_delivery.py", config)
        self.assertIn("dotnet test --solution ../../Niobium.Identity.API.slnx --configuration Release", config)
        project = (evidence.ROOT / "src/Niobium.Identity.API.Server/Niobium.Identity.API.Server.csproj").read_text()
        self.assertNotIn("verify_identity_publish.py", project)
        self.assertNotIn("ProjectedEmailDeliveryHash", project)
        for action in ("project-predeploy", "service-predeploy"):
            self.assertIn(action, evidence.PHASES)


if __name__ == "__main__":
    unittest.main()
