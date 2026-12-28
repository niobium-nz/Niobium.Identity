"""Invented CI file/metadata and command output fixtures only; no azd or provider."""
import hashlib
from contextlib import redirect_stdout
import io
import os
from pathlib import Path
import stat
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import identity_selected_package as evidence
from test_selected_identity_package import entries, PROJECTION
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
            evidence.MODE: "test-required", evidence.DIRECTORY: str(self.state),
            evidence.BINARY: str(self.binary), "RUNNER_TEMP": str(self.runner),
            "AZURE_ENV_NAME": "test", "GITHUB_RUN_ID": "123", "GITHUB_RUN_ATTEMPT": "1", "GITHUB_JOB": "test",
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

    def build_fictional(self):
        p = self.root / evidence.PROJECTION
        p.parent.mkdir(parents=True)
        p.write_bytes(PROJECTION)
        p.chmod(0o644)
        archive = self.state / evidence.PACKAGE
        with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as z:
            for name, value in entries():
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
        self.assertEqual(PROJECTION, projection.read_bytes())
        evidence.cleanup(self.root, self.env, binding=self.binding)
        self.assertFalse((self.root / evidence.MARKER).exists())
        self.assertTrue(archive.is_file())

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

    def test_binary_drift_refuses_after_initial_workflow_check(self):
        archive, projection = self.selected()
        self.phase("workflow-predeploy")
        self.binary.write_bytes(b"different fictional tool")
        with self.assertRaises(PublishError):
            self.phase("project-predeploy")
        self.assertFalse((self.state / "project-predeploy.json").exists())

    def test_projection_drift_refuses_before_workflow_check(self):
        archive, projection = self.selected()
        projection.write_bytes(b"changed fictional descriptor")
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

    def test_legacy_and_manual_hook_paths_do_not_claim_qualification(self):
        self.phase("project-predeploy", {})
        self.phase("service-predeploy", {evidence.MODE: "prod-legacy", "AZURE_ENV_NAME": "prod"})
        self.assertFalse(any(self.state.iterdir()))
        with self.assertRaises(PublishError):
            self.phase("service-predeploy", {evidence.MODE: "prod-legacy", "AZURE_ENV_NAME": "test"})
        with self.assertRaises(PublishError):
            self.phase("service-predeploy", {evidence.MODE: "unknown"})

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


class WorkflowSourceTests(unittest.TestCase):
    def test_test_explicit_route_and_prod_legacy_own_modes(self):
        workflow = (evidence.ROOT / ".github/workflows/azure-deploy.yml").read_text()
        self.assertEqual(1, workflow.count("IDENTITY_SELECTED_PACKAGE_MODE: 'test-required'"))
        self.assertEqual(1, workflow.count("IDENTITY_SELECTED_PACKAGE_MODE: 'prod-legacy'"))
        self.assertEqual(1, workflow.count('run: &publish |'))
        self.assertEqual(1, workflow.count('run: *publish'))
        package = workflow.index('package niobiumidentity --output-path')
        selection = workflow.index('identity_selected_package.py select')
        provision = workflow.index('azd provision --no-state --no-prompt')
        final = workflow.index('identity_selected_package.py workflow-predeploy')
        deploy = workflow.index('deploy niobiumidentity --from-package')
        complete = workflow.index('identity_selected_package.py complete')
        self.assertTrue(package < selection < provision < final < deploy < complete)
        self.assertEqual(1, workflow.count("azd package --no-prompt"))
        self.assertEqual(1, workflow.count("azd deploy --no-prompt"))
        self.assertRegex(workflow, r'prod-legacy\)\s+\[\[ "\$AZURE_ENV_NAME" == "prod" \]\].*\n\s+azd package --no-prompt')
        self.assertRegex(workflow, r'prod-legacy\)\s+\[\[ "\$AZURE_ENV_NAME" == "prod" \]\].*\n\s+azd deploy --no-prompt')
        # Workflow edits still select the normal infra-change detector in
        # each job; the staged TEST package route does not bypass PROD.
        self.assertEqual(2, workflow.count('git diff --name-only "$BASE_SHA" "$GITHUB_SHA" -- infra/ .github/workflows/azure-deploy.yml'))
        self.assertEqual(2, workflow.count('git diff-tree --no-commit-id --name-only -r "$GITHUB_SHA" -- infra/ .github/workflows/azure-deploy.yml'))
        self.assertIn('azd provision --no-state --no-prompt', workflow)
        self.assertIn('python3 scripts/profile_grants.py --reconcile', workflow)

    def test_current_mandatory_checks_and_hook_order_retained(self):
        config = (evidence.ROOT / "azure.yaml").read_text()
        project_verify = config.index("scripts/project_email_delivery.py --verify")
        resources = config.index('scripts/check_identity_environment.py "$AZURE_ENV_NAME" --verify-resources')
        project_gate = config.index("scripts/identity_selected_package.py project-predeploy")
        service_gate = config.index("scripts/identity_selected_package.py service-predeploy")
        self.assertTrue(project_verify < resources < project_gate < service_gate)
        self.assertIn("python3 ../../scripts/project_email_delivery.py", config)
        self.assertIn("dotnet test --solution ../../Niobium.Identity.API.slnx --configuration Release", config)
        project = (evidence.ROOT / "src/Niobium.Identity.API.Server/Niobium.Identity.API.Server.csproj").read_text()
        self.assertIn("verify_identity_publish.py", project)
        self.assertIn("ProjectedEmailDeliveryHash", project)


if __name__ == "__main__":
    unittest.main()
