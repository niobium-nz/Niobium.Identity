import base64
import contextlib
import io
import json
from pathlib import Path
import unittest
from unittest.mock import Mock
import uuid

import email_registration as registrations
from check_identity_environment import BoundaryError, POLICY
from test_identity_selected_package import publish_shell


class EmailRegistrationTests(unittest.TestCase):
    def test_no_independent_app_filter_or_key_value_is_projected(self):
        workflow = (Path(__file__).resolve().parents[1] / ".github/workflows/azure-deploy.yml").read_text()
        self.assertNotRegex(workflow, r"(?:vars|secrets)\.EMAIL_REGISTRATION_")
        for name in ("AZURE_CLIENT_ID", "AZURE_TENANT_ID", "AZURE_SUBSCRIPTION_ID"):
            self.assertIn("vars." + name + " || secrets." + name, workflow)
        for stage in ("test", "prod"):
            env = {"AZURE_ENV_NAME": stage}
            values = registrations.settings(env)
            self.assertEqual(2, len(values))
            self.assertIn("niobiumidentity-kv-" + stage + ".", values[registrations.NAMES[1]])
            self.assertIn("@Microsoft.KeyVault(", registrations.project(env))
            with self.assertRaises(BoundaryError):
                registrations.project(env | {"APPSETTING_IdentityAPIOptions:SelfRegistrationApps:1": "extra"})

    def test_key_initialization_is_tier_scoped_private_and_does_not_rotate(self):
        for stage, row in json.loads(POLICY.read_text()).items():
            env = {"AZURE_ENV_NAME": stage, "AZURE_RESOURCE_GROUP": row["resourceGroup"],
                   "CUSTOM_DOMAIN_NAME": row["publicHost"]}
            for enabled in (True, False, None):
                metadata = [{"name": registrations.KEY_NAME.lower(), "enabled": enabled}]
                existing = Mock(return_value=Mock(returncode=0, stdout=json.dumps(metadata)))
                if enabled:
                    registrations.ensure_key(env, existing)
                else:
                    with self.assertRaises(BoundaryError):
                        registrations.ensure_key(env, existing)
                existing.assert_called_once()
            with self.assertRaises(BoundaryError):
                registrations.ensure_key(env, Mock(return_value=Mock(returncode=1)))

            files = []
            def initialize(args, **kwargs):
                self.assertTrue(kwargs["capture_output"])
                if "keyvault" in args:
                    self.assertIn("niobiumidentity-kv-" + stage, args)
                if "list" in args:
                    return Mock(returncode=0, stdout="[]")
                if "set" in args:
                    path = Path(args[args.index("--file") + 1])
                    files.append(path)
                    self.assertEqual(0, path.stat().st_mode & 0o077)
                    self.assertEqual(32, len(base64.b64decode(path.read_bytes(), validate=True)))
                return Mock(returncode=0)
            registrations.ensure_key(env, initialize)
            self.assertEqual(1, len(files))
            self.assertFalse(files[0].exists())

    def test_verify_retries_a_stale_reference_even_with_an_existing_key_in_both_tiers(self):
        for stage, row in json.loads(POLICY.read_text()).items():
            env = {"AZURE_ENV_NAME": stage, "AZURE_RESOURCE_GROUP": row["resourceGroup"],
                   "CUSTOM_DOMAIN_NAME": row["publicHost"]}

            def check(states, refresh_ok=True):
                statuses = iter(states)
                actions = []
                def run(args, **kwargs):
                    self.assertTrue(kwargs["capture_output"])
                    if "functionapp" in args:
                        self.assertIn(row["functionApp"], args)
                        return Mock(returncode=0, stdout="/subscriptions/id/sites/" + row["functionApp"])
                    method = args[args.index("--method") + 1]
                    actions.append(method)
                    url = args[args.index("--uri") + 1]
                    self.assertIn("/sites/" + row["functionApp"] + "/config/configreferences/appsettings/", url)
                    if method == "post":
                        self.assertIn("/refresh?", url)
                        return Mock(returncode=0 if refresh_ok else 1)
                    self.assertIn("/IDENTITYAPIOPTIONS__EMAILCODEKEY?", url)
                    self.assertIn("properties.status", args)
                    value = next(statuses, "SecretNotFound")
                    return Mock(returncode=0 if value else 1, stdout=value)
                registrations.verify_reference(env, run, Mock())
                return actions

            self.assertEqual(["get"], check(["Resolved"]))
            self.assertEqual(["get", "post", "get", "get"], check(["SecretNotFound", "", "Resolved"]))
            with self.assertRaises(BoundaryError):
                check(["SecretNotFound"], refresh_ok=False)
            with self.assertRaises(BoundaryError):
                check(["SecretNotFound"])

    def test_only_test_checks_the_live_route_without_an_address_or_credentials(self):
        root = Path(__file__).resolve().parents[1]
        workflow = (root / ".github/workflows/azure-deploy.yml").read_text()
        # The common route check follows the complete explicit deployment
        # case, not an earlier package or predeploy command within that case.
        publish = publish_shell(workflow)
        lines = [line.strip() for line in publish.splitlines() if line.strip()]
        cases = [i for i, line in enumerate(lines) if line == 'case "$IDENTITY_SELECTED_PACKAGE_MODE" in']
        self.assertEqual(2, len(cases))
        deploy_case = cases[1]
        end = lines.index("esac", deploy_case + 1)
        named = lines.index('"$IDENTITY_SELECTED_PACKAGE_AZD" deploy niobiumidentity '
                            '--from-package "$IDENTITY_SELECTED_PACKAGE_DIR/identity.zip" --no-prompt')
        self.assertNotIn("azd deploy --no-prompt", lines)
        self.assertTrue(deploy_case < named < end)
        self.assertIn("test-required|prod-required)", lines[deploy_case + 1:named])
        self.assertEqual("python3 scripts/identity_selected_package.py complete", lines[named+1])
        refusal = lines.index("*)", named+1, end)
        self.assertIn("exit 1", lines[refusal+1:end])
        self.assertEqual(['if [[ "$AZURE_ENV_NAME" == "test" ]]; then',
                          "python3 scripts/email_registration.py --check-test-route", "fi"],
                         lines[end + 1:])
        self.assertEqual(workflow.count("--check-test-route"), 1)
        policy = json.loads(POLICY.read_text())
        row = policy["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        send = Mock(side_effect=[(503, False), (400, True), (404, True), (400, True)])
        wait = Mock()
        registrations.check_test_route(env, send, wait)
        wait.assert_called_once_with(5)
        zero = str(uuid.UUID(int=0))
        app = send.call_args_list[-1].args[1]
        self.assertNotEqual(uuid.UUID(app).int, 0)
        self.assertEqual([c.args for c in send.call_args_list],
                         [(row["publicHost"], key, body) for key, body in
                          [(zero, b"null"), (zero, b"null"), (zero, b"{}"), (app, b"{}")]])
        send.reset_mock()
        for wrong in ({"AZURE_ENV_NAME": "prod"}, {"CUSTOM_DOMAIN_NAME": policy["prod"]["publicHost"]}):
            with self.assertRaises(BoundaryError):
                registrations.check_test_route(env | wrong, send, wait)
        send.assert_not_called()
        for invalid in [(302, False), (400, False), (202, True), (404, False)]:
            with self.assertRaises(BoundaryError):
                registrations.check_test_route(env, Mock(return_value=invalid), wait)

    def test_reader_rollout_rejects_early_shared_key_projection_and_stale_host_aliases(self):
        for stage, row in json.loads(POLICY.read_text()).items():
            env = {"AZURE_ENV_NAME": stage, "AZURE_RESOURCE_GROUP": row["resourceGroup"],
                   "CUSTOM_DOMAIN_NAME": row["publicHost"]}
            for name in ("IDENTITYAPIOPTIONS__TOTPKEY", "IdentityAPIOptions:TOTPKey"):
                for prefix in ("APPSETTING_", "APPSETTING_KV_"):
                    with self.assertRaises(BoundaryError):
                        registrations.project(env | {prefix + name: "synthetic"})
                names = [*registrations.settings(env), name]
                read = Mock(return_value=Mock(returncode=0, stdout=json.dumps(names)))
                with self.assertRaises(BoundaryError):
                    registrations.verify(env, read)
                read.assert_called_once()
                self.assertEqual("[].name", read.call_args.args[0][-1])

    def test_reject_stale_registration_indexes_or_wrong_key(self):
        row = json.loads(POLICY.read_text())["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        expected = registrations.settings(env)

        def mock_read(command, **kwargs):
            data = list(expected) if command[-1] == "[].name" else [dict(name=k, value=v) for k, v in expected.items()]
            return Mock(returncode=0, stdout=json.dumps(data))

        registrations.verify(env, mock_read)
        expected[registrations.NAMES[1]] = "incorrect"
        with self.assertRaises(BoundaryError):
            registrations.verify(env, mock_read)
        expected = registrations.settings(env) | {registrations.NAMES[0]+"APPS__0": str(uuid.uuid4())}
        with self.assertRaises(BoundaryError):
            registrations.verify(env, mock_read)

    def test_route_readiness_uses_bounded_longer_window_and_unchanged_outcomes(self):
        row = json.loads(POLICY.read_text())["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        now = 0
        def clock(): return now
        def pause(seconds):
            nonlocal now
            now += seconds
        send = Mock(side_effect=[(404, False)] * 12 + [(400, True), (404, True), (400, True)])
        registrations.check_test_route(env, send, pause, clock)
        self.assertEqual(15, send.call_count)
        self.assertEqual(60, now)
        now = 0
        def slow(*args):
            nonlocal now
            now += 10
            return (404, False)
        with self.assertRaises(registrations.TestRouteFailure):
            registrations.check_test_route(env, slow, pause, clock)
        self.assertLessEqual(now, 180)

    def test_only_the_exact_documented_default_prefix_is_compared_without_an_address(self):
        row = json.loads(POLICY.read_text())["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        for response, category in (((400, True), "alternate-prefix-responded"),
                                   ((404, False), "alternate-prefix-unmapped"),
                                   ((502, False), "alternate-prefix-unexpected")):
            send = Mock(return_value=response)
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                registrations.report_test_route_prefix(env, send)
            send.assert_called_once_with(row["publicHost"], str(uuid.UUID(int=0)), b"null", prefix="/api")
            self.assertIn(category + " (not readiness proof)", out.getvalue())
        send = Mock()
        with contextlib.redirect_stdout(io.StringIO()):
            registrations.report_test_route_prefix(env | {"AZURE_ENV_NAME": "prod"}, send)
        send.assert_not_called()
        with self.assertRaises(BoundaryError):
            registrations.challenge_response(row["publicHost"], str(uuid.UUID(int=0)), b"null", prefix="/other")

    def test_default_site_comparison_uses_only_the_attested_test_default_and_no_address(self):
        row = json.loads(POLICY.read_text())["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        host = "niobiumidentity-func-test-abc123.westus2-01.azurewebsites.net"
        select = Mock(return_value=host)
        send = Mock(side_effect=[(404, False), (400, True)])
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            registrations.report_same_test_site_routes(env, select, send)
        select.assert_called_once_with(env)
        zero = str(uuid.UUID(int=0))
        self.assertEqual([c.args for c in send.call_args_list], [(host, zero, b"null"), (host, zero, b"null")])
        self.assertEqual([c.kwargs for c in send.call_args_list], [{"prefix": ""}, {"prefix": "/api"}])
        self.assertIn("same-site-root: HTTP 404, no-store=False", out.getvalue())
        self.assertIn("same-site-default-prefix: HTTP 400, no-store=True", out.getvalue())
        self.assertNotIn(host, out.getvalue())
        send = Mock()
        for foreign in ("other.invalid", "niobiumidentity-func-prod.azurewebsites.net", None):
            with contextlib.redirect_stdout(io.StringIO()):
                registrations.report_same_test_site_routes(env, Mock(return_value=foreign), send)
        send.assert_not_called()
