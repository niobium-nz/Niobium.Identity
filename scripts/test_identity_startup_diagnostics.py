"""Fictional metadata/aggregate fixtures; no Azure calls."""
import contextlib
import io
import json
import subprocess
import sys
import unittest
from unittest.mock import Mock

from check_identity_environment import BoundaryError, POLICY
from email_registration import TestRouteFailure, check_test_route_with_startup
import identity_startup_diagnostics as diagnostics


SUBSCRIPTION = "10000000-1111-4444-8888-000000000001"
TENANT = "20000000-1111-4444-8888-000000000001"


def response(rows):
    return {"tables": [{"columns": [
        {"name": "Category", "type": "string"},
        {"name": "Events", "type": "long"}], "rows": rows}]}


class StartupDiagnosticTests(unittest.TestCase):
    def setUp(self):
        row = json.loads(POLICY.read_text())["test"]
        self.env = {"GITHUB_ACTIONS": "true", "GITHUB_EVENT_NAME": "pull_request",
            "GITHUB_RUN_ID": "123", "AZURE_ENV_NAME": "test",
            "AZURE_RESOURCE_GROUP": row["resourceGroup"], "CUSTOM_DOMAIN_NAME": row["publicHost"],
            "AZURE_SUBSCRIPTION_ID": SUBSCRIPTION, "AZURE_TENANT_ID": TENANT}
        self.account = {"id": SUBSCRIPTION, "tenantId": TENANT, "environmentName": "AzureCloud", "state": "Enabled"}

    def test_exact_native_test_resource_and_closed_aggregate(self):
        read = Mock(side_effect=[self.account, response([["descriptor-permission", 2], ["table-configuration", 1]])])
        self.assertEqual({"descriptor-permission": 2, "table-configuration": 1}, diagnostics.startup_aggregate(self.env, read))
        commands = [call.args[0] for call in read.call_args_list]
        self.assertEqual(["account", "show", "--query", "{id:id,tenantId:tenantId,environmentName:environmentName,state:state}"], commands[0])
        self.assertEqual(["rest", "--method", "post"], commands[1][:3])
        resource = f"/subscriptions/{SUBSCRIPTION}/resourceGroups/rg-niobium-identity-test/providers/Microsoft.Insights/components/niobiumidentity-appi-test"
        self.assertEqual("https://api.loganalytics.azure.com/v1" + resource + "/query", commands[1][4])
        self.assertEqual("https://api.loganalytics.io", commands[1][6])
        body = json.loads(commands[1][8])
        self.assertEqual({"query", "timespan"}, set(body))
        self.assertEqual("PT15M", body["timespan"])
        self.assertIn('Text contains "identity-email-delivery.json" and Text contains "UnauthorizedAccessException", "descriptor-permission"', body["query"])
        self.assertIn("| where timestamp >= ago(15m)", body["query"])
        self.assertIn("column_ifexists('details','')", body["query"])
        self.assertTrue(body["query"].endswith("| project Category, Events"))
        self.assertTrue(body["query"].startswith("union traces, exceptions\n"))
        self.assertNotIn("app(", body["query"])
        self.assertNotIn("workspace(", body["query"])

    def test_no_local_prod_or_mismatched_account_query(self):
        for addition in ({"GITHUB_ACTIONS": "false"}, {"GITHUB_RUN_ID": "0"}, {"GITHUB_EVENT_NAME": "other"}):
            read = Mock()
            self.assertIsNone(diagnostics.startup_aggregate(self.env | addition, read))
            read.assert_not_called()
        for addition in ({"AZURE_ENV_NAME": "prod"}, {"CUSTOM_DOMAIN_NAME": "api.identity.niobium.co.nz"}):
            read = Mock()
            with self.assertRaises(BoundaryError):
                diagnostics.startup_aggregate(self.env | addition, read)
            read.assert_not_called()
        for account in ({**self.account, "id": TENANT}, {**self.account, "state": "Disabled"},
                        {**self.account, "environmentName": "another"}):
            read = Mock(return_value=account)
            with self.assertRaises(BoundaryError):
                diagnostics.startup_aggregate(self.env, read)
            read.assert_called_once()

    def test_no_raw_provider_output_or_partial_aggregate(self):
        for result in (response([["untrusted-invented-text", 1]]), response([["descriptor", True]]), response([["descriptor", 2**63]]),
                       response([["descriptor", 1], ["descriptor", 2]]), {"error": "invented-untrusted-text", **response([])}):
            read = Mock(side_effect=[self.account, result])
            output = io.StringIO()
            with contextlib.redirect_stdout(output):
                diagnostics.report_startup_aggregate(self.env, read)
            self.assertEqual("Identity TEST startup aggregate unavailable; no permission or data changes attempted.\n",
                             output.getvalue())
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            diagnostics.report_startup_aggregate(self.env, Mock(side_effect=[self.account, response([])]))
        self.assertIn("not readiness proof", output.getvalue())

    def test_streamed_limit_deadline_and_stderr_discard_reap_only_owned_child(self):
        children = []
        def execute(text, timeout=1, maximum=64):
            def launch(command, **kwargs):
                self.assertEqual("az", command[0])
                self.assertEqual(subprocess.DEVNULL, kwargs["stderr"])
                proc = subprocess.Popen([sys.executable, "-B", "-c", text], env={}, **kwargs)
                children.append(proc)
                return proc
            return diagnostics.read_json(["account", "show"], launch=launch, timeout=timeout, maximum=maximum)
        self.assertEqual({"ok": True}, execute("import sys; sys.stderr.write('invented'*10000); print('{\"ok\":true}')"))
        with self.assertRaises(BoundaryError):
            execute("print('x'*100000, flush=True)")
        with self.assertRaises(BoundaryError):
            execute("import time; time.sleep(2)", timeout=0.1)
        self.assertTrue(all(child.poll() is not None for child in children))

    def test_diagnostic_cannot_replace_original_route_failure(self):
        for status in (0, 202, 302, 400, 404, 429, 500, 502, 503, 504):
            failure = TestRouteFailure(status, 400, False)
            check = Mock(side_effect=failure)
            report = Mock()
            index = Mock()
            prefix = Mock()
            trigger = Mock()
            same_site = Mock()
            with self.assertRaises(TestRouteFailure) as error:
                check_test_route_with_startup(self.env, check, report, index, prefix, trigger, same_site)
            self.assertIs(failure, error.exception)
            self.assertEqual(status in (404, 500, 502, 503, 504), report.called)
            index.assert_called_once_with(self.env)
            prefix.assert_called_once_with(self.env)
            trigger.assert_called_once_with(self.env)
            same_site.assert_called_once_with(self.env)
        report = Mock()
        check_test_route_with_startup(self.env, Mock(), report)
        report.assert_not_called()
        failure = TestRouteFailure(502, 400, False)
        output = io.StringIO()
        with contextlib.redirect_stdout(output), self.assertRaises(TestRouteFailure) as error:
            check_test_route_with_startup(self.env, Mock(side_effect=failure),
                Mock(side_effect=RecursionError("invented-private-diagnostic")),
                Mock(side_effect=RuntimeError("invented-private-index")), Mock(), Mock(), Mock())
        self.assertIs(failure, error.exception)
        self.assertEqual("Identity TEST startup aggregate unavailable.\n", output.getvalue())

    def test_exact_current_test_function_index_is_projected_as_closed_category(self):
        for names, expected in (([], "empty"), (["AnotherFunction"], "email-trigger-absent"),
                                (["niobiumidentity-func-test/EmailChallenges"], "email-trigger-present"),
                                (["EmailChallenges"], "email-trigger-present")):
            read = Mock(side_effect=[self.account, names])
            self.assertEqual(expected, diagnostics.test_function_index(self.env, read))
            command = read.call_args_list[1].args[0]
            self.assertEqual(["functionapp", "function", "list", "--resource-group", "rg-niobium-identity-test",
                "--name", "niobiumidentity-func-test", "--subscription", SUBSCRIPTION, "--query", "[].name"], command)
        for names in ({"private": "invented"}, [None], ["EmailChallenges", "emailchallenges"]):
            with self.assertRaises(BoundaryError):
                diagnostics.test_function_index(self.env, Mock(side_effect=[self.account, names]))
        read = Mock()
        self.assertIsNone(diagnostics.test_function_index(self.env | {"GITHUB_ACTIONS": "false"}, read))
        read.assert_not_called()
        with self.assertRaises(BoundaryError):
            diagnostics.test_function_index(self.env | {"AZURE_ENV_NAME": "prod"}, read)
        read.assert_not_called()

    def test_exact_indexed_trigger_metadata_closed_categories(self):
        challenge = {"name": "niobiumidentity-func-test/EmailChallenges", "disabled": False,
            "bindings": [{"type": "httpTrigger", "route": "applications/{application:guid}/email-challenges",
                          "methods": ["POST"], "authLevel": "anonymous"}, {"type": "http"}]}
        read = Mock(side_effect=[self.account, challenge])
        self.assertEqual(("expected", "post-only", "anonymous", "enabled"), diagnostics.test_indexed_challenge_route(self.env, read))
        self.assertEqual(["functionapp", "function", "show", "--resource-group", "rg-niobium-identity-test",
            "--name", "niobiumidentity-func-test", "--function-name", "EmailChallenges", "--subscription", SUBSCRIPTION,
            "--query", "{name:name,disabled:isDisabled,bindings:config.bindings[].{type:type,route:route,methods:methods,authLevel:authLevel}}"], read.call_args_list[1].args[0])
        different = {**challenge, "disabled": True, "bindings": [{"type": "httpTrigger", "route": "invented",
                            "methods": ["get"], "authLevel": "function"}]}
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            diagnostics.report_test_indexed_challenge_route(self.env, Mock(side_effect=[self.account, different]))
        self.assertEqual("Identity TEST indexed challenge metadata: route=different, methods=different, auth=different, disablement=disabled (not readiness proof).\n", out.getvalue())
        for bad in ({**challenge, "name": "another"}, {**challenge, "bindings": []}, {**challenge, "bindings": None}):
            with self.assertRaises(BoundaryError):
                diagnostics.test_indexed_challenge_route(self.env, Mock(side_effect=[self.account, bad]))
        read = Mock()
        with self.assertRaises(BoundaryError):
            diagnostics.test_indexed_challenge_route(self.env | {"AZURE_ENV_NAME": "prod"}, read)
        read.assert_not_called()

    def test_default_hostname_readback_exact_same_site_only(self):
        site = "niobiumidentity-func-test"
        for host in (site + ".azurewebsites.net", site + "-abc123.westus2-01.azurewebsites.net"):
            read = Mock(side_effect=[self.account, {"name": site, "defaultHostName": host}])
            self.assertEqual(host, diagnostics.test_default_hostname(self.env, read))
            self.assertEqual(["functionapp", "show", "--resource-group", "rg-niobium-identity-test", "--name", site,
                "--subscription", SUBSCRIPTION, "--query", "{name:name,defaultHostName:defaultHostName}"], read.call_args_list[1].args[0])
        for host in ("https://" + site + ".azurewebsites.net", site + ".azurewebsites.net:443", "niobiumidentity-func-prod.azurewebsites.net",
                     site + ".azurewebsites.net.other.invalid", site + "-abc.other.azurewebsites.net", "test.api.identity.niobium.co.nz"):
            with self.assertRaises(BoundaryError):
                diagnostics.test_default_hostname(self.env, Mock(side_effect=[self.account, {"name": site, "defaultHostName": host}]))
        with self.assertRaises(BoundaryError):
            diagnostics.test_default_hostname(self.env, Mock(side_effect=[self.account,
                {"name": "other", "defaultHostName": site + ".azurewebsites.net"}]))
        read = Mock()
        self.assertIsNone(diagnostics.test_default_hostname(self.env | {"GITHUB_ACTIONS": "false"}, read))
        read.assert_not_called()
