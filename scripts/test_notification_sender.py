import unittest
from pathlib import Path
from unittest.mock import Mock
from uuid import uuid4

from check_identity_environment import BoundaryError
import check_notification_sender as sender


class NotificationSenderTests(unittest.TestCase):
    def setUp(self):
        self.subscription = str(uuid4())
        self.principal = str(uuid4())
        root = f"/subscriptions/{self.subscription}/resourceGroups/"
        self.identity = (root + "rg-niobium-identity-prod/providers/Microsoft.ManagedIdentity/"
                         "userAssignedIdentities/niobiumidentity-id-prod")
        self.queue = (root + "rg-niobium-notify-prod/providers/Microsoft.ServiceBus/"
                      "namespaces/niobiumnotify-sb-prod/queues/notifycommand")
        self.grant = dict(scope=self.queue, principal=self.principal, condition=None,
                          role=f"/subscriptions/{self.subscription}/providers/Microsoft.Authorization/"
                               "roleDefinitions/69a216fc-b8fb-44d8-bc22-1f3c2cd27a39")
        self.attached = {self.identity.lower(): {"clientId": str(uuid4()), "principalId": self.principal}}
        self.grants = [self.grant]

    def read(self, args):
        if args[:2] == ["account", "show"]:
            return self.subscription
        if args[:3] == ["functionapp", "identity", "show"]:
            self.assertIn("rg-niobium-identity-prod", args)
            self.assertIn("niobiumidentity-func-prod", args)
            return self.attached
        self.assertEqual(["role", "assignment", "list"], args[:3])
        self.assertEqual(self.queue, args[args.index("--scope") + 1])
        self.assertEqual(self.principal, args[args.index("--assignee-object-id") + 1])
        self.assertNotIn("--include-inherited", args)
        return self.grants

    def test_rechecks_the_exact_assignment_after_propagation(self):
        self.grants = []
        pause = Mock(side_effect=lambda seconds: self.grants.append(self.grant))
        sender.verify(self.read, pause)
        pause.assert_called_once_with(15)

    def test_another_identity_or_a_broader_grant_cannot_pass(self):
        for change in (dict(scope=self.queue.split("/queues")[0]), dict(scope=self.queue + "-other"),
                       dict(principal=str(uuid4())), dict(role=str(uuid4())), dict(condition="restricted")):
            self.grants = [self.grant | change]
            with self.subTest(field=list(change)), self.assertRaises(BoundaryError):
                sender.verify(self.read, Mock())
        self.attached = {self.identity.replace("-prod", "-test"): {"principalId": self.principal}}
        with self.assertRaises(BoundaryError):
            sender.verify(self.read, Mock())

    def test_production_only_deployment_uses_the_function_principal(self):
        root = Path(__file__).resolve().parents[1]
        main = (root / "infra/main.bicep").read_text()
        self.assertIn("var productionIdentity = environmentName == 'prod' && appShortName == 'niobiumidentity'"
                      " && toLower(resourceGroup().name) == 'rg-niobium-identity-prod'", main)
        module = main.split("'notification-sender.bicep' = if (productionIdentity)", 1)[1].split("\n}", 1)[0]
        self.assertIn("scope: resourceGroup('rg-niobium-notify-prod')", module)
        self.assertIn("principalId: app.outputs.managedIdentityPrincipalId", module)
        grant = (root / "infra/notification-sender.bicep").read_text()
        self.assertEqual(1, grant.count("Microsoft.Authorization/roleAssignments@"))
        for fragment in ("name: 'niobiumnotify-sb-prod'", "name: 'notifycommand'", sender.SENDER,
                         "scope: queue", "guid(queue.id, principalId, senderRole)", "principalType: 'ServicePrincipal'"):
            self.assertIn(fragment, grant)
        test, prod = (root / ".github/workflows/azure-deploy.yml").read_text().split("\n  prod:")
        self.assertNotIn("check_notification_sender.py", test)
        self.assertLess(prod.index("run: *publish"), prod.index("run: python3 scripts/check_notification_sender.py"))
