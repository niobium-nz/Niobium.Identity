import base64
import json
from pathlib import Path
import unittest
from unittest.mock import Mock
import uuid

import email_registration as registrations
from check_identity_environment import BoundaryError, POLICY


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
        lines = [line.strip() for line in workflow.splitlines()]
        deploy = lines.index("azd deploy --no-prompt")
        self.assertEqual(['if [[ "$AZURE_ENV_NAME" == "test" ]]; then',
                          "python3 scripts/email_registration.py --check-test-route", "fi"],
                         lines[deploy + 1:deploy + 4])
        self.assertEqual(workflow.count("--check-test-route"), 1)
        policy = json.loads(POLICY.read_text())
        row = policy["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"]}
        a, b = str(uuid.uuid4()), str(uuid.uuid4())
        a, b = sorted([a, b])
        env.update(PROFILE_APP_ID=a, PROFILE_APP_CLIENT_ID=str(uuid.uuid4()))
        enabled = env | {"PROFILE_APP_ID": a + "," + b}
        send = Mock(side_effect=[(503, False), (400, True), (404, True), (400, True), (400, True)])
        wait = Mock()
        self.assertEqual(2, registrations.check_test_route(enabled, send, wait))
        wait.assert_called_once_with(5)
        zero = str(uuid.UUID(int=0))
        self.assertEqual([c.args for c in send.call_args_list],
                         [(row["publicHost"], app, body) for app, body in
                          [(zero, b"null"), (zero, b"null"), (zero, b"{}"), (a, b"{}"), (b, b"{}")]])
        send = Mock(side_effect=[(400, True), (404, True), (400, True)])
        self.assertEqual(1, registrations.check_test_route(env, send, wait))
        self.assertEqual(send.call_count, 3)
        for wrong in ({"AZURE_ENV_NAME": "prod"}, {"CUSTOM_DOMAIN_NAME": policy["prod"]["publicHost"]}):
            with self.assertRaises(BoundaryError):
                registrations.check_test_route(env | wrong, send, wait)
        self.assertEqual(send.call_count, 3)
        for invalid in [(302, False), (400, False), (202, True), (404, False)]:
            with self.assertRaises(BoundaryError):
                registrations.check_test_route(env, Mock(return_value=invalid), wait)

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
