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
from test_identity_selected_package import publish_shell

ROOT = Path(__file__).resolve().parents[1]
CLIENT = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"
CLIENT_B = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"
FIRST = {policy.CLIENTS: CLIENT}
MULTI = {policy.CLIENTS: CLIENT.upper() + ", " + CLIENT_B}


class GrantProjectionTests(unittest.TestCase):
    def test_one_or_more_clients_are_canonical_and_have_no_app_list(self):
        for env, clients in ((FIRST, [CLIENT]), (MULTI, [CLIENT, CLIENT_B])):
            rows = policy.settings(env)
            self.assertEqual(len(rows), 3 * len(clients))
            for index, client in enumerate(clients):
                prefix = f"{policy.PREFIX}__{index}__"
                self.assertEqual(rows[prefix + "CLIENTID"], client)
                self.assertEqual(rows[prefix + "CANREAD"], "true")
                self.assertEqual(rows[prefix + "CANWRITE"], "true")

    def test_configured_permissions_and_role_apply_to_every_trusted_client(self):
        rows = policy.settings(MULTI | {policy.WRITE: "false", policy.ROLE: "Profile.Reader"})
        self.assertEqual(len(rows), 8)
        for index, client in enumerate((CLIENT, CLIENT_B)):
            prefix = f"{policy.PREFIX}__{index}__"
            self.assertEqual(rows[prefix + "CLIENTID"], client)
            self.assertEqual(rows[prefix + "CANREAD"], "true")
            self.assertEqual(rows[prefix + "CANWRITE"], "false")
            self.assertEqual(rows[prefix + "REQUIREDROLE"], "Profile.Reader")

    def test_invalid_inputs_emit_no_partial_policy_or_values(self):
        with self.assertRaises(policy.BoundaryError):
            policy.settings({})
        invalid = [{policy.CLIENTS: value} for value in (
            "", " ", "private", "00000000-0000-0000-0000-000000000000", CLIENT.replace("-", ""),
            CLIENT + ",", "," + CLIENT, CLIENT + ", " + CLIENT.upper(), CLIENT + ",private",
            CLIENT + ", ," + CLIENT_B, CLIENT + "\nAPPSETTING_OTHER=true")]
        invalid += [{policy.WRITE: "yes"}, {policy.READ: "false", policy.WRITE: "false"},
                    {policy.ROLE: "bad\nrole"}, {policy.ROLE: "x" * 121},
                    {"appsetting_kv_IdentityAPIOptions:ProfileWorkloadClients:2:ClientId": CLIENT},
                    {"appsetting_IdentityAPIOptions:TrustedProfileClients:2:ClientId": CLIENT}]
        for changes in invalid:
            result = subprocess.run([sys.executable, "scripts/profile_grants.py"], cwd=ROOT,
                                    capture_output=True, text=True, env=FIRST | changes)
            self.assertNotEqual(result.returncode, 0)
            self.assertFalse(result.stdout)
            self.assertIn("Profile" if "appsetting" in str(changes) else "PROFILE_APP", result.stderr)
            for value in (CLIENT, CLIENT_B, "private", "Traceback"):
                self.assertNotIn(value, result.stderr)

    def test_each_environment_checks_live_grants_and_revocation_after_provisioning(self):
        for stage, row in json.loads(policy.POLICY.read_text()).items():
            env = FIRST | {"AZURE_ENV_NAME": stage, "AZURE_RESOURCE_GROUP": row["resourceGroup"],
                           "CUSTOM_DOMAIN_NAME": row["publicHost"]}
            multi = env | MULTI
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
            # Removing the first client moves the retained client to index zero.
            retained = env | {policy.CLIENTS: CLIENT_B, policy.WRITE: "true", policy.ROLE: "Profile.Editor"}
            deployed = policy.settings(retained)
            policy.verify(retained, run)
            deployed[policy.PREFIX + "__0__CANWRITE"] = "false"
            with self.assertRaises(policy.BoundaryError):
                policy.verify(retained, run)
            deployed = policy.settings(retained) | {"IdentityApiOptions:trustedProfileClients:2:ClientID": CLIENT_B}
            with self.assertRaises(policy.BoundaryError):
                policy.verify(retained, run)
            deployed = policy.settings(retained) | {"IdentityApiOptions:profileWorkloadClients:2:ClientID": CLIENT_B}
            with self.assertRaises(policy.BoundaryError):
                policy.verify(retained, run)
            with self.assertRaises(policy.BoundaryError):
                policy.verify(retained, Mock(return_value=Mock(returncode=1)))

    def test_only_provisioned_runs_retire_known_stale_fields_and_verify_readback(self):
        for stage, row in json.loads(policy.POLICY.read_text()).items():
            env = FIRST | {"AZURE_ENV_NAME": stage, "AZURE_RESOURCE_GROUP": row["resourceGroup"],
                           "CUSTOM_DOMAIN_NAME": row["publicHost"]}
            desired = policy.settings(env)
            stale = policy.settings(MULTI | {policy.ROLE: "Profile.Editor"})
            stale.update({policy.POLICY_PREFIXES[1] + "__0__" + field: "obsolete"
                          for field in ("CLIENTID", "PROFILETENANTS__0", "CANREAD", "CANWRITE")})
            unrelated = {"OTHER_SETTING": "preserve"}
            retired = sorted(stale.keys() - desired.keys())
            deployed = stale | unrelated
            deletes = []

            def command(args, **kwargs):
                self.assertIn(row["resourceGroup"], args)
                self.assertIn(row["functionApp"], args)
                self.assertTrue(kwargs["capture_output"])
                if "delete" in args:
                    self.assertEqual("none", args[args.index("--output") + 1])
                    removed = args[args.index("--setting-names") + 1:]
                    self.assertEqual(retired, removed)
                    deletes.append(removed)
                    if apply:
                        for key in removed:
                            del deployed[key]
                    return Mock(returncode=0)
                data = list(deployed) if args[-1] == "[].name" else [
                    {"name": k, "value": v} for k, v in deployed.items() if k.startswith(policy.PREFIX)]
                return Mock(returncode=0, stdout=json.dumps(data))

            apply = False
            with self.assertRaises(policy.BoundaryError):
                policy.verify(env, command)
            first = policy.PREFIX + "__0__CLIENTID"
            for broken in ({first: CLIENT_B}, {policy.PREFIX + "__0__UNKNOWN": CLIENT},
                           {"IdentityApiOptions:TrustedProfileClients:1:ClientID": CLIENT}):
                deployed = stale | unrelated | broken
                with self.assertRaises(policy.BoundaryError):
                    policy.verify(env, command, reconcile=True)
            del deployed[first]
            with self.assertRaises(policy.BoundaryError):
                policy.verify(env, command, reconcile=True)
            self.assertFalse(deletes)
            deployed = stale | unrelated
            with self.assertRaises(policy.BoundaryError):
                policy.verify(env, command, reconcile=True)
            apply = True
            policy.verify(env, command, reconcile=True)
            self.assertEqual(desired | unrelated, deployed)
            policy.verify(env, command, reconcile=True)
            self.assertEqual(2, len(deletes))

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell is required for the azd app settings hook")
    def test_actual_publish_script_and_hook_regenerate_indexes(self):
        workflow = (ROOT / ".github/workflows/azure-deploy.yml").read_text()
        # Only the actual shared projection prefix belongs in this local
        # fixture. Do not execute part of the following package-mode case.
        publish = publish_shell(workflow)
        mode = '          case "$IDENTITY_SELECTED_PACKAGE_MODE" in\n'
        self.assertEqual(2, publish.count(mode))
        before_package = publish.split(mode, 1)[0]
        self.assertTrue(before_package.rstrip().endswith('done <<< "$registration"'))
        self.assertNotIn("azd package", before_package)
        self.assertNotIn("azd deploy", before_package)
        self.assertNotIn('"$IDENTITY_SELECTED_PACKAGE_AZD" package', before_package)
        self.assertNotIn('"$IDENTITY_SELECTED_PACKAGE_AZD" deploy', before_package)
        with tempfile.TemporaryDirectory() as temp:
            target = Path(temp) / "main.bicepparam"
            shutil.copy(ROOT / "infra/main.bicepparam", target)
            for change in (MULTI | {policy.ROLE: "Profile.Editor"}, {}):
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
                self.assertNotIn(CLIENT_B, content + result.stdout)
        module = (ROOT / "infra/function-app.bicep").read_text()
        self.assertIn("properties: allAppSettings", module)
        self.assertIn("reduce(appSettings", module)
