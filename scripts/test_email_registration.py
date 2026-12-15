import json
from pathlib import Path
import unittest
from unittest.mock import Mock
import uuid

import email_registration as registrations
from check_identity_environment import BoundaryError, POLICY


class EmailRegistrationTests(unittest.TestCase):
    def test_application_list_is_explicit_and_independent_of_profile_grants(self):
        a, b = str(uuid.uuid4()), str(uuid.uuid4())
        self.assertEqual({}, registrations.settings({"PROFILE_APP_ID": a}))
        root = Path(__file__).resolve().parents[1]
        workflow = (root / ".github/workflows/azure-deploy.yml").read_text()
        self.assertEqual(workflow.count("EMAIL_REGISTRATION_APP_IDS: ${{ vars.EMAIL_REGISTRATION_APP_IDS }}"), 2)
        for stage in ("test", "prod"):
            env = {"AZURE_ENV_NAME": stage, registrations.APPS: a + ", " + b}
            values = registrations.settings(env)
            self.assertEqual(a, values[registrations.NAMES[0] + "APPS__0"])
            self.assertEqual(b, values[registrations.NAMES[0] + "APPS__1"])
            self.assertIn("niobiumidentity-kv-" + stage + ".", values[registrations.NAMES[1]])
            self.assertIn("@Microsoft.KeyVault(", registrations.project(env))
            for invalid in (a + "," + a.upper(), a + ",", a + "\nBAD=1", str(uuid.UUID(int=0))):
                with self.assertRaises(BoundaryError):
                    registrations.project(env | {registrations.APPS: invalid})
            with self.assertRaises(BoundaryError):
                registrations.project(env | {"APPSETTING_IdentityAPIOptions:SelfRegistrationApps:1": a})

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
        enabled = env | {registrations.APPS: a + "," + b}
        send = Mock(side_effect=[(503, False), (400, True), (404, True), (400, True), (400, True)])
        wait = Mock()
        self.assertEqual(2, registrations.check_test_route(enabled, send, wait))
        wait.assert_called_once_with(5)
        zero = str(uuid.UUID(int=0))
        self.assertEqual([c.args for c in send.call_args_list],
                         [(row["publicHost"], app, body) for app, body in
                          [(zero, b"null"), (zero, b"null"), (zero, b"{}"), (a, b"{}"), (b, b"{}")]])
        send = Mock(side_effect=[(400, True), (404, True)])
        self.assertEqual(0, registrations.check_test_route(env, send, wait))
        self.assertEqual(send.call_count, 2)
        for wrong in ({"AZURE_ENV_NAME": "prod"}, {"CUSTOM_DOMAIN_NAME": policy["prod"]["publicHost"]}):
            with self.assertRaises(BoundaryError):
                registrations.check_test_route(env | wrong, send, wait)
        self.assertEqual(send.call_count, 2)
        for invalid in [(302, False), (400, False), (202, True), (404, False)]:
            with self.assertRaises(BoundaryError):
                registrations.check_test_route(env, Mock(return_value=invalid), wait)

    def test_reject_stale_registration_after_disabling(self):
        row = json.loads(POLICY.read_text())["test"]
        env = {"AZURE_ENV_NAME": "test", "AZURE_RESOURCE_GROUP": row["resourceGroup"],
               "CUSTOM_DOMAIN_NAME": row["publicHost"], registrations.APPS: str(uuid.uuid4())}
        expected = registrations.settings(env)

        def mock_read(command, **kwargs):
            data = list(expected) if command[-1] == "[].name" else [dict(name=k, value=v) for k, v in expected.items()]
            return Mock(returncode=0, stdout=json.dumps(data))

        registrations.verify(env, mock_read)
        with self.assertRaises(BoundaryError):
            registrations.verify(env | {registrations.APPS: ""}, mock_read)
        with self.assertRaises(BoundaryError):
            registrations.verify(env | {registrations.APPS: str(uuid.uuid4())}, mock_read)
