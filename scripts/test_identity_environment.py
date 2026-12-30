import json
import os
import re
import tempfile
from pathlib import Path
import subprocess
import shutil
import sys
import unittest

import check_identity_environment as check
from test_identity_selected_package import publish_shell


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

    def test_workload_selectors_are_owned_by_bicep_even_for_same_tier(self):
        for stage in self.policy:
            for key in check.TABLE_SETTINGS | check.NOTIFICATION_SETTINGS:
                for prefix in ("APPSETTING_", "APPSETTING_KV_"):
                    name = prefix + key.lower().replace("__", ":")
                    with self.subTest(stage=stage, name=name), self.assertRaises(check.BoundaryError):
                        check.check_plan(stage, self.env(stage) | {name: "unused"}, self.policy)

    def test_effective_workload_readback_requires_the_five_expected_names_and_matches(self):
        table = [check.TABLE_URI, check.TABLE_CLIENT, check.TABLE_CREDENTIAL]
        notification = [check.NOTIFICATION_NAMESPACE, check.NOTIFICATION_CLIENT]
        expected = table + notification
        for stage, other in (("test", "prod"), ("prod", "test")):
            row = self.policy[stage]
            client = "30000000-1111-4444-8888-000000000001" if stage == "test" else "30000000-1111-4444-8888-000000000002"
            def verify(settings, matched, total=None):
                commands = []
                def read(cmd):
                    commands.append(cmd)
                    self.assertEqual(["functionapp", "config", "appsettings", "list"], cmd[:4])
                    self.assertIn(row["resourceGroup"], cmd)
                    self.assertIn(row["functionApp"], cmd)
                    query = cmd[-1]
                    self.assertIn(row["dataAccount"] + ".table.core.windows.net", query)
                    self.assertIn(f"(name=='{check.TABLE_CLIENT}' && value=='{client}')", query)
                    self.assertIn("value=='managedidentity'", query)
                    self.assertIn(f"(name=='{check.NOTIFICATION_NAMESPACE}' && value=='niobiumnotify-sb-{stage}.servicebus.windows.net')", query)
                    self.assertIn(f"(name=='{check.NOTIFICATION_CLIENT}' && value=='{client}')", query)
                    self.assertNotIn(f"niobiumnotify-sb-{other}.servicebus.windows.net", query)
                    self.assertTrue(query.startswith("{total:length(@), names:[].name, matched:[?"))
                    self.assertTrue(query.endswith("].name}"))
                    return {"total": (len(settings) if isinstance(settings, list) else 0) if total is None else total,
                            "names": settings, "matched": matched}
                check.verify_workload_settings(stage, row, client, read)
                self.assertEqual(1, len(commands))
            verify(expected + ["unrelated"], list(reversed(expected)))
            # Preserve the prior Table binding refusals and independently
            # require both ordinary Notification settings (including aliases).
            for bad in (expected[1:], expected + [check.TABLE_URI], expected + ["AzureWebJobsStorage:ClientId"],
                        expected + ["STORAGETABLEOPTIONS__FULLYQUALIFIEDDOMAINNAME"],
                        expected + ["StorageTableOptions:EnableInteractiveIdentity"],
                        table, expected + [check.NOTIFICATION_NAMESPACE],
                        expected + ["NotificationQueueOptions:FullyQualifiedNamespace"],
                        expected + ["AzureWebJobsServiceBus:ClientId"], None):
                with self.subTest(stage=stage, names=bad), self.assertRaises(check.BoundaryError):
                    verify(bad, expected)
            for missing in table + notification:
                # CLI returns only setting names with exact expected values.
                # A missing match represents absent or different configuration.
                with self.subTest(stage=stage, missing=missing), self.assertRaises(check.BoundaryError):
                    verify(expected, [name for name in expected if name != missing])
            with self.assertRaises(check.BoundaryError):
                verify(expected, expected, total=len(expected) + 1)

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

    def test_both_stages_project_and_verify_the_full_policy(self):
        test, prod = (self.root / ".github/workflows/azure-deploy.yml").read_text().split("\n  prod:")
        for stage, job in (("test", test), ("prod", prod)):
            self.assertIn(f"environment: '{stage}'", job)
            fields = {"PROFILE_APP_" + suffix for suffix in ("CLIENT_IDS", "CAN_READ", "CAN_WRITE", "REQUIRED_ROLE")}
            self.assertEqual(fields, set(re.findall(r"(?:vars|secrets)\.(PROFILE_APP_\w+)", job)))
            for field in fields:
                self.assertIn(field + ": " + "${{ vars." + field + " }}", job)
            self.assertNotIn("PROFILEWORKLOADCLIENTS__", job)
            self.assertNotIn("TRUSTEDPROFILECLIENTS__", job)
            self.assertNotRegex(job, r"(?:vars|secrets)\.\w+_PROFILE_")
        self.assertIn("run: *publish", prod)
        self.assertLess(test.index("grants=$(python3 scripts/profile_grants.py)"), test.index('"$IDENTITY_SELECTED_PACKAGE_AZD" package niobiumidentity'))
        self.assertIn('export "$setting"', test)

    def test_normal_pipelines_use_mandatory_azd_hooks(self):
        jobs = (self.root / ".github/workflows/azure-deploy.yml").read_text().split("\n  prod:", 1)
        self.assertEqual(len(jobs), 2)
        publish = publish_shell(jobs[0])
        self.assertEqual(1, jobs[1].count("run: *publish"))
        for stage, mode, job in zip(("test", "prod"), ("test-required", "prod-required"), jobs):
            lines = [s.strip() for s in job.splitlines()]
            self.assertTrue(f"AZURE_ENV_NAME: '{stage}'" in lines, "Publish step must pin its tier.")
            self.assertTrue(f"AZURE_RESOURCE_GROUP: '{self.policy[stage]['resourceGroup']}'" in lines, "Publish step must pin its resource group.")
            self.assertIn(f"IDENTITY_SELECTED_PACKAGE_MODE: '{mode}'", lines)
        lines = [s.strip() for s in publish.splitlines() if s.strip()]
        cases = [i for i, line in enumerate(lines) if line == 'case "$IDENTITY_SELECTED_PACKAGE_MODE" in']
        self.assertEqual(2, len(cases))
        package_case, deploy_case = cases
        package_end = lines.index("esac", package_case + 1)
        deploy_end = lines.index("esac", deploy_case + 1)
        provision = lines.index("azd provision --no-state --no-prompt")
        self.assertTrue(package_case < package_end < provision < deploy_case < deploy_end)
        named_package = lines.index('"$IDENTITY_SELECTED_PACKAGE_AZD" package niobiumidentity '
                                    '--output-path "$IDENTITY_SELECTED_PACKAGE_DIR/identity.zip" --no-prompt')
        self.assertNotIn("azd package --no-prompt", lines)
        self.assertTrue(package_case < named_package < package_end)
        self.assertEqual("python3 scripts/identity_selected_package.py prepare", lines[named_package - 1])
        self.assertEqual("python3 scripts/identity_selected_package.py select", lines[named_package + 1])
        self.assertEqual(["python3 scripts/profile_grants.py --reconcile", "else"], lines[provision+1:provision+3])
        self.assertEqual(["python3 scripts/profile_grants.py --verify",
                          "pwsh -NoProfile -File ./infra/scripts/SetKeyVaultSecrets.ps1 -Existing", "fi", 'unset "${!APPSETTING_KV_@}"',
                          "python3 scripts/email_registration.py --ensure-key", "python3 scripts/email_registration.py --verify"],
                         lines[deploy_case-6:deploy_case])
        named_deploy = lines.index('"$IDENTITY_SELECTED_PACKAGE_AZD" deploy niobiumidentity '
                                   '--from-package "$IDENTITY_SELECTED_PACKAGE_DIR/identity.zip" --no-prompt')
        self.assertNotIn("azd deploy --no-prompt", lines)
        self.assertTrue(deploy_case < named_deploy < deploy_end)
        self.assertEqual("python3 scripts/identity_selected_package.py workflow-predeploy", lines[named_deploy-1])
        self.assertEqual("python3 scripts/identity_selected_package.py complete", lines[named_deploy+1])
        for start, command, end in ((package_case, named_package, package_end),
                                    (deploy_case, named_deploy, deploy_end)):
            self.assertEqual("test-required|prod-required)", lines[start+1])
            refusal = lines.index("*)", command + 1, end)
            self.assertIn("exit 1", lines[refusal+1:end])
            self.assertNotIn("prod-legacy)", lines[start:end])
        self.assertIn("if: github.ref == 'refs/heads/main'", jobs[1])
        cfg = (self.root / "azure.yaml").read_text().split("\ninfra:",1)[0]
        self.assertNotIn("continueOnError", cfg)
        pre = re.search(r"  preprovision:\n    - shell: sh\n      run: ([^\n]+)\n    - shell: pwsh\n"
                        r"      run: \./infra/scripts/SetKeyVaultSecrets\.ps1 -ValidateOnly\n"
                        r"    - shell: pwsh\n      run: \./infra/scripts/SetAppSettings\.ps1\n", cfg)
        deploy = re.search(r"^  predeploy:\n    shell: sh\n    run: \|\n((?:      [^\n]+\n)+)", cfg, re.M)
        self.assertIsNotNone(pre); self.assertIsNotNone(deploy)
        deploy_script = "\n".join(line[6:] for line in deploy.group(1).splitlines())
        self.assertEqual(["set -e", "python3 scripts/project_email_delivery.py --verify",
                          'python3 scripts/check_identity_environment.py "$AZURE_ENV_NAME" --verify-resources',
                          "python3 scripts/identity_selected_package.py project-predeploy"], deploy_script.splitlines())
        # Execute the registered shell commands against synthetic metadata only.
        with tempfile.TemporaryDirectory() as temp:
            temp = Path(temp)
            (temp / "az").write_text("#!/bin/sh\ncase \"$1 $2 $3\" in\n'functionapp config hostname') echo \"$MOCK_BINDINGS\";;\n'functionapp config appsettings') echo \"$MOCK_SETTINGS\";;\n'functionapp identity show') echo \"$MOCK_ATTACHMENT\";;\n'storage account show') echo \"$MOCK_TABLE\";;\n'account show --query') echo \"$MOCK_ACCOUNT\";;\n'identity show --resource-group') echo \"$MOCK_IDENTITY\";;\n'servicebus queue show') echo \"$MOCK_QUEUE\";;\n*) exit 1;;\nesac\n")
            (temp / "az").chmod(0o700)
            # The package projection is generated only in a disposable source fixture,
            # never in the actual checkout during verify-only CI.
            fixture = temp / "project"
            fixture.mkdir()
            shutil.copytree(self.root / "scripts", fixture / "scripts")
            shutil.copytree(self.root / "config", fixture / "config")
            (fixture / "src" / "Niobium.Identity.API.Server").mkdir(parents=True)
            for stage, other in [("test", "prod"), ("prod", "test")]:
                row = self.policy[stage]
                subscription = "10000000-1111-4444-8888-000000000001"
                tenant = "20000000-1111-4444-8888-000000000001"
                client = "30000000-1111-4444-8888-000000000001" if stage == "test" else "30000000-1111-4444-8888-000000000002"
                principal = "40000000-1111-4444-8888-000000000001" if stage == "test" else "40000000-1111-4444-8888-000000000002"
                identity = f"/subscriptions/{subscription}/resourceGroups/{row['resourceGroup']}/providers/Microsoft.ManagedIdentity/userAssignedIdentities/niobiumidentity-id-{stage}"
                queue = f"/subscriptions/{subscription}/resourceGroups/rg-niobium-notify-{stage}/providers/Microsoft.ServiceBus/namespaces/niobiumnotify-sb-{stage}/queues/notifycommand"
                prior = [check.TABLE_URI, check.TABLE_CLIENT, check.TABLE_CREDENTIAL]
                names = prior + [check.NOTIFICATION_NAMESPACE, check.NOTIFICATION_CLIENT]
                # The previous deployment has its reviewed Table bindings
                # but not the two staged ordinary Notification bindings.
                env = self.env(stage) | {"MOCK_SETTINGS": json.dumps({"total": len(prior), "names": prior, "matched": prior}),
                    "PATH": str(temp) + os.pathsep + os.environ["PATH"],
                    "AZURE_SUBSCRIPTION_ID": subscription, "AZURE_TENANT_ID": tenant,
                    "MOCK_BINDINGS": json.dumps([row["publicHost"]]),
                    "MOCK_TABLE": json.dumps("https://" + row["dataAccount"] + ".table.core.windows.net/"),
                    "MOCK_ACCOUNT": json.dumps({"id": subscription, "tenantId": tenant, "environmentName": "AzureCloud", "state": "Enabled"}),
                    "MOCK_ATTACHMENT": json.dumps({"type": "SystemAssigned, UserAssigned", "userAssignedIdentities": {identity: {"clientId": client, "principalId": principal}}}),
                    "MOCK_IDENTITY": json.dumps({"id": identity, "clientId": client, "principalId": principal}),
                    "MOCK_QUEUE": json.dumps({"id": queue, "status": "Active"})}
                def run(command, inputs):
                    return subprocess.run(["sh", "-c", command], cwd=fixture, env=inputs,
                                          capture_output=True, text=True).returncode
                self.assertEqual(0, run(pre.group(1), env))
                self.assertNotEqual(0, run(deploy_script, env))
                projected = subprocess.run(["python3", "scripts/project_email_delivery.py"], cwd=fixture, env=env, capture_output=True)
                # The actual prepackage projection must be able to succeed
                # against the prior deployment before infrastructure changes.
                self.assertEqual(0, projected.returncode)
                # The same candidate is not yet eligible for predeploy until
                # the ordinary Notification bindings are positively observed.
                refusal = subprocess.run([sys.executable, "scripts/project_email_delivery.py", "--verify"],
                                          cwd=fixture, env=env, capture_output=True, text=True)
                self.assertNotEqual(0, refusal.returncode)
                self.assertEqual("Identity email delivery projection failed (deployment-notification).", refusal.stderr.strip())
                self.assertNotEqual(0, run(deploy_script, env))
                # Simulate the fulfilled provisioning/skipped-binding contract:
                # no provider action, only a new sanitized fixture snapshot.
                env = env | {"MOCK_SETTINGS": json.dumps({"total": len(names), "names": names, "matched": names})}
                self.assertEqual(0, run(deploy_script, env))
                for other_queue in ({"id": queue, "status": "Disabled"},
                                    {"id": queue.replace("-" + stage, "-" + other), "status": "Active"}):
                    self.assertNotEqual(0, run(deploy_script, env | {"MOCK_QUEUE": json.dumps(other_queue)}))
                self.assertNotEqual(0, run(deploy_script, env | {
                    "MOCK_SETTINGS": json.dumps({"total": len(names), "names": names, "matched": names[1:]})}))
                refused = subprocess.run([sys.executable, "scripts/project_email_delivery.py", "--verify"],
                    cwd=fixture, env=env | {"MOCK_ACCOUNT": json.dumps({
                        "id": subscription, "tenantId": tenant,
                        "environmentName": "invented-private-metadata", "state": "Enabled"})},
                    capture_output=True, text=True)
                self.assertNotEqual(0, refused.returncode)
                self.assertEqual("Identity email delivery projection failed (account-match).", refused.stderr.strip())
                self.assertNotIn("invented-private-metadata", refused.stdout + refused.stderr)
                self.assertNotEqual(0, run(pre.group(1), env | {"CUSTOM_DOMAIN_NAME": self.policy[other]["publicHost"]}))
                self.assertNotEqual(0, run(deploy_script, env | {"MOCK_BINDINGS": json.dumps([self.policy[other]["publicHost"]])}))


if __name__ == "__main__":
    unittest.main()
