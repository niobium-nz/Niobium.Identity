import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock

import profile_grants as policy

ROOT = Path(__file__).resolve().parents[1]
CLIENT = "11111111-1111-4111-8111-111111111111"
CLIENT_B = "22222222-2222-4222-8222-222222222222"
APP = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"
APP_B = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"
FIRST = {policy.CLIENT: CLIENT, policy.APP: APP}
SECOND = {policy.CLIENT: CLIENT, policy.APP: APP_B, policy.READ: True, policy.WRITE: True, policy.ROLE: "Profile.Editor"}
OTHER = {policy.CLIENT: CLIENT_B, policy.APP: APP, policy.READ: False, policy.WRITE: True}


class GrantProjectionTests(unittest.TestCase):
    def test_shared_identity_supports_one_or_more_apps_without_extra_grants(self):
        for apps in ([APP], [APP, APP_B]):
            rows = policy.settings(FIRST | {policy.APP: ", ".join(apps)})
            self.assertEqual(len(rows), 4 * len(apps))
            for index, app in enumerate(apps):
                prefix = f"{policy.PREFIX}__{index}__"
                self.assertEqual(rows[prefix + "CLIENTID"], CLIENT)
                self.assertEqual(rows[prefix + "PROFILETENANTS__0"], app)
                self.assertEqual(rows[prefix + "CANREAD"], "true")
                self.assertEqual(rows[prefix + "CANWRITE"], "true")
        self.assertEqual("false", policy.settings(FIRST | {policy.WRITE: "false"})[policy.PREFIX + "__0__CANWRITE"])

    def test_independent_grants(self):
        rows = policy.settings(FIRST | {policy.ADDITIONAL: json.dumps([SECOND, OTHER])})
        for index, (client, app, read, write, role) in enumerate((
                (CLIENT, APP, "true", "true", None),
                (CLIENT, APP_B, "true", "true", "Profile.Editor"),
                (CLIENT_B, APP, "false", "true", None))):
            prefix = f"{policy.PREFIX}__{index}__"
            self.assertEqual(rows[prefix + "CLIENTID"], client)
            self.assertEqual(rows[prefix + "PROFILETENANTS__0"], app)
            self.assertEqual(rows[prefix + "CANREAD"], read)
            self.assertEqual(rows[prefix + "CANWRITE"], write)
            self.assertEqual(rows.get(prefix + "REQUIREDROLE"), role)
        self.assertEqual(len(rows), 13)
        self.assertEqual("true", policy.settings(FIRST | {policy.WRITE: "true"})[policy.PREFIX + "__0__CANWRITE"])

    def test_invalid_inputs_emit_no_partial_policy_or_values(self):
        invalid = [{policy.CLIENT: value} for value in ("", " ", "private", "0"*36, "00000000-0000-0000-0000-000000000000")]
        invalid += [{policy.APP: ""}, {policy.APP: APP.replace("-", "")}, {policy.WRITE: "yes"},
                    {policy.READ: "false", policy.WRITE: "false"}, {policy.APP: APP + ","},
                    {policy.APP: APP + "," + APP.upper()}, {policy.ROLE: "bad\nrole"}, {policy.ADDITIONAL: '{"private":true}'},
                    {policy.ADDITIONAL: '[{"x":1,"x":1}]'}, {policy.ADDITIONAL: "[broken"},
                    {"appsetting_kv_IdentityAPIOptions:ProfileWorkloadClients:2:ClientId": CLIENT}]
        for row in (None, {}, SECOND | {policy.CLIENT: None}, SECOND | {policy.READ: "true"},
                    SECOND | {policy.ROLE: ""}, SECOND | {"extra": True}, SECOND | {policy.APP: APP.upper()},
                    SECOND | {policy.READ: False, policy.WRITE: False}, SECOND | {policy.WRITE: 1}):
            invalid.append({policy.ADDITIONAL: json.dumps([row])})
        for changes in invalid:
            result = subprocess.run([sys.executable, "scripts/profile_grants.py"], cwd=ROOT,
                                    capture_output=True, text=True, env=FIRST | changes)
            self.assertNotEqual(result.returncode, 0)
            self.assertFalse(result.stdout)
            self.assertIn("Profile" if "appsetting" in str(changes) else "PROFILE_APP", result.stderr)
            for value in (CLIENT, APP, APP_B, "private", "Traceback"):
                self.assertNotIn(value, result.stderr)

    def test_each_environment_checks_live_grants_and_revocation_after_provisioning(self):
        for stage, row in json.loads(policy.POLICY.read_text()).items():
            env = FIRST | {"AZURE_ENV_NAME": stage, "AZURE_RESOURCE_GROUP": row["resourceGroup"],
                           "CUSTOM_DOMAIN_NAME": row["publicHost"]}
            multi = env | {policy.ADDITIONAL: json.dumps([SECOND])}
            deployed = policy.settings(multi)

            def run(cmd, **kwargs):
                self.assertIn(row["resourceGroup"], cmd)
                self.assertIn(row["functionApp"], cmd)
                self.assertTrue(kwargs["capture_output"])
                self.assertEqual("--query", cmd[-2])
                data = list(deployed) if cmd[-1] == "[].name" else [
                    {"name": k, "value": v} for k, v in deployed.items() if k.startswith(policy.PREFIX)]
                return Mock(returncode=0, stdout=json.dumps(data))

            policy.verify(multi, run)
            with self.assertRaises(policy.BoundaryError):
                policy.verify(env, run)
            # Promote the retained pair to index zero with its own permissions and role.
            retained = env | {policy.APP: APP_B, policy.WRITE: "true", policy.ROLE: "Profile.Editor"}
            deployed = policy.settings(retained)
            policy.verify(retained, run)
            deployed[policy.PREFIX + "__0__CANWRITE"] = "false"
            with self.assertRaises(policy.BoundaryError):
                policy.verify(retained, run)
            deployed = policy.settings(retained) | {"IdentityApiOptions:profileWorkloadClients:2:ClientID": CLIENT_B}
            with self.assertRaises(policy.BoundaryError):
                policy.verify(retained, run)
            with self.assertRaises(policy.BoundaryError):
                policy.verify(retained, Mock(return_value=Mock(returncode=1)))

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell is required for the azd app settings hook")
    def test_actual_publish_script_and_hook_regenerate_indexes(self):
        workflow = (ROOT / ".github/workflows/azure-deploy.yml").read_text()
        before_package = workflow.split("run: &publish |\n", 1)[1].split("azd package", 1)[0]
        with tempfile.TemporaryDirectory() as temp:
            target = Path(temp) / "main.bicepparam"
            shutil.copy(ROOT / "infra/main.bicepparam", target)
            for change in ({policy.ADDITIONAL: json.dumps([SECOND, OTHER])}, {}):
                env = FIRST | change | {"AZURE_ENV_NAME": "test", "PATH": os.environ["PATH"], "HOME": temp, "TARGET": str(target)}
                if "DOTNET_ROOT" in os.environ:
                    env["DOTNET_ROOT"] = os.environ["DOTNET_ROOT"]
                command = before_package + 'pwsh -NoProfile -File ./infra/scripts/SetAppSettings.ps1 -OutputPath "$TARGET"'
                result = subprocess.run(["bash", "-ec", command], cwd=ROOT, env=env, capture_output=True, text=True)
                self.assertEqual(0, result.returncode, result.stderr)
                content = target.read_text()
                expected = policy.settings(env)
                self.assertEqual(content.count("name: '" + policy.PREFIX), len(expected))
                for key in expected:
                    self.assertIn(f"readEnvironmentVariable('APPSETTING_{key}')", content)
                self.assertNotIn(CLIENT, content + result.stdout)
                self.assertNotIn(APP, content + result.stdout)
        module = (ROOT / "infra/function-app.bicep").read_text()
        self.assertIn("properties: allAppSettings", module)
        self.assertIn("reduce(appSettings", module)
