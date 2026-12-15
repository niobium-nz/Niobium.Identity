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
