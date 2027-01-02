import json
import unittest
from pathlib import Path
from unittest.mock import Mock
from uuid import uuid4

from check_identity_environment import BoundaryError, POLICY
import check_notification_sender as sender


class NotificationSenderTests(unittest.TestCase):
    policy = json.loads(POLICY.read_text())

    def setUp(self):
        self.subscription = str(uuid4())
        self.principal = str(uuid4())
        self.queue = (f"/subscriptions/{self.subscription}/resourceGroups/fixture-only/providers/"
                      "Microsoft.ServiceBus/namespaces/niobiumnotify-sb-test/queues/notifycommand")
        self.grant = dict(scope=self.queue, principal=self.principal, condition=None,
                          role=f"/subscriptions/{self.subscription}/providers/Microsoft.Authorization/"
                               "roleDefinitions/69a216fc-b8fb-44d8-bc22-1f3c2cd27a39")
        self.grants = [self.grant]

    def test_verify_uses_attached_workload_in_the_matching_tier(self):
        for stage, row in self.policy.items():
            client = str(uuid4())
            identity = (f"/subscriptions/{self.subscription}/resourceGroups/{row['resourceGroup']}/providers/"
                        f"Microsoft.ManagedIdentity/userAssignedIdentities/niobiumidentity-id-{stage}")
            queue = (f"/subscriptions/{self.subscription}/resourceGroups/rg-niobium-notify-{stage}/providers/"
                     f"Microsoft.ServiceBus/namespaces/niobiumnotify-sb-{stage}/queues/notifycommand")
            workload = {"clientId": client, "principalId": self.principal}
            data = [self.subscription, {"type": "SystemAssigned, UserAssigned",
                    "userAssignedIdentities": {identity: workload}}, workload | {"id": identity},
                    {"id": queue, "status": "Active"}, [self.grant | {"scope": queue}]]
            read = Mock(side_effect=data)
            sender.check(stage, read)
            account, attached, user, bus, role = [c.args[0] for c in read.call_args_list]
            self.assertEqual(["account", "show", "--query", "id"], account)
            self.assertIn(row["functionApp"], attached)
            self.assertIn("niobiumidentity-id-" + stage, user)
            self.assertIn(f"rg-niobium-notify-{stage}", bus)
            self.assertIn(queue, role)
            self.assertIn(self.principal, role)
            self.assertNotIn(client, role)
            for command in (attached, user, bus, role):
                self.assertIn(self.subscription, command)
            for i, change in [(1, {"userAssignedIdentities": {identity + "-other": workload}}),
                              (2, {"principalId": client}), (3, {"status": "SendDisabled"})]:
                invalid = data.copy()
                invalid[i] = data[i] | change
                with self.assertRaises(BoundaryError):
                    sender.check(stage, Mock(side_effect=invalid))

    def read(self, args):
        self.assertEqual(["role", "assignment", "list"], args[:3])
        self.assertEqual(self.queue, args[args.index("--scope") + 1])
        self.assertEqual(self.subscription, args[args.index("--subscription") + 1])
        self.assertEqual(self.principal, args[args.index("--assignee-object-id") + 1])
        self.assertNotIn("--include-inherited", args)
        return self.grants

    def test_rechecks_the_exact_assignment_after_propagation(self):
        self.grants = []
        pause = Mock(side_effect=lambda seconds: self.grants.append(self.grant))
        sender.verify(self.subscription, self.queue, self.principal, self.read, pause)
        pause.assert_called_once_with(15)

    def test_another_identity_or_a_broader_grant_cannot_pass(self):
        for change in (dict(scope=self.queue.split("/queues")[0]), dict(scope=self.queue + "-other"),
                       dict(principal=str(uuid4())), dict(role=str(uuid4())), dict(condition="restricted"),
                       dict(role=self.grant["role"].replace(self.subscription, str(uuid4())))):
            self.grants = [self.grant | change]
            with self.subTest(field=list(change)), self.assertRaises(BoundaryError):
                sender.verify(self.subscription, self.queue, self.principal, self.read, Mock())
        for malformed in ([{}], None, [None], [{k: v for k, v in self.grant.items() if k != "condition"}]):
            with self.assertRaises(BoundaryError):
                sender.verify(self.subscription, self.queue, self.principal, Mock(return_value=malformed), Mock())

    def test_both_tiers_grant_send_only_to_the_matching_workload(self):
        root = Path(__file__).resolve().parents[1]
        main = (root / "infra/main.bicep").read_text()
        self.assertIn("contains(['test', 'prod'], environmentName)", main)
        self.assertIn("appShortName == 'niobiumidentity' && toLower(resourceGroup().name) == 'rg-niobium-identity-${environmentName}'", main)
        module = main.split("'notification-sender.bicep' = if (identityMatches)", 1)[1].split("\n}", 1)[0]
        self.assertIn("scope: resourceGroup('rg-niobium-notify-${environmentName}')", module)
        self.assertIn("environmentName: environmentName", module)
        self.assertIn("principalId: app.outputs.managedIdentityPrincipalId", module)
        grant = (root / "infra/notification-sender.bicep").read_text()
        self.assertEqual(1, grant.count("Microsoft.Authorization/roleAssignments@"))
        for fragment in ("@allowed(['test', 'prod'])", "name: 'niobiumnotify-sb-${environmentName}'",
                         "name: 'notifycommand'", sender.SENDER, "scope: queue",
                         "guid(queue.id, principalId, senderRole)", "principalType: 'ServicePrincipal'"):
            self.assertIn(fragment, grant)
        app = (root / "infra/function-app.bicep").read_text()
        self.assertIn("output managedIdentityPrincipalId string = sharedManagedIdentity.outputs.principalId", app)
        # The existing stage guard stages both ordinary settings while the
        # queue-scoped role and its principal/scope stay unchanged.
        self.assertIn("notificationNamespace: identityMatches ? 'niobiumnotify-sb-${environmentName}.servicebus.windows.net' : ''", main)
        self.assertIn("empty(notificationNamespace) ? {} : {", app)
        self.assertIn("NotificationQueueOptions__FullyQualifiedNamespace: notificationNamespace", app)
        self.assertIn("AzureWebJobsServiceBus__clientId: sharedManagedIdentity.outputs.clientId", app)
        jobs = (root / ".github/workflows/azure-deploy.yml").read_text().split("\n  prod:")
        for stage, job in zip(("test", "prod"), jobs, strict=True):
            check = f"python3 scripts/check_notification_sender.py {stage}"
            if stage == "test":
                self.assertLess(job.index("python3 scripts/identity_selected_package.py complete"), job.index(check))
                self.assertLess(job.index("python3 scripts/email_registration.py --check-test-route"), job.index(check))
                self.assertLess(job.index(check), job.index("python3 scripts/identity_selected_package.py export-deployment-receipt"))
            else:
                self.assertIn("run: " + check, job)
                self.assertNotIn("export-deployment-receipt", job)
            self.assertEqual(1, job.count("scripts/check_notification_sender.py"))
            self.assertLess(job.index("- name: Publish"), job.index(check))
            self.assertNotIn("APPSETTING_NOTIFICATIONQUEUEOPTIONS", job)
            self.assertNotIn("APPSETTING_KV_NOTIFICATIONQUEUEOPTIONS", job)
            self.assertNotIn("APPSETTING_AZUREWEBJOBSSERVICEBUS", job)
            self.assertNotIn("APPSETTING_KV_AZUREWEBJOBSSERVICEBUS", job)
