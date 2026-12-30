"""Exercise the real deployment hooks against synthetic inputs and a non-forwarding CLI."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
HOOKS = ROOT / "infra/scripts"
MAP = json.loads((ROOT / "config/identity-profile-environments.json").read_text())
PREFIX = "APPSETTING_KV_"


class DeploymentContractTests(unittest.TestCase):
    def test_publish_projects_the_reviewed_environment_secret_names(self):
        workflow = (ROOT / ".github/workflows/azure-deploy.yml").read_text()
        private = "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY"
        required = {"test": set(), "prod": {private, private + "PASSCODE"}}
        for (stage, expected), job in zip(required.items(), workflow.split("\n  prod:"), strict=True):
            self.assertEqual(expected, set(MAP[stage]["vaultSettings"]))
            publish = job.split("      - name: Publish\n", 1)[1].split("\n        run:", 1)[0]
            mappings = [line.strip() for line in publish.splitlines() if line.strip().startswith(PREFIX)]
            approved = [PREFIX + name + ": ${{ secrets.APPSETTING_" + name + " }}" for name in expected]
            self.assertCountEqual(approved, mappings)
            # Permit the prefix on both sides of each approved mapping. Elsewhere
            # in the job only the existing shell cleanup may reference it.
            remaining = job.replace('unset "${!APPSETTING_KV_@}"', "")
            for mapping in approved:
                remaining = remaining.replace(mapping, "", 1)
            self.assertEqual(0, remaining.count(PREFIX), stage)
        hooks = (ROOT / "azure.yaml").read_text()
        self.assertIn("postprovision:\n    - shell: pwsh\n      run: ./infra/scripts/SetKeyVaultSecrets.ps1\n"
                      "    - shell: pwsh\n      run: ./infra/scripts/ClearAppSettings.ps1", hooks)
        bicep = (ROOT / "infra/function-app.bicep").read_text()
        self.assertIn("replace(substring(nextItem.name, 3), '_', '-')", bicep)


AZ = r'''
import json, os, sys
from pathlib import Path
e = os.environ
args = sys.argv[1:]
row = json.loads(e["ROW"])
fail = e.get("FAIL", "")
def opt(k):
    return args[args.index("--" + k) + 1]
def event(name):
    with Path("events").open("a") as f:
        print(name, file=f)
def failed():
    print("fictional-provider-content", file=sys.stderr)
    raise SystemExit(13)
def version(name):
    return f"{1 + row['vaultSettings'].index(name):032x}"
vault = "https://" + row["keyVault"] + ".vault.azure.net/secrets/"
assert "--only-show-errors" in args
assert "fictional-runner-content" not in str(args)
if args[:3] == ["rest", "--method", "put"]:
    assert opt("uri").startswith(vault) and opt("resource") == "https://vault.azure.net"
    name = opt("uri").split("?")[0].split("/")[-1].replace("-", "_")
    assert opt("body") == "@-" and opt("query") == "id" and opt("output") == "tsv"
    assert opt("uri") == vault + name.replace("_", "-") + "?api-version=7.4"
    assert json.load(sys.stdin) == {"value": e["APPSETTING_KV_" + name]}
    event("write")
    if fail == "write" and name == row["vaultSettings"][1]:
        failed()
    print("fictional-provider-content" if fail == "receipt" else opt("uri").split("?")[0] + "/" + version(name))
else:
    failed()
'''


@unittest.skipUnless(shutil.which("pwsh"), "PowerShell required for the deployment hooks")
class DeploymentHookTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        az = self.root / "az"
        az.write_text(f"#!{sys.executable}\n" + AZ)
        az.chmod(0o700)
        self.events = self.root / "events"

    def inputs(self, tier):
        row = MAP[tier]
        env = {"PATH": str(self.root) + os.pathsep + os.environ["PATH"], "HOME": str(self.root),
               "ROW": json.dumps(row), "AZURE_SUBSCRIPTION_ID": "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa",
               "AZURE_ENV_NAME": tier, "AZURE_RESOURCE_GROUP": row["resourceGroup"], "CUSTOM_DOMAIN_NAME": row["publicHost"],
               "keyVaultName": row["keyVault"], "functionAppName": row["functionApp"], "APPSETTING_ORDINARY": "generic"}
        if "DOTNET_ROOT" in os.environ:
            env["DOTNET_ROOT"] = os.environ["DOTNET_ROOT"]
        for name in row["vaultSettings"]:
            env[PREFIX + name] = f'@fictional-runner-content "{tier}"\r\n{name}\n'
        return env

    def invoke(self, env, script="SetKeyVaultSecrets", args="", success=True):
        self.events.unlink(missing_ok=True)
        command = f"& '{HOOKS / script}.ps1' {args}"
        run = subprocess.run(["pwsh", "-NoProfile", "-Command", command], cwd=self.root, env=env,
                             capture_output=True, text=True, timeout=30)
        self.assertNotIn("fictional-runner-content", run.stderr + run.stdout)
        self.assertNotIn("fictional-provider-content", run.stderr + run.stdout)
        self.assertEqual(success, run.returncode == 0, run.stderr)
        return self.events.read_text().splitlines() if self.events.exists() else []

    def test_parameter_generation_and_cleanup(self):
        env = self.inputs("prod")
        param = self.root / "main.bicepparam"
        original = (ROOT / "infra/main.bicepparam").read_bytes()
        param.write_bytes(original)
        self.invoke(env, "SetAppSettings", "-OutputPath ./main.bicepparam")
        generated = param.read_text()
        self.assertIn("readEnvironmentVariable('APPSETTING_ORDINARY')", generated)
        self.assertNotIn(PREFIX, generated)
        self.assertNotIn("fictional-runner-content", generated)
        for name in MAP["prod"]["vaultSettings"]:
            self.assertRegex(generated, f"name: 'KV_{name}'" + r"\s+value: ''")
        self.invoke(env, "ClearAppSettings", "-OutputPath ./main.bicepparam")
        self.assertEqual(original, param.read_bytes())
        self.assertFalse((self.root / "main.bicepparam.backup").exists())

    def test_only_the_existing_projection_is_written_after_provisioning(self):
        for stage, row in MAP.items():
            env = self.inputs(stage)
            self.assertEqual([], self.invoke(env, args="-ValidateOnly"))
            self.assertEqual(["write"] * len(row["vaultSettings"]), self.invoke(env))
        unexpected = self.inputs("test") | {PREFIX + "EXAMPLE": "fictional-runner-content"}
        self.assertEqual([], self.invoke(unexpected, args="-ValidateOnly", success=False))
        self.assertEqual([], self.invoke(unexpected, success=False))

    def test_invalid_inputs_stop_before_the_first_write(self):
        env = self.inputs("prod")
        last = MAP["prod"]["vaultSettings"][-1]
        without = env.copy()
        del without[PREFIX + last]
        for invalid in (without, env | {PREFIX + last: " "}, env | {PREFIX + last: "@Microsoft.KeyVault(invalid)"},
                        env | {"APPSETTING_" + last.replace("__", ":"): "alias"},
                        env | {"APPSETTING_" + last: "duplicate"}, env | {"APPSETTING_KV_EXTRA": "extra"},
                        env | {"AZURE_RESOURCE_GROUP": MAP["test"]["resourceGroup"]}):
            self.assertEqual([], self.invoke(invalid, args="-ValidateOnly", success=False))
            self.assertEqual([], self.invoke(invalid, success=False))
        for output in ("keyVaultName", "functionAppName"):
            self.assertEqual([], self.invoke(env | {output: "unexpected"}, success=False))

    def test_failed_write_stops_without_revealing_values(self):
        self.assertEqual(["write"], self.invoke(self.inputs("prod") | {"FAIL": "receipt"}, success=False))
        self.assertEqual(["write", "write"], self.invoke(self.inputs("prod") | {"FAIL": "write"}, success=False))


if __name__ == "__main__":
    unittest.main()
