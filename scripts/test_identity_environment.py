import json
import os
import re
import tempfile
from pathlib import Path
import subprocess
import sys
import unittest

import check_identity_environment as check


class IdentityEnvironmentTests(unittest.TestCase):
    policy = json.loads(check.POLICY.read_text())
    root = Path(__file__).resolve().parents[1]

    def env(self, stage):
        row = self.policy[stage]
        return {"AZURE_ENV_NAME": stage, "AZURE_RESOURCE_GROUP": row["resourceGroup"],
                "CUSTOM_DOMAIN_NAME": row["publicHost"]}

    def test_both_plan_entry_points(self):
        for stage in self.policy:
            result = subprocess.run([sys.executable, str(self.root / "scripts/check_identity_environment.py"), stage],
                                    env=self.env(stage), capture_output=True, text=True)
            self.assertEqual(0, result.returncode, result.stderr)

    def test_cross_tier_missing_host_and_projected_storage_rejected(self):
        for stage, other in [("test", "prod"), ("prod", "test")]:
            wrong = self.policy[other]
            for field, value in {
                "AZURE_ENV_NAME": other, "AZURE_RESOURCE_GROUP": wrong["resourceGroup"],
                "APP_SHORT_NAME": "another-app", "CUSTOM_DOMAIN_NAME": wrong["publicHost"],
                "APPSETTING_STORAGETABLEOPTIONS__FULLYQUALIFIEDDOMAINNAME": wrong["dataAccount"] + ".table.core.windows.net",
                "APPSETTING_AZUREWEBJOBSSTORAGE__TABLESERVICEURI": "https://" + wrong["dataAccount"] + ".table.core.windows.net",
                "APPSETTING_KV_STORAGETABLEOPTIONS__FULLYQUALIFIEDDOMAINNAME": "unread",
            }.items():
                with self.subTest(stage=stage, field=field), self.assertRaises(check.BoundaryError):
                    check.check_plan(stage, self.env(stage) | {field: value}, self.policy)
            with self.assertRaises(check.BoundaryError):
                check.check_plan(stage, self.env(stage) | {"CUSTOM_DOMAIN_NAME": ""}, self.policy)

    def test_canonicalized_duplicate_and_vault_aliases_rejected(self):
        env = self.env("test")
        host = self.policy["test"]["dataAccount"] + ".table.core.windows.net"
        with self.assertRaises(check.BoundaryError):
            check.check_plan("test", env | {"APPSETTING_STORAGETABLEOPTIONS__FULLYQUALIFIEDDOMAINNAME": host,
                              "AppSetting_StorageTableOptions:FullyQualifiedDomainName": host}, self.policy)
        with self.assertRaises(check.BoundaryError):
            check.check_plan("test", env | {"AppSetting_KV_StorageTableOptions:FullyQualifiedDomainName": "unread"}, self.policy)

    def test_readback_uses_metadata_only_and_rejects_missing_or_crossed_resources(self):
        for stage, other in [("test", "prod"), ("prod", "test")]:
            r, o = self.policy[stage], self.policy[other]
            endpoint = "https://" + r["dataAccount"] + ".table.core.windows.net/"
            def verify(hosts, endpoint):
                commands = []
                def read(cmd):
                    commands.append(cmd)
                    self.assertIn(r["resourceGroup"], cmd)
                    if cmd[:4] == ["functionapp", "config", "hostname", "list"]:
                        self.assertIn(r["functionApp"], cmd)
                        self.assertEqual(["--query", "[].name"], cmd[-2:])
                        return hosts
                    self.assertEqual(["storage", "account", "show"], cmd[:3])
                    self.assertIn(r["dataAccount"], cmd)
                    self.assertEqual(["--query", "primaryEndpoints.table"], cmd[-2:])
                    return endpoint
                check.check_resources(stage, r, self.policy, read)
                self.assertEqual(2, len(commands))
            verify([r["publicHost"], r["functionApp"] + ".azurewebsites.net"], endpoint)
            for hosts, ep in [([], endpoint), ([r["publicHost"], o["publicHost"]], endpoint),
                              ([r["publicHost"]], None), ([r["publicHost"]], "https://" + o["dataAccount"] + ".table.core.windows.net/")]:
                with self.subTest(stage=stage, hosts=hosts), self.assertRaises(check.BoundaryError):
                    verify(hosts, ep)

    def test_shared_profile_settings_and_isolated_legacy_grants(self):
        test, prod = (self.root / ".github/workflows/azure-deploy.yml").read_text().split("\n  prod:")
        for stage, job in (("test", test), ("prod", prod)):
            self.assertIn(f"environment: '{stage}'", job)
            for field in ("WORKLOAD_CLIENT_ID", "PARTITION_ID"):
                self.assertIn(f"PROFILE_{field}: " + "${{ vars.INVOICING_PROFILE_" + field + " }}", job)
                self.assertIn(f"LEGACY_{field}: " + "${{ vars." + stage.upper() + "_INVOICING_PROFILE_" + field + " }}", job)
            self.assertNotIn("vars." + ("TEST" if stage == "prod" else "PROD") + "_", job)
            self.assertIn("PROFILEWORKLOADCLIENTS__0__CANREAD: 'true'", job)
            self.assertIn("PROFILEWORKLOADCLIENTS__0__CANWRITE: 'false'", job)

        self.assertIn("run: *publish", prod)
        check_grant = test.split("run: &publish |\n", 1)[1].split("azd package", 1)[0]
        prefix = "APPSETTING_IDENTITYAPIOPTIONS__PROFILEWORKLOADCLIENTS__0__"
        check_grant += f'echo "${prefix}CLIENTID" "${prefix}PROFILETENANTS__0"'
        for client, partition, old_client, old_partition, valid in (
            ("caller", "partition", "", "", True),
            ("", "", "caller", "partition", True),
            ("caller", "partition", "caller", "partition", True),
            ("caller", "partition", "other", "partition", False),
            ("caller", "partition", "caller", "other", False),
            ("caller", "", "caller", "partition", False),
            ("", "partition", "caller", "partition", False),
            ("", "", "caller", "", False),
            ("", "", "", "", False),
        ):
            with self.subTest(client=client, partition=partition, legacy=(old_client, old_partition)):
                settings = {"PROFILE_WORKLOAD_CLIENT_ID": client, "PROFILE_PARTITION_ID": partition,
                            "LEGACY_WORKLOAD_CLIENT_ID": old_client, "LEGACY_PARTITION_ID": old_partition}
                result = subprocess.run(["bash", "-ec", check_grant], env=settings, capture_output=True)
                self.assertEqual(valid, result.returncode == 0, result.stderr)
                self.assertEqual(b"caller partition" if valid else b"", result.stdout.strip())

    def test_normal_pipelines_use_mandatory_azd_hooks(self):
        jobs = (self.root / ".github/workflows/azure-deploy.yml").read_text().split("\n  prod:", 1)
        self.assertEqual(len(jobs), 2)
        publish = jobs[0].split("run: &publish |", 1)[1]
        for stage, job in zip(("test", "prod"), jobs):
            lines = [s.strip() for s in job.replace("run: *publish", publish).splitlines()]
            self.assertTrue(f"AZURE_ENV_NAME: '{stage}'" in lines, "Publish step must pin its tier.")
            self.assertTrue(f"AZURE_RESOURCE_GROUP: '{self.policy[stage]['resourceGroup']}'" in lines, "Publish step must pin its resource group.")
            self.assertLess(lines.index("azd package --no-prompt"), lines.index("azd provision --no-state --no-prompt"))
            self.assertEqual("fi", lines[lines.index("azd deploy --no-prompt")-1])
        cfg = (self.root / "azure.yaml").read_text().split("\ninfra:",1)[0]
        self.assertNotIn("continueOnError", cfg)
        pre = re.search(r"  preprovision:\n    - shell: sh\n      run: ([^\n]+)\n    - shell: pwsh\n      run: ./infra/scripts/SetAppSettings.ps1", cfg)
        deploy = re.search(r"  predeploy:\n    shell: sh\n    run: ([^\n]+)", cfg)
        self.assertIsNotNone(pre); self.assertIsNotNone(deploy)
        # Execute the registered shell commands against synthetic ARM metadata only.
        with tempfile.TemporaryDirectory() as temp:
            temp = Path(temp)
            (temp / "az").write_text("#!/bin/sh\ncase \"$1\" in\nfunctionapp) echo \"$MOCK_BINDINGS\";;\nstorage) echo \"$MOCK_TABLE\";;\n*) exit 1;;\nesac\n")
            (temp / "az").chmod(0o700)
            for stage, other in [("test", "prod"), ("prod", "test")]:
                row = self.policy[stage]
                env = self.env(stage) | {"PATH": str(temp) + os.pathsep + os.environ["PATH"],
                    "MOCK_BINDINGS": json.dumps([row["publicHost"]]),
                    "MOCK_TABLE": json.dumps("https://" + row["dataAccount"] + ".table.core.windows.net/")}
                def run(hook, inputs):
                    return subprocess.run(["sh", "-c", hook.group(1)], cwd=self.root, env=inputs,
                                          capture_output=True, text=True).returncode
                self.assertEqual(0, run(pre, env))
                self.assertEqual(0, run(deploy, env))
                self.assertNotEqual(0, run(pre, env | {"CUSTOM_DOMAIN_NAME": self.policy[other]["publicHost"]}))
                self.assertNotEqual(0, run(deploy, env | {"MOCK_BINDINGS": json.dumps([self.policy[other]["publicHost"]])}))


if __name__ == "__main__":
    unittest.main()
