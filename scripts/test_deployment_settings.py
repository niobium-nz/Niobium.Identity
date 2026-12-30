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
        # Retire these two exceptions together when the existing PROD signing
        # pair is available under the matching environment names (#34).
        existing_sources = {
            ("prod", private): "APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY",
            ("prod", private + "PASSCODE"): "APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE",
        }
        for (stage, expected), job in zip(required.items(), workflow.split("\n  prod:"), strict=True):
            self.assertEqual(expected, set(MAP[stage]["vaultSettings"]))
            fixed = {private, "IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY", "PASSWORD_HASH_KEY"} if stage == "test" else set()
            self.assertCountEqual(fixed, MAP[stage]["referenceOnlySettings"])
            publish = job.split("      - name: Publish\n", 1)[1].split("\n        run:", 1)[0]
            for name in fixed:
                ref = f"@Microsoft.KeyVault(SecretUri=https://{MAP[stage]['keyVault']}.vault.azure.net/secrets/{name.replace('_', '-')}/)"
                self.assertIn(f"APPSETTING_{name}: '{ref}'", publish)
            mappings = [line.strip() for line in publish.splitlines() if line.strip().startswith(PREFIX)]
            approved = [PREFIX + name + ": ${{ secrets." + existing_sources.get((stage, name), PREFIX + name) + " }}"
                        for name in expected]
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
    return f"{1 + (row['vaultSettings'] + row['referenceOnlySettings']).index(name):032x}"
group = f"/subscriptions/{e['AZURE_SUBSCRIPTION_ID']}/resourceGroups/{row['resourceGroup']}/providers/"
vault = "https://" + row["keyVault"] + ".vault.azure.net/secrets/"
refs = "https://management.azure.com" + group + "Microsoft.Web/sites/" + row["functionApp"] + "/config/configreferences/appsettings"
assert "--only-show-errors" in args
assert "fictional-runner-content" not in str(args)
if args[:2] == ["resource", "show"]:
    kind = opt("resource-type")
    assert opt("resource-group") == row["resourceGroup"] and opt("subscription") == e["AZURE_SUBSCRIPTION_ID"]
    assert opt("name") == row[{"Microsoft.Web/sites": "functionApp", "Microsoft.KeyVault/vaults": "keyVault"}[kind]]
    event("resolve")
    print(group + kind + "/" + opt("name") + ("-other" if fail == "resource" else ""))
elif args[:4] == ["functionapp", "config", "appsettings", "list"]:
    assert opt("resource-group") == row["resourceGroup"] and opt("name") == row["functionApp"]
    assert opt("subscription") == e["AZURE_SUBSCRIPTION_ID"]
    assert opt("output") == "json"
    names = row["vaultSettings"] + row["referenceOnlySettings"]
    conditions = [f"(name=='{n}' && value=='@Microsoft.KeyVault(SecretUri={vault}{n.replace('_','-')}/)')" for n in names]
    assert opt("query") == "{names:[].name, matched:[?" + " || ".join(conditions) + "].name}"
    event("bindings")
    matched = names[::-1]
    if e["AZURE_ENV_NAME"] == "prod":
        names.extend(["IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY", "PASSWORD_HASH_KEY"])
    if fail == "case-alias":
        names.append(names[0].lower())
    elif fail == "colon-alias":
        names.append(names[0].replace("__", ":"))
    elif fail == "noncanonical":
        names[0] = names[0].lower()
    elif fail == "names":
        failed()
    elif fail == "binding":
        matched.pop()
    elif fail == "wrong-match":
        matched[0] = "OTHER_SETTING"
    elif fail == "invalid":
        matched = None
    print(json.dumps({"names": names + ["OTHER_SETTING"], "matched": matched}, indent=2))
elif args[:3] == ["rest", "--method", "put"]:
    assert opt("uri").startswith(vault) and opt("resource") == "https://vault.azure.net"
    name = opt("uri").split("?")[0].split("/")[-1].replace("-", "_")
    assert opt("body") == "@-" and opt("query") == "id" and opt("output") == "tsv"
    assert opt("uri") == vault + name.replace("_", "-") + "?api-version=7.4"
    assert json.load(sys.stdin) == {"value": e["APPSETTING_KV_" + name]}
    event("write")
    if fail == "write" and name == row["vaultSettings"][1]:
        failed()
    print("fictional-provider-content" if fail == "receipt" else opt("uri").split("?")[0] + "/" + version(name))
elif args[:3] == ["rest", "--method", "post"]:
    assert opt("uri") == refs + "/refresh?api-version=2022-03-01"
    event("refresh")
    if fail == "refresh":
        failed()
elif args[:3] == ["keyvault", "secret", "list-versions"]:
    assert opt("subscription") == e["AZURE_SUBSCRIPTION_ID"] and opt("vault-name") == row["keyVault"]
    assert opt("query") == "[].{id:id,created:attributes.created,enabled:attributes.enabled}"
    assert opt("output") == "json"
    name = opt("name").replace("-", "_")
    assert name in row["vaultSettings"]
    event("metadata")
    if fail == "metadata-failure":
        failed()
    latest = {"id": vault + opt("name") + "/" + version(name), "enabled": True,
              "created": "2026-12-29T06:34:51+00:00"}
    prior = dict(latest, id=vault + opt("name") + "/" + "e" * 32, created="2026-12-29T06:34:50+00:00")
    if fail == "metadata-stale":
        prior["created"] = "2026-12-29T06:34:52+00:00"
    if fail == "metadata-tie":
        prior["created"] = latest["created"]
    if fail == "metadata-wrong-vault":
        latest["id"] = latest["id"].replace(row["keyVault"], "unexpected")
    if fail == "metadata-disabled":
        latest["enabled"] = False
    if fail == "metadata-ambiguous":
        prior["created"] = "2026-12-29T06:34:50"
        latest["created"] = "2026-12-29T06:34:51"
    if fail == "metadata-malformed":
        prior["created"] = "fictional-provider-content"
    items = [latest, prior] if name == row["vaultSettings"][0] else [prior, latest]
    print(json.dumps([] if fail == "metadata-empty" else items, indent=2))
elif args[:3] == ["rest", "--method", "get"]:
    assert opt("uri").startswith(refs + "/")
    name = opt("uri").split("?")[0].split("/")[-1]
    assert opt("query") == "{status:properties.status, version:properties.activeVersion}"
    assert opt("output") == "json"
    event("verify")
    if fail == "unresolved":
        failed()
    if fail == "invalid-json":
        print("fictional-provider-content")
        raise SystemExit()
    status = {"denied": "AccessToKeyVaultDenied", "unknown": "fictional-provider-content"}.get(fail, "Resolved")
    active = version(name)
    if fail == "stale" or (fail == "last-stale" and name == row["vaultSettings"][-1]):
        active = "f" * 32
    if fail == "missing-version" or fail.startswith("metadata-"):
        active = None
    if fail == "empty-version":
        active = ""
    if fail == "bad-version":
        active = "fictional-provider-content"
    if fail == "stale-then-missing":
        active = "e" * 32 if Path("events").read_text().count("verify") == 1 else None
    if fail in ("unresolved-stale", "unresolved-bad", "unresolved-recover"):
        if Path("events").read_text().count("verify") == 1:
            status = "FetchTimedOut"
            active = ["malformed"] if fail == "unresolved-bad" else "e" * 32
        elif fail != "unresolved-recover":
            active = None
    if fail == "wrong-type":
        active = [active]
    print(json.dumps({"status": status, "version": active}))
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
        for name in row["referenceOnlySettings"]:
            env["APPSETTING_" + name] = f"@Microsoft.KeyVault(SecretUri=https://{row['keyVault']}.vault.azure.net/secrets/{name.replace('_', '-')}/)"
        return env

    def invoke(self, env, script="SetKeyVaultSecrets", args="", success=True):
        self.events.unlink(missing_ok=True)
        # Substitute only the polling delay. The hook still verifies real receipt comparisons.
        command = f"function Start-Sleep {{ param($Seconds) }}; & '{HOOKS / script}.ps1' {args}"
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

    def test_sync_each_tier_after_provision_and_against_existing_bindings(self):
        for stage, row in MAP.items():
            env = self.inputs(stage)
            self.assertEqual([], self.invoke(env, args="-ValidateOnly"))
            count = len(row["vaultSettings"])
            events = ["resolve"] * 2 + ["bindings"] + ["write"] * count + ["refresh"] + ["verify"] * (count + len(row["referenceOnlySettings"]))
            self.assertEqual(events, self.invoke(env))
            del env["keyVaultName"], env["functionAppName"]
            self.assertEqual(events, self.invoke(env, args="-Existing"))

    def test_ambiguous_or_unverified_deployed_names_stop_both_publish_paths_before_writes(self):
        for args in ("", "-Existing"):
            for fail in ("case-alias", "colon-alias", "noncanonical", "names", "binding", "wrong-match",
                         "invalid"):
                with self.subTest(args=args, fail=fail):
                    events = self.invoke(self.inputs("prod") | {"FAIL": fail}, args=args, success=False)
                    self.assertEqual(["resolve", "resolve", "bindings"], events)

    def test_reference_only_inputs_cannot_become_writes(self):
        env = self.inputs("test")
        name = MAP["test"]["referenceOnlySettings"][0]
        setting = "APPSETTING_" + name
        for extra in ({PREFIX + name: "fictional-runner-content"}, {setting: "fictional-runner-content"},
                      {setting.replace("__", ":"): env[setting]}, {setting: env[setting].replace("-test.", "-prod.")}):
            self.assertEqual([], self.invoke(env | extra, args="-ValidateOnly", success=False))
            self.assertEqual([], self.invoke(env | extra, args="-Existing", success=False))
        for fail in ("binding", "refresh", "unresolved"):
            events = self.invoke(env | {"FAIL": fail}, success=False)
            self.assertNotIn("write", events)
            self.assertEqual(7 if fail == "unresolved" else 0, events.count("verify"))

    def test_resolution_and_new_version_receipts_are_independent(self):
        for args in ("", "-Existing"):
            trial = self.inputs("test") | {"FAIL": "missing-version"}
            events = self.invoke(trial, args=args)
            self.assertEqual(3, events.count("verify"))
            self.assertNotIn("write", events)
            for stage, fail in (("test", "denied"), ("prod", "last-stale")):
                with self.subTest(args=args, stage=stage, fail=fail):
                    events = self.invoke(self.inputs(stage) | {"FAIL": fail}, args=args, success=False)
                    self.assertEqual(8 if fail == "last-stale" else 7, events.count("verify"))
                    self.assertEqual(1, events.count("refresh"))
        for fail in ("invalid-json", "wrong-type", "unknown", "bad-version", "stale-then-missing"):
            events = self.invoke(self.inputs("prod") | {"FAIL": fail}, args="-Existing", success=False)
            self.assertEqual(7, events.count("verify"))
            self.assertNotIn("metadata", events)

    def test_unresolved_version_disagreement_requires_a_later_resolved_match(self):
        for fail in ("unresolved-stale", "unresolved-bad"):
            events = self.invoke(self.inputs("prod") | {"FAIL": fail}, args="-Existing", success=False)
            self.assertEqual(7, events.count("verify"))
            self.assertNotIn("metadata", events)
        events = self.invoke(self.inputs("prod") | {"FAIL": "unresolved-recover"}, args="-Existing")
        self.assertEqual(1 + len(MAP["prod"]["vaultSettings"]), events.count("verify"))
        self.assertNotIn("metadata", events)

    def test_resolved_without_an_active_version_requires_the_newest_enabled_vault_receipt(self):
        for args in ("", "-Existing"):
            for fail in ("missing-version", "empty-version"):
                events = self.invoke(self.inputs("prod") | {"FAIL": fail}, args=args)
                self.assertEqual(["resolve"] * 2 + ["bindings", "write", "write", "refresh"] +
                                 ["verify", "metadata"] * 2, events)
            for error in ("failure", "stale", "tie", "wrong-vault", "disabled", "malformed", "ambiguous", "empty"):
                with self.subTest(args=args, error=error):
                    events = self.invoke(self.inputs("prod") | {"FAIL": "metadata-" + error}, args=args, success=False)
                    self.assertEqual(["refresh", "verify", "metadata"], events[-3:])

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

    def test_partial_write_refresh_and_resolution_errors_block_publishing(self):
        env = self.inputs("prod")
        for fail, writes, refreshes in (("resource", 0, 0), ("receipt", 1, 0), ("write", 2, 0),
                                      ("refresh", 2, 1), ("stale", 2, 1)):
            with self.subTest(fail=fail):
                events = self.invoke(env | {"FAIL": fail}, args="-Existing", success=False)
                self.assertEqual(writes, events.count("write"))
                self.assertEqual(refreshes, events.count("refresh"))
                self.assertEqual(7 if fail == "stale" else 0, events.count("verify"))


if __name__ == "__main__":
    unittest.main()
