"""Exercise the real deployment hooks against synthetic inputs and a non-forwarding CLI."""
import base64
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
        required = {
            "test": ["IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY",
                     "IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY", "PASSWORD_HASH_KEY", "IDENTITYAPIOPTIONS__TOTPKEY"],
            "prod": ["IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY",
                     "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE", "IDENTITYAPIOPTIONS__TOTPKEY"],
        }
        for (stage, expected), job in zip(required.items(), workflow.split("\n  prod:"), strict=True):
            self.assertCountEqual(expected, MAP[stage]["vaultSettings"])
            # All #34 settings are managed in the candidate: no reference-only
            # or legacy source fallback is present.
            self.assertEqual([], MAP[stage]["referenceOnlySettings"])
            publish = job.split("      - name: Publish\n", 1)[1].split("\n        run:", 1)[0]
            for name in expected:
                self.assertNotIn(f"APPSETTING_{name}:", publish)
            mappings = [line.strip() for line in publish.splitlines() if line.strip().startswith(PREFIX)]
            approved = [PREFIX + name + ": $" + "{{ secrets." + PREFIX + name + " }}"
                        for name in expected]
            self.assertCountEqual(approved, mappings)
            if stage == "prod":
                self.assertIn("APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY:", publish)
                self.assertNotIn("APPSETTING_PASSWORD_HASH_KEY:", publish)
            self.assertNotIn("APPSETTING_IDENTITYSERVICEOPTIONS__ACCESSTOKENSECRET:", publish)
            self.assertNotIn("IDENTITYAPIOPTIONS__EMAILCODEKEY", publish)
            # Permit the prefix on both sides of each exact mapping. Elsewhere
            # in the job only the existing shell cleanup may reference it.
            remaining = job.replace('unset "${!APPSETTING_KV_@}"', "")
            for mapping in approved:
                remaining = remaining.replace(mapping, "", 1)
            self.assertEqual(0, remaining.count(PREFIX), stage)
            for name in expected:
                self.assertNotIn("secrets.APPSETTING_" + name + " }}", job)
        hooks = (ROOT / "azure.yaml").read_text()
        self.assertIn("postprovision:\n    - shell: pwsh\n      run: ./infra/scripts/SetKeyVaultSecrets.ps1\n"
                      "    - shell: pwsh\n      run: ./infra/scripts/ClearAppSettings.ps1", hooks)
        bicep = (ROOT / "infra/function-app.bicep").read_text()
        self.assertIn("replace(substring(nextItem.name, 3), '_', '-')", bicep)

    def test_only_prod_reads_the_designated_ordinary_public_verifier(self):
        workflow = (ROOT / ".github/workflows/azure-deploy.yml").read_text()
        test, prod = workflow.split("\n  prod:")
        name = "APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY"
        mapping = name + ": $" + "{{ vars." + name + " }}"
        self.assertIn("environment: 'prod'", prod)
        self.assertNotIn("vars." + name, test)
        self.assertNotIn("-----BEGIN PUBLIC KEY-----", workflow)
        # Require exactly the ordinary environment-variable expression, with
        # no literal, previous-name, secret or code fallback for this setting.
        prod_lines = [line.strip() for line in prod.splitlines() if line.strip().startswith(name + ":")]
        self.assertEqual([mapping], prod_lines)
        publish = prod.split("      - name: Publish\n", 1)[1].split("\n        run:", 1)[0]
        self.assertIn(mapping, [line.strip() for line in publish.splitlines()])
        self.assertNotIn("secrets." + name, prod)

    def test_signing_preflight_precedes_hook_resource_lookup_and_managed_write(self):
        hook = (HOOKS / "SetKeyVaultSecrets.ps1").read_text()
        helper = (HOOKS / "AssertIdentitySigningInputs.ps1").read_text()
        binding_helper = (HOOKS / "AssertIdentitySigningBindings.ps1").read_text()
        check = hook.index("AssertIdentitySigningInputs.ps1")
        validation_done = hook.index("if ($ValidateOnly) { return }")
        resource_lookup = hook.index("az resource show")
        binding_check = hook.index("AssertIdentitySigningBindings.ps1")
        write = hook.index("az rest --method put")
        self.assertTrue(check < validation_done < resource_lookup < binding_check < write)
        self.assertTrue(helper.index("[IdentitySigningInputPreflight]::Match(") <
                        helper.index("if (-not $matchingSigningInputs)"))
        for operation in ("ImportFromPem", "ImportFromEncryptedPem", "ExportSubjectPublicKeyInfo"):
            self.assertIn(operation, helper)
            self.assertNotIn(operation, hook)
        self.assertNotIn("ExportPkcs8PrivateKey", helper)
        self.assertNotIn("ExportRSAPrivateKey", helper)
        self.assertNotIn("az rest", helper)
        self.assertNotIn("WriteAll", helper)
        self.assertIn("Identity signing configuration validation unavailable.", helper)
        self.assertIn("first.KeySize >= 2048 && second.KeySize >= 2048", helper)
        self.assertIn("MatchPublicKeys", binding_helper)
        self.assertIn("IDENTITYSERVICEOPTIONS__ACCESSTOKENSECRET", binding_helper)
        self.assertIn("IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE", binding_helper)
        self.assertNotIn("az rest", binding_helper)
        self.assertNotIn("WriteAll", binding_helper)
        self.assertIn("name=='IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY' && type(value)=='string'", hook)
        self.assertIn("length(value)<=`16384`", hook)
        self.assertIn("!contains(value,'PRIVATE KEY')", hook)
        self.assertIn("total:length(@), names:[].name", hook)
        self.assertIn("$bindings.total -ne $bindings.names.Count", hook)
        self.assertEqual(1, hook.count("az rest --method put"))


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
for name, value in e.items():
    if name.startswith("APPSETTING_KV_") or name == "APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY":
        if value and value in "\x00".join(args):
            failed()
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
    expected = "{total:length(@), names:[].name, matched:[?" + " || ".join(conditions) + "].name"
    is_prod = e["AZURE_ENV_NAME"] == "prod"
    if is_prod:
        expected += (", identityPublicKeys:[?name=='IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY' && "
                     "type(value)=='string' && length(value)<=`16384` && "
                     "contains(value,'-----BEGIN PUBLIC KEY-----') && contains(value,'-----END PUBLIC KEY-----') && "
                     "!contains(value,'PRIVATE KEY')].value")
    assert opt("query").replace("\r", "").replace("\n", "") == expected + "}"
    event("bindings")
    matched = names[::-1]
    if fail == "legacy-totp":
        names.append("IdentityAPIOptions:EmailCodeKey")
    if is_prod:
        public_name = "IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY"
        names.extend([public_name, "PASSWORD_HASH_KEY"])
        public_keys = [e["APPSETTING_" + public_name]]
        if fail == "public-missing":
            names.remove(public_name)
            public_keys = []
        elif fail == "public-duplicate":
            names.append(public_name)
        elif fail == "public-alias":
            names.append(public_name.replace("__", ":").lower())
        elif fail == "public-noncanonical":
            names[names.index(public_name)] = public_name.lower()
            public_keys = []
        elif fail == "public-mismatch":
            public_keys = [e["FIXTURE_OTHER_PUBLIC"]]
        elif fail == "public-filtered":
            public_keys = []
        elif fail == "public-malformed":
            public_keys = ["fixture-only-malformed"]
        elif fail == "public-private-label":
            public_keys = [e["APPSETTING_KV_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY"]]
        elif fail == "public-multiple":
            public_keys = public_keys * 2
        elif fail == "public-type":
            public_keys = [False]
        elif fail == "public-overbound":
            public_keys = ["fixture-only-malformed" * 1000]
        elif fail == "public-equivalent":
            public_keys = [e["FIXTURE_PUBLIC_MULTILINE"]]
    if fail == "symmetric":
        names.append("IDENTITYSERVICEOPTIONS__ACCESSTOKENSECRET")
    elif fail == "symmetric-alias":
        names.append("identityserviceoptions:accesstokensecret")
    elif fail == "deployed-test-passcode":
        names.append("IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE")
    elif fail == "deployed-test-passcode-alias":
        names.append("identityserviceoptions:idtokenprivatekeypasscode")
    elif fail == "malformed-name":
        names.append(123)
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
    # Model the actual list projection: a missing or null name does not
    # produce a null array entry in JMESPath; the row still counts toward
    # length(@). Non-null, non-string names remain in the projection.
    raw_rows = [{"name": name} for name in names + ["OTHER_SETTING"]]
    if fail == "missing-name":
        raw_rows.append({})
    elif fail == "null-name":
        raw_rows.append({"name": None})
    result = {"total": len(raw_rows),
              "names": [row["name"] for row in raw_rows if row.get("name") is not None],
              "matched": matched}
    if fail == "total-mismatch":
        result["total"] -= 1
    elif fail == "total-missing":
        del result["total"]
    elif fail == "total-string":
        result["total"] = str(result["total"])
    elif fail == "total-fraction":
        result["total"] = float(result["total"])
    elif fail == "total-boolean":
        result["total"] = True
    elif fail == "total-overbound":
        result["total"] = 4097
    elif fail == "total-zero":
        result["total"] = 0
    if is_prod:
        result["identityPublicKeys"] = public_keys
    if fail == "unexpected-field":
        result["unexpected"] = "fictional-provider-content"
    print(json.dumps(result, indent=2))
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
    @classmethod
    def setUpClass(cls):
        # Create only invented fixture keys in process memory. OpenSSL is
        # used only for fixture creation; the actual hook uses .NET libraries.
        # No files contain the keys and no subprocess output is displayed.
        binary = shutil.which("openssl")
        if binary is None:
            raise RuntimeError("OpenSSL is required to prepare synthetic signing inputs.")
        cls.fixture_passcode = "fixture-only-encrypted-passcode"
        def openssl(args, payload=b"", extra=None):
            env = {"PATH": os.environ["PATH"]}
            if extra:
                env.update(extra)
            run = subprocess.run([binary, *args], input=payload, env=env,
                                 capture_output=True, timeout=30, check=False)
            if run.returncode != 0:
                raise RuntimeError("Synthetic signing inputs could not be prepared.")
            return run.stdout
        cls.signing_inputs = {}
        cls.weak_signing_inputs = {}
        for stage in ("test", "prod"):
            for bits, destination in ((2048, cls.signing_inputs), (1024, cls.weak_signing_inputs)):
                private = openssl(["genpkey", "-algorithm", "RSA", "-pkeyopt", f"rsa_keygen_bits:{bits}"])
                public = openssl(["pkey", "-pubout"], private)
                if stage == "prod":
                    private = openssl(["pkcs8", "-topk8", "-v2", "aes-256-cbc", "-passout",
                                       "env:FIXTURE_SIGNING_PASSCODE"], private,
                                      {"FIXTURE_SIGNING_PASSCODE": cls.fixture_passcode})
                destination[stage] = (private.decode("ascii"), public.decode("ascii"))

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
        env[PREFIX + "IDENTITYAPIOPTIONS__TOTPKEY"] = base64.b64encode(bytes(range(32)) if tier == "test" else bytes(reversed(range(32)))).decode()
        private, public = self.signing_inputs[tier]
        env[PREFIX + "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY"] = private
        if tier == "test":
            env[PREFIX + "IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY"] = public
        else:
            env["FIXTURE_OTHER_PUBLIC"] = self.signing_inputs["test"][1]
            env["FIXTURE_PUBLIC_MULTILINE"] = public
            # The current PROD ordinary public setting is a compact PEM.
            env["APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY"] = "".join(public.splitlines())
            env[PREFIX + "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE"] = self.fixture_passcode
        return env

    def test_only_canonical_delivered_key_passes_preflight_in_each_tier(self):
        for tier in ("test", "prod"):
            env = self.inputs(tier)
            key = PREFIX + "IDENTITYAPIOPTIONS__TOTPKEY"
            for bad in ("", "not base64", " " * 44, base64.b64encode(bytes(31)).decode(),
                        base64.b64encode(bytes(32)).decode()):
                self.invoke(env | {key: bad}, args="-ValidateOnly", success=False)
                self.assertFalse(self.events.exists())
            self.invoke(env, args="-ValidateOnly")
            self.assertFalse(self.events.exists())
            for legacy in ("APPSETTING_IdentityAPIOptions:EmailCodeKey", PREFIX + "IDENTITYAPIOPTIONS__EMAILCODEKEY"):
                self.invoke(env | {legacy: "fixture-only"}, args="-ValidateOnly", success=False)
                self.assertFalse(self.events.exists())
            for mode in ("", "-Existing"):
                self.invoke(env | {"FAIL": "legacy-totp"}, args=mode, success=False)
                self.assertNotIn("write", self.events.read_text().splitlines())
                self.assertNotIn("refresh", self.events.read_text().splitlines())

    def invoke(self, env, script="SetKeyVaultSecrets", args="", success=True):
        self.events.unlink(missing_ok=True)
        # Substitute only the polling delay. The hook still verifies real receipt comparisons.
        command = f"function Start-Sleep {{ param($Seconds) }}; & '{HOOKS / script}.ps1' {args}"
        run = subprocess.run(["pwsh", "-NoProfile", "-Command", command], cwd=self.root, env=env,
                             capture_output=True, text=True, timeout=30)
        output = run.stderr + run.stdout
        # Do not include captured output in assertion messages, even if a
        # regression emits a synthetic value or PEM block.
        self.assertFalse(any(marker in output for marker in
                             ("fictional-runner-content", "fictional-provider-content",
                              "fixture-only-", "-----BEGIN", "-----END",
                              base64.b64encode(bytes(range(32))).decode(),
                              base64.b64encode(bytes(reversed(range(32)))).decode())),
                         "Hook emitted synthetic input or provider content.")
        self.assertEqual(success, run.returncode == 0, "Unexpected hook outcome.")
        return self.events.read_text().splitlines() if self.events.exists() else []

    def test_parameter_generation_and_cleanup(self):
        for tier, row in MAP.items():
            with self.subTest(tier=tier):
                env = self.inputs(tier)
                param = self.root / "main.bicepparam"
                original = (ROOT / "infra/main.bicepparam").read_bytes()
                param.write_bytes(original)
                self.invoke(env, "SetAppSettings", "-OutputPath ./main.bicepparam")
                generated = param.read_text()
                self.assertIn("readEnvironmentVariable('APPSETTING_ORDINARY')", generated)
                self.assertFalse(any(marker in generated for marker in
                                     (PREFIX, "fictional-runner-content", "fixture-only-encrypted-passcode",
                                      "-----BEGIN", "-----END")),
                                 "Generated parameters include a secret source or value.")
                for name in row["vaultSettings"]:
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
        for stage in MAP:
            for args in ("", "-Existing"):
                for fail in ("case-alias", "colon-alias", "noncanonical", "names", "binding", "wrong-match",
                             "invalid"):
                    with self.subTest(stage=stage, args=args, fail=fail):
                        events = self.invoke(self.inputs(stage) | {"FAIL": fail}, args=args, success=False)
                        self.assertEqual(["resolve", "resolve", "bindings"], events)

    def test_deployed_signing_modes_and_public_binding_are_verified_before_any_write(self):
        for stage, row in MAP.items():
            common = ("symmetric", "symmetric-alias", "malformed-name", "unexpected-field",
                      "missing-name", "null-name", "total-mismatch", "total-missing",
                      "total-string", "total-fraction", "total-boolean", "total-overbound", "total-zero")
            additional = (("deployed-test-passcode", "deployed-test-passcode-alias") if stage == "test" else
                          ("public-missing", "public-duplicate", "public-alias", "public-noncanonical",
                           "public-mismatch", "public-filtered", "public-malformed", "public-private-label",
                           "public-multiple", "public-type", "public-overbound"))
            for args in ("", "-Existing"):
                for fail in common + additional:
                    with self.subTest(stage=stage, args=args, fail=fail):
                        events = self.invoke(self.inputs(stage) | {"FAIL": fail}, args=args, success=False)
                        self.assertEqual(["resolve", "resolve", "bindings"], events)
                if stage == "prod":
                    # Public verifier representation may differ (compact vs
                    # multiline) as long as the actual configured pair matches.
                    count = len(row["vaultSettings"])
                    events = self.invoke(self.inputs(stage) | {"FAIL": "public-equivalent"}, args=args)
                    self.assertEqual(["resolve"] * 2 + ["bindings"] + ["write"] * count +
                                     ["refresh"] + ["verify"] * count, events)

    def test_legacy_inputs_do_not_silently_satisfy_the_new_source_mapping(self):
        for stage, row in MAP.items():
            env = self.inputs(stage)
            for name in row["vaultSettings"]:
                old = "APPSETTING_" + name
                legacy_value = (f"@Microsoft.KeyVault(SecretUri=https://{row['keyVault']}.vault.azure.net/secrets/"
                                f"{name.replace('_', '-')}/)" if stage == "test" else "fictional-runner-content")
                missing = env.copy()
                del missing[PREFIX + name]
                # An earlier workflow may have used a fixed reference or a
                # different secret source name. The candidate must not accept
                # either as a substitute or alongside the required projection.
                for args in ("-ValidateOnly", "-Existing", ""):
                    with self.subTest(stage=stage, name=name, args=args):
                        for invalid in (missing | {old: legacy_value}, env | {old: legacy_value}):
                            self.assertEqual([], self.invoke(invalid, args=args, success=False))

    def test_resolution_and_new_version_receipts_are_independent(self):
        for stage, row in MAP.items():
            count = len(row["vaultSettings"])
            for args in ("", "-Existing"):
                for fail, verifies in (("denied", 7), ("last-stale", count + 6)):
                    with self.subTest(args=args, stage=stage, fail=fail):
                        events = self.invoke(self.inputs(stage) | {"FAIL": fail}, args=args, success=False)
                        self.assertEqual(count, events.count("write"))
                        self.assertEqual(verifies, events.count("verify"))
                        self.assertEqual(1, events.count("refresh"))
            for fail in ("invalid-json", "wrong-type", "unknown", "bad-version", "stale-then-missing"):
                events = self.invoke(self.inputs(stage) | {"FAIL": fail}, args="-Existing", success=False)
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
        for stage, row in MAP.items():
            count = len(row["vaultSettings"])
            for args in ("", "-Existing"):
                for fail in ("missing-version", "empty-version"):
                    with self.subTest(stage=stage, args=args, fail=fail):
                        events = self.invoke(self.inputs(stage) | {"FAIL": fail}, args=args)
                        self.assertEqual(["resolve"] * 2 + ["bindings"] + ["write"] * count + ["refresh"] +
                                         ["verify", "metadata"] * count, events)
                for error in ("failure", "stale", "tie", "wrong-vault", "disabled", "malformed", "ambiguous", "empty"):
                    with self.subTest(stage=stage, args=args, error=error):
                        events = self.invoke(self.inputs(stage) | {"FAIL": "metadata-" + error}, args=args, success=False)
                        self.assertEqual(["refresh", "verify", "metadata"], events[-3:])

    def test_signing_configuration_accepts_runtime_compact_and_multiline_pem_forms(self):
        for stage in MAP:
            private, public = self.signing_inputs[stage]
            private_name = PREFIX + "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY"
            public_name = (PREFIX if stage == "test" else "APPSETTING_") + "IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY"
            for compact_public in (False, True):
                for compact_private in (False, True):
                    inputs = self.inputs(stage)
                    inputs[public_name] = "".join(public.splitlines()) if compact_public else public
                    inputs[private_name] = "".join(private.splitlines()) if compact_private else private
                    with self.subTest(stage=stage, compact_public=compact_public, compact_private=compact_private):
                        self.assertEqual([], self.invoke(inputs, args="-ValidateOnly"))

    def test_direct_signing_configuration_refuses_before_hook_resource_lookup(self):
        private_name = PREFIX + "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY"
        passcode_name = PREFIX + "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE"
        for stage in MAP:
            env = self.inputs(stage)
            other = "prod" if stage == "test" else "test"
            other_private, other_public = self.signing_inputs[other]
            public_name = (PREFIX if stage == "test" else "APPSETTING_") + "IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY"
            missing = env.copy()
            del missing[public_name]
            invalid = [
                ("missing-public", missing),
                ("independent-public-pair", env | {public_name: other_public}),
                ("private-as-public", env | {public_name: env[private_name]}),
                ("duplicate-public-pem", env | {public_name: env[public_name] + env[public_name]}),
                ("duplicate-private-pem", env | {private_name: env[private_name] + env[private_name]}),
                ("extra-text", env | {public_name: env[public_name] + "unrelated fixture data"}),
                ("wrong-private-form", env | {private_name: other_private}),
                ("malformed-private", env | {private_name: "fixture-only-malformed"}),
                ("malformed-public", env | {public_name: "fixture-only-malformed"}),
                ("public-colon-alias", env | {public_name.replace("__", ":"): env[public_name]}),
                ("symmetric-mode", env | {"APPSETTING_IDENTITYSERVICEOPTIONS__ACCESSTOKENSECRET": "fixture-only-symmetric"}),
                ("symmetric-alias", env | {"APPSETTING_identityserviceoptions:accesstokensecret": "fixture-only-symmetric"}),
            ]
            if stage == "prod":
                invalid.append(("incorrect-passcode", env | {passcode_name: "fixture-only-incorrect-passcode"}))
            else:
                invalid.append(("unexpected-ordinary-passcode",
                                env | {"APPSETTING_IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE": "fixture-only-passcode"}))
            for reason, inputs in invalid:
                for args in ("-ValidateOnly", "-Existing", ""):
                    with self.subTest(stage=stage, reason=reason, args=args):
                        self.assertEqual([], self.invoke(inputs, args=args, success=False))

    def test_matched_undersized_rsa_pairs_refuse_in_both_supported_formats(self):
        for stage in MAP:
            inputs = self.inputs(stage)
            private, public = self.weak_signing_inputs[stage]
            inputs[PREFIX + "IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY"] = private
            public_name = (PREFIX if stage == "test" else "APPSETTING_") + "IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY"
            inputs[public_name] = public
            for args in ("-ValidateOnly", "-Existing", ""):
                with self.subTest(stage=stage, args=args):
                    self.assertEqual([], self.invoke(inputs, args=args, success=False))

    def test_invalid_inputs_stop_before_the_first_write(self):
        for stage, row in MAP.items():
            env = self.inputs(stage)
            for name in row["vaultSettings"]:
                without = env.copy()
                del without[PREFIX + name]
                for invalid in (without, env | {PREFIX + name: " "}, env | {PREFIX + name: "@Microsoft.KeyVault(invalid)"}):
                    with self.subTest(stage=stage, name=name):
                        self.assertEqual([], self.invoke(invalid, args="-ValidateOnly", success=False))
                        self.assertEqual([], self.invoke(invalid, args="-Existing", success=False))
                        self.assertEqual([], self.invoke(invalid, success=False))
            name = row["vaultSettings"][0]
            other = "prod" if stage == "test" else "test"
            for invalid in (env | {"APPSETTING_" + name.replace("__", ":"): "alias"},
                            env | {"APPSETTING_" + name: "duplicate"}, env | {"APPSETTING_KV_EXTRA": "extra"},
                            env | {"AZURE_RESOURCE_GROUP": MAP[other]["resourceGroup"]}):
                self.assertEqual([], self.invoke(invalid, args="-ValidateOnly", success=False))
                self.assertEqual([], self.invoke(invalid, success=False))
            for output in ("keyVaultName", "functionAppName"):
                self.assertEqual([], self.invoke(env | {output: "unexpected"}, success=False))

    def test_partial_write_refresh_and_resolution_errors_block_publishing(self):
        for stage, row in MAP.items():
            env = self.inputs(stage)
            count = len(row["vaultSettings"])
            for args in ("", "-Existing"):
                for fail, writes, refreshes in (("resource", 0, 0), ("receipt", 1, 0), ("write", 2, 0),
                                                 ("refresh", count, 1), ("stale", count, 1)):
                    with self.subTest(stage=stage, args=args, fail=fail):
                        events = self.invoke(env | {"FAIL": fail}, args=args, success=False)
                        self.assertEqual(writes, events.count("write"))
                        self.assertEqual(refreshes, events.count("refresh"))
                        self.assertEqual(7 if fail == "stale" else 0, events.count("verify"))


if __name__ == "__main__":
    unittest.main()
