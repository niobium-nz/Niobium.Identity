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
        self.assertNotIn("--ensure-key", workflow)
        for stage in ("test", "prod"):
            env = {"AZURE_ENV_NAME": stage}
            self.assertEqual({registrations.LIMIT_SETTING: "30"}, registrations.settings(env))
            key = "APPSETTING_KV_" + registrations.TOTP_SETTING
            projection = registrations.project(env | {key: "fictional-not-a-real-key"})
            self.assertEqual("APPSETTING_" + registrations.LIMIT_SETTING + "=30", projection)
            self.assertNotIn("fictional", projection)
            for name in ("APPSETTING_IdentityAPIOptions:SelfRegistrationApps:1",
                         "APPSETTING_" + registrations.TOTP_SETTING, "APPSETTING_KV_IdentityAPIOptions:TOTPKey",
                         "APPSETTING_" + registrations.LEGACY_SETTING, "APPSETTING_KV_" + registrations.LEGACY_SETTING):
                with self.assertRaises(BoundaryError):
                    registrations.project(env | {name: "fixture"})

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
        self.assertIn("test-v2-required|prod-v2-required)", lines[deploy_case + 1:named])
        self.assertEqual("python3 scripts/identity_selected_package.py complete", lines[named+1])
        refusal = lines.index("*)", named+1, end)
        self.assertIn("exit 1", lines[refusal+1:end])
        self.assertEqual(['if [[ "$AZURE_ENV_NAME" == "test" ]]; then',
                          "python3 scripts/email_registration.py --check-test-route",
                          "python3 scripts/check_notification_sender.py test",
                          "python3 scripts/identity_selected_package.py export-deployment-receipt", "fi"],
                         lines[end + 1:])
        self.assertEqual(workflow.count("--check-test-route"), 1)
        policy = json.loads(POLICY.read_text())
        row = policy["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        send = Mock(side_effect=[(503, False), (400, True), (400, True), (400, True), (404, False)])
        wait = Mock()
        registrations.check_test_route(env, send, wait)
        wait.assert_called_once_with(5)
        zero = str(uuid.UUID(int=0))
        app = send.call_args_list[-2].args[1]
        self.assertNotEqual(uuid.UUID(app).int, 0)
        self.assertEqual([c.args for c in send.call_args_list],
                         [(row["publicHost"], key, body) for key, body in
                          [(zero, b"null"), (zero, b"null"), (zero, b"{}"), (app, b"{}"), (zero, b"null")]])
        self.assertEqual({"retired": True}, send.call_args_list[-1].kwargs)
        send.reset_mock()
        for wrong in ({"AZURE_ENV_NAME": "prod"}, {"CUSTOM_DOMAIN_NAME": policy["prod"]["publicHost"]}):
            with self.assertRaises(BoundaryError):
                registrations.check_test_route(env | wrong, send, wait)
        send.assert_not_called()
        for invalid in [(302, False), (400, False), (202, True), (404, False)]:
            with self.assertRaises(BoundaryError):
                registrations.check_test_route(env, Mock(return_value=invalid), wait)

    def test_retired_route_must_be_absent_and_probe_never_accepts_address_input(self):
        row = json.loads(POLICY.read_text())["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        send = Mock(side_effect=[(400, True)] * 4)
        with self.assertRaises(registrations.TestRouteFailure):
            registrations.check_test_route(env, send, Mock())
        self.assertEqual(4, send.call_count)
        from unittest.mock import patch
        with patch("email_registration.http.client.HTTPSConnection") as connect:
            with self.assertRaises(BoundaryError):
                registrations.typed_route_response(row["publicHost"], str(uuid.UUID(int=0)), b'{"fictional":"address"}')
            connect.assert_not_called()

    def test_verify_ignores_secret_values_and_refuses_missing_or_legacy_bindings(self):
        for tier, row in json.loads(POLICY.read_text()).items():
            env = {"AZURE_ENV_NAME": tier, "AZURE_RESOURCE_GROUP": row["resourceGroup"],
                   "CUSTOM_DOMAIN_NAME": row["publicHost"]}
            names = [registrations.LIMIT_SETTING, registrations.TOTP_SETTING]
            ordinary = {"total":len(names), "names":names, "matchedLimit":[registrations.LIMIT_SETTING]}
            ok = Mock(return_value=Mock(returncode=0, stdout=json.dumps(ordinary)))
            registrations.verify(env, ok)
            query = ok.call_args.args[0][-1]
            self.assertNotIn(registrations.TOTP_SETTING, query)
            self.assertNotIn(registrations.LEGACY_SETTING, query)
            self.assertNotIn(".value", query)
            self.assertIn("value=='30'", query)
            for invalid in ({"names":names,"matchedLimit":[]}, {"names":names[0:1]},
                            {"names":names[1:]}, {"names":names+[registrations.LEGACY_SETTING]},
                            {"names":names+["IdentityAPIOptions:EmailCodeKey"]},
                            {"names":names+["identityapioptions:totpkey"]},
                            {"names":names+[registrations.LIMIT_PREFIX+"APPS__0"]},
                            {"names":names+[None]}, {"unexpected":"fictional"}, {"total":3}, {"total":True}):
                read=Mock(return_value=Mock(returncode=0, stdout=json.dumps(ordinary | invalid)))
                with self.assertRaises(BoundaryError):
                    registrations.verify(env,read)
                read.assert_called_once()

    def test_route_readiness_uses_bounded_longer_window_and_unchanged_outcomes(self):
        row = json.loads(POLICY.read_text())["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        now = 0
        def clock(): return now
        def pause(seconds):
            nonlocal now
            now += seconds
        send = Mock(side_effect=[(404, False)] * 12 + [(400, True), (400, True), (400, True), (404, False)])
        registrations.check_test_route(env, send, pause, clock)
        self.assertEqual(16, send.call_count)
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
            registrations.typed_route_response(row["publicHost"], str(uuid.UUID(int=0)), b"null", prefix="/other")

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
