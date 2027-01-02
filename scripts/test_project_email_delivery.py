import json
import os
import stat
import tempfile
import unittest
from pathlib import Path
import xml.etree.ElementTree as ET

from check_identity_environment import BoundaryError
from verify_delivery_binding import POLICY, deployment_plan, verify
ROOT = POLICY.parent.parent
from email_delivery_resource_binding import ProjectionFailure, workload_binding

TEST_CLIENT = "f0000000-1111-4444-8888-000000000001"
PROD_CLIENT = "f0000000-1111-4444-8888-000000000002"
SUBSCRIPTION = "10000000-1111-4444-8888-000000000001"
TENANT = "20000000-1111-4444-8888-000000000001"
PRINCIPAL = "30000000-1111-4444-8888-000000000001"


class EmailDeliveryProjectionTests(unittest.TestCase):
    def setUp(self):
        self.policy = json.loads(POLICY.read_text())

    def environment(self, stage):
        row = self.policy[stage]
        return {
            "AZURE_ENV_NAME": stage,
            "AZURE_RESOURCE_GROUP": row["resourceGroup"],
            "CUSTOM_DOMAIN_NAME": row["publicHost"],
            "AZURE_SUBSCRIPTION_ID": SUBSCRIPTION,
            "AZURE_TENANT_ID": TENANT,
        }

    def test_both_tiers_bind_exact_workload_and_settings_without_output(self):
        for stage in ("test", "prod"):
            env = self.environment(stage)
            client = TEST_CLIENT if stage == "test" else PROD_CLIENT
            observed = []
            def bind(actual, actual_env, row):
                self.assertEqual((stage, env, self.policy[stage]), (actual, actual_env, row))
                observed.append("binding")
                return client
            def settings(actual, row, selected):
                self.assertEqual((stage, self.policy[stage], client), (actual, row, selected))
                observed.append("settings")
            verify(stage, env, self.policy, bind, settings)
            self.assertEqual(["binding", "settings"], observed)

    def test_wrong_or_missing_stage_and_resource_refuse_before_binding(self):
        for stage, env in ((None, {}), ("dev", {}), ("test", self.environment("prod")),
                           ("prod", {**self.environment("prod"), "CUSTOM_DOMAIN_NAME": self.policy["test"]["publicHost"]})):
            calls = []
            with self.assertRaises(BoundaryError):
                verify(stage, env, self.policy, lambda *args: calls.append(args), lambda *args: calls.append(args))
            self.assertFalse(calls)

    def test_existing_workload_and_matching_active_queue_metadata_are_exact_and_read_only(self):
        for stage in ("test", "prod"):
            env = self.environment(stage)
            row = self.policy[stage]
            client = TEST_CLIENT if stage == "test" else PROD_CLIENT
            path = (f"/subscriptions/{SUBSCRIPTION}/resourceGroups/{row['resourceGroup']}"
                    "/providers/Microsoft.ManagedIdentity/userAssignedIdentities/niobiumidentity-id-" + stage)
            queue = (f"/subscriptions/{SUBSCRIPTION}/resourceGroups/rg-niobium-notify-{stage}"
                     f"/providers/Microsoft.ServiceBus/namespaces/niobiumnotify-sb-{stage}/queues/notifycommand")
            good = [
                {"id": SUBSCRIPTION, "tenantId": TENANT, "environmentName": "AzureCloud", "state": "Enabled"},
                {"type": "SystemAssigned, UserAssigned", "userAssignedIdentities": {path: {"clientId": client, "principalId": PRINCIPAL}}},
                {"id": path, "clientId": client, "principalId": PRINCIPAL},
                {"id": queue, "status": "Active"},
            ]
            calls = []
            def read(command):
                calls.append(command)
                return good[len(calls)-1]
            self.assertEqual(client, workload_binding(stage, env, row, read))
            self.assertEqual(4, len(calls))
            self.assertTrue(all("show" in x for x in calls))
            self.assertEqual(["account", "show", "--query", "{id:id,tenantId:tenantId,environmentName:environmentName,state:state}"], calls[0])
            self.assertTrue(all(SUBSCRIPTION in x for x in calls[1:]))
            self.assertEqual(["servicebus", "queue", "show", "--resource-group", f"rg-niobium-notify-{stage}",
                              "--namespace-name", f"niobiumnotify-sb-{stage}", "--name", "notifycommand",
                              "--subscription", SUBSCRIPTION, "--query", "{id:id,status:status}"], calls[3])

            invalid = [
                (0, {**good[0], "id": TENANT}, "account-match"),
                (0, {**good[0], "tenantId": SUBSCRIPTION}, "account-match"),
                (0, {**good[0], "environmentName": "AzureUSGovernment"}, "account-match"),
                (0, {**good[0], "state": "Disabled"}, "account-match"),
                (0, {**good[0], "state": True}, "account-match"),
                (0, {"id": SUBSCRIPTION, "tenantId": TENANT}, "account-match"),
                (1, {**good[1], "type": "UserAssigned"}, "attachment-type"),
                (1, {**good[1], "type": "SystemAssigned"}, "attachment-type"),
                (1, {**good[1], "type": "None"}, "attachment-type"),
                (1, {**good[1], "type": None}, "attachment-type"),
                (1, {**good[1], "userAssignedIdentities": {}}, "attachment-count"),
                (1, {**good[1], "userAssignedIdentities": {**good[1]["userAssignedIdentities"],
                    path+"-extra": {"clientId": client, "principalId": PRINCIPAL}}}, "attachment-count"),
                (1, {**good[1], "userAssignedIdentities": {path+"-wrong": {"clientId": client, "principalId": PRINCIPAL}}}, "attachment-coordinate"),
                (1, {**good[1], "userAssignedIdentities": {path: {"clientId": "invalid", "principalId": PRINCIPAL}}}, "attachment-client"),
                (1, {**good[1], "userAssignedIdentities": {path: {"clientId": client, "principalId": "invalid"}}}, "attachment-principal"),
                (2, {"id": path, "clientId": PRINCIPAL, "principalId": client}, "identity-match"),
                (3, None, "queue-match"),
                (3, {"id": queue}, "queue-match"),
                (3, good[3] | {"status": "SendDisabled"}, "queue-match"),
                (3, good[3] | {"id": queue + "-other"}, "queue-match"),
                (3, good[3] | {"id": queue.replace(SUBSCRIPTION, TENANT)}, "queue-match"),
                (3, good[3] | {"id": queue.replace("-" + stage, "-other")}, "queue-match"),
            ]
            for index, replacement, category in invalid:
                with self.subTest(stage=stage, index=index, replacement=replacement):
                    responses = iter([replacement if i == index else value for i, value in enumerate(good)])
                    refused = []
                    def invalid_read(command):
                        refused.append(command)
                        return next(responses)
                    with self.assertRaises(ProjectionFailure) as error:
                        workload_binding(stage, env, row, invalid_read)
                    self.assertEqual(category, error.exception.category)
                    self.assertEqual(index + 1, len(refused))

    def test_projection_diagnostics_identify_fixed_stage_without_rendering_inputs(self):
        env = self.environment("test")
        for replacement, expected in (
            ({"AZURE_ENV_NAME": "invented-other"}, "deployment-stage"),
            ({"AZURE_RESOURCE_GROUP": "invented-other"}, "deployment-group"),
            ({"APP_SHORT_NAME": "invented-other"}, "deployment-prefix"),
            ({"CUSTOM_DOMAIN_NAME": "invented-other"}, "deployment-domain"),
        ):
            with self.subTest(expected=expected), self.assertRaises(ProjectionFailure) as error:
                deployment_plan("test", env | replacement, self.policy)
            self.assertEqual(expected, error.exception.category)
            self.assertNotIn("invented-other", str(error.exception))
        row = self.policy["test"]
        for key, expected in (("AZURE_SUBSCRIPTION_ID", "subscription-input"),
                              ("AZURE_TENANT_ID", "tenant-input")):
            calls = []
            with self.subTest(expected=expected), self.assertRaises(ProjectionFailure) as error:
                workload_binding("test", env | {key: "invented-other"}, row, lambda cmd: calls.append(cmd))
            self.assertEqual(expected, error.exception.category)
            self.assertFalse(calls)
        def failure(_):
            raise BoundaryError("invented-untrusted-provider-output")
        with self.assertRaises(ProjectionFailure) as error:
            workload_binding("test", env, row, failure)
        self.assertEqual("account-read", str(error.exception))
        self.assertNotIn("invented-untrusted-provider-output", str(error.exception))

    def test_predeploy_rejects_mismatched_effective_workload(self):
        from check_identity_environment import NOTIFICATION_MISMATCH
        def refused(*args):
            raise BoundaryError(NOTIFICATION_MISMATCH)
        with self.assertRaises(ProjectionFailure) as error:
            verify("test", self.environment("test"), self.policy, lambda *args: TEST_CLIENT, refused)
        self.assertEqual("deployment-notification", error.exception.category)

    def test_real_package_source_has_no_descriptor_copy_and_retains_native_hooks(self):
        source = ROOT / "src" / "Niobium.Identity.API.Server" / "Niobium.Identity.API.Server.csproj"
        root = ET.parse(source).getroot()
        item = root.find("./ItemGroup/None[@Update='identity-email-delivery.generated.json']")
        self.assertIsNone(item)
        # Deployment verifies the selected ZIP. Local publish needs only the SDK.
        self.assertIsNone(root.find(".//Exec"))
        self.assertIsNone(root.find("./Target[@AfterTargets='Publish']"))
        self.assertNotIn("AZURE_ENV_NAME", source.read_text())
        hooks = (ROOT / "azure.yaml").read_text()
        self.assertNotIn("project_email_delivery.py", hooks)
        self.assertIn("python3 scripts/verify_delivery_binding.py", hooks)
        infrastructure = (ROOT / "infra" / "function-app.bicep").read_text()
        self.assertIn("managedIdentities: {\n      systemAssigned: true\n      userAssignedResourceIds: [sharedManagedIdentity.outputs.resourceId]\n    }", infrastructure)
        workflow = (ROOT / ".github" / "workflows" / "azure-deploy.yml").read_text()
        self.assertIn("AZURE_ENV_NAME: 'test'", workflow)
        self.assertIn("AZURE_ENV_NAME: 'prod'", workflow)
        self.assertIn("-- infra/ .github/workflows/azure-deploy.yml", workflow)


if __name__ == "__main__":
    unittest.main()
