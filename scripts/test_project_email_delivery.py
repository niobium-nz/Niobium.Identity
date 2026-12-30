import json
import os
import stat
import tempfile
import unittest
from pathlib import Path
import xml.etree.ElementTree as ET

from check_identity_environment import BoundaryError
from project_email_delivery import DESCRIPTORS, POLICY, ROOT, OUTPUT, DESCRIPTOR_MODE, deployment_plan, project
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

    def test_both_existing_tiers_project_exact_tracked_descriptor(self):
        with tempfile.TemporaryDirectory() as path:
            output = Path(path) / OUTPUT.name
            for stage in ("test", "prod", "test"):
                env = self.environment(stage)
                client = TEST_CLIENT if stage == "test" else PROD_CLIENT
                project(stage, env, self.policy, DESCRIPTORS, output, client)
                expected = json.loads((DESCRIPTORS / (stage + ".json")).read_bytes())
                self.assertEqual(json.loads(output.read_bytes()), {**expected, "workloadClientId": client})
                project(stage, env, self.policy, DESCRIPTORS, output, client, verify=True)

    @unittest.skipUnless(os.name == "posix", "Unix worker file permissions")
    def test_nonsecret_projection_is_worker_readable_under_private_umask(self):
        with tempfile.TemporaryDirectory() as scratch:
            directory = Path(scratch)
            output = directory / OUTPUT.name
            unrelated = directory / "unrelated-private-fixture"
            previous = os.umask(0o077)
            try:
                unrelated.write_bytes(b"invented private fixture")
                env = self.environment("test")
                project("test", env, self.policy, DESCRIPTORS, output, TEST_CLIENT)
            finally:
                os.umask(previous)
            self.assertEqual(0o644, DESCRIPTOR_MODE)
            self.assertEqual(DESCRIPTOR_MODE, stat.S_IMODE(output.stat().st_mode))
            self.assertEqual(0o600, stat.S_IMODE(unrelated.stat().st_mode))
            original = output.read_bytes()
            for wrong in (0o600, 0o640, 0o666):
                output.chmod(wrong)
                with self.assertRaises(BoundaryError):
                    project("test", env, self.policy, DESCRIPTORS, output, TEST_CLIENT, verify=True)
                self.assertEqual(wrong, stat.S_IMODE(output.stat().st_mode))
                self.assertEqual(original, output.read_bytes())
            output.chmod(DESCRIPTOR_MODE)
            project("test", env, self.policy, DESCRIPTORS, output, TEST_CLIENT, verify=True)

    def test_wrong_or_missing_stage_and_resource_refuse(self):
        with tempfile.TemporaryDirectory() as path:
            output = Path(path) / OUTPUT.name
            for stage, env in (
                (None, {}),
                ("dev", {}),
                ("test", self.environment("prod")),
                ("prod", {**self.environment("prod"), "CUSTOM_DOMAIN_NAME": self.policy["test"]["publicHost"]}),
            ):
                with self.assertRaises(BoundaryError):
                    project(stage, env, self.policy, DESCRIPTORS, output, TEST_CLIENT)
                self.assertFalse(output.exists())

    def test_modified_or_duplicate_descriptor_refuses_without_projecting(self):
        with tempfile.TemporaryDirectory() as path:
            directory = Path(path)
            descriptor = directory / "prod.json"
            output = directory / OUTPUT.name
            for body in (
                b'{"stage":"prod","mode":"operator-assisted","namespace":null}',
                b'{"stage":"prod","mode":"check-mailbox","namespace":"other.invalid"}',
                b'{"stage":"prod","stage":"prod","mode":"check-mailbox","namespace":"niobiumnotify-sb-prod.servicebus.windows.net"}',
                b'{"stage":"prod","mode":"check-mailbox","namespace":"niobiumnotify-sb-prod.servicebus.windows.net","unexpected":true}',
            ):
                descriptor.write_bytes(body)
                with self.assertRaises(BoundaryError):
                    project("prod", self.environment("prod"), self.policy, directory, output, PROD_CLIENT)
                self.assertFalse(output.exists())

    def test_predeploy_verification_never_rewrites_missing_stale_or_different_output(self):
        with tempfile.TemporaryDirectory() as path:
            output = Path(path) / OUTPUT.name
            with self.assertRaises(BoundaryError):
                project("test", self.environment("test"), self.policy, DESCRIPTORS, output, TEST_CLIENT, verify=True)
            project("prod", self.environment("prod"), self.policy, DESCRIPTORS, output, PROD_CLIENT)
            old = output.read_bytes()
            with self.assertRaises(BoundaryError):
                project("test", self.environment("test"), self.policy, DESCRIPTORS, output, TEST_CLIENT, verify=True)
            self.assertEqual(output.read_bytes(), old)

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

    def test_predeploy_rejects_a_changed_workload_without_touching_projection(self):
        with tempfile.TemporaryDirectory() as path:
            output = Path(path) / OUTPUT.name
            env = self.environment("test")
            project("test", env, self.policy, DESCRIPTORS, output, TEST_CLIENT)
            old = output.read_bytes()
            with self.assertRaises(BoundaryError):
                project("test", env, self.policy, DESCRIPTORS, output, PROD_CLIENT, verify=True)
            self.assertEqual(old, output.read_bytes())

    def test_real_package_source_declares_exact_projection_copy_and_native_hooks(self):
        source = ROOT / "src" / "Niobium.Identity.API.Server" / "Niobium.Identity.API.Server.csproj"
        root = ET.parse(source).getroot()
        item = root.find("./ItemGroup/None[@Update='identity-email-delivery.generated.json']")
        self.assertIsNotNone(item)
        self.assertEqual(item.findtext("TargetPath"), "identity-email-delivery.json")
        self.assertEqual(item.findtext("CopyToPublishDirectory"), "Always")
        # Deployment verifies the selected ZIP. Local publish needs only the SDK.
        self.assertIsNone(root.find(".//Exec"))
        self.assertIsNone(root.find("./Target[@AfterTargets='Publish']"))
        self.assertNotIn("AZURE_ENV_NAME", source.read_text())
        hooks = (ROOT / "azure.yaml").read_text()
        self.assertIn("python3 ../../scripts/project_email_delivery.py", hooks)
        self.assertIn("python3 scripts/project_email_delivery.py --verify", hooks)
        infrastructure = (ROOT / "infra" / "function-app.bicep").read_text()
        self.assertIn("managedIdentities: {\n      systemAssigned: true\n      userAssignedResourceIds: [sharedManagedIdentity.outputs.resourceId]\n    }", infrastructure)
        workflow = (ROOT / ".github" / "workflows" / "azure-deploy.yml").read_text()
        self.assertIn("AZURE_ENV_NAME: 'test'", workflow)
        self.assertIn("AZURE_ENV_NAME: 'prod'", workflow)
        self.assertIn("-- infra/ .github/workflows/azure-deploy.yml", workflow)


if __name__ == "__main__":
    unittest.main()
