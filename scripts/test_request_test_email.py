"""Exercise the single-send TEST check offline with invented inputs and no network."""
import contextlib
import io
import json
import os
import tempfile
from pathlib import Path
import unittest
from unittest.mock import MagicMock, patch

from test_identity_handoff_receipt import SOURCE, archive, native
from identity_handoff_receipt import verify_deployment_receipt, HandoffObservation
from identity_release_receipt import HEADER
import uuid

import request_test_email as delivery


class TestDeliveryRequest(unittest.TestCase):
    def setUp(self):
        self.app = str(uuid.uuid4())
        self.recipient = "synthetic+test@example.org"
        raw=archive()
        self.selected=verify_deployment_receipt(native(raw), raw)
        self.mark=self.selected.release_marker
        self.env = dict(GITHUB_EVENT_NAME="workflow_dispatch", GITHUB_REF="refs/heads/main", GITHUB_RUN_ATTEMPT="1",
                        GITHUB_REF_PROTECTED="true", GITHUB_SERVER_URL="https://github.com", GITHUB_API_URL="https://api.github.com", GITHUB_WORKFLOW_SHA=SOURCE, GITHUB_SHA=SOURCE,
                        GITHUB_WORKFLOW_REF="niobium-nz/Niobium.Identity/.github/workflows/request-test-email.yml@refs/heads/main",
                        GITHUB_RUN_ID="999", TEST_DEPLOYMENT_RUN="123",
                        GITHUB_REPOSITORY="niobium-nz/Niobium.Identity", AZURE_ENV_NAME="test",
                        AZURE_RESOURCE_GROUP="rg-niobium-identity-test", CUSTOM_DOMAIN_NAME="test.api.identity.niobium.co.nz",
                        TEST_IDENTITY_APP_ID=self.app, TEST_NOTIFICATION_RECIPIENT=self.recipient)
        connection = patch.object(delivery.http.client, "HTTPSConnection")
        self.factory = connection.start()
        self.addCleanup(connection.stop)
        self.conn = MagicMock()
        self.ready_conn = MagicMock()
        self.ready_response=MagicMock(status=400)
        self.ready_response.getheader.side_effect={"Cache-Control":"no-store",HEADER:self.mark}.get
        self.ready_response.getheaders.return_value=[(HEADER,self.mark)]
        self.ready_conn.getresponse.return_value.__enter__.return_value=self.ready_response
        self.headers = {"Cache-Control": "private, no-store", "Content-Type": "application/json; charset=utf-8", HEADER:self.mark}
        self.prompt = b'{"method":"email"}'

    def respond(self, status=202, body=None, **headers):
        response = MagicMock(status=status)
        values=self.headers | headers
        response.getheader.side_effect = values.get
        response.getheaders.return_value=list(values.items())
        response.read.return_value = self.prompt if body is None else body
        self.conn.getresponse.return_value.__enter__.return_value = response
        return response

    def invoke(self, env=None, success=False):
        output = io.StringIO()
        self.factory.side_effect=[self.ready_conn,self.conn]
        with patch.dict(os.environ, self.env if env is None else env, clear=True), \
                patch.object(delivery,"load_selected",return_value=self.selected), \
                patch.object(delivery,"write_handoff") as write, \
                contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
            if success:
                delivery.main()
                self.assertIn("request accepted", output.getvalue())
                write.assert_called_once()
            else:
                with self.assertRaises(SystemExit) as stopped:
                    delivery.main()
                self.assertIn("request not confirmed", str(stopped.exception))
                output.write(str(stopped.exception))
                write.assert_not_called()
        self.assertIn("Receipt unverified", output.getvalue())
        for private in (self.app, self.recipient, "synthetic-diagnostics", "method"):
            self.assertNotIn(private, output.getvalue())

    def test_one_public_test_request_acceptance_never_claims_delivery(self):
        response = self.respond(**{"Content-Length": str(len(self.prompt))})
        self.invoke(success=True)
        self.assertEqual(2,self.factory.call_count)
        self.factory.assert_called_with("test.api.identity.niobium.co.nz", timeout=10)
        self.ready_conn.request.assert_called_once_with("POST",f"/applications/{uuid.UUID(int=0)}/auth",
                                                        body=b"{}",headers={"Content-Type":"application/json"})
        self.ready_response.read.assert_not_called()
        self.conn.request.assert_called_once()
        request = self.conn.request.call_args
        self.assertEqual(("POST", f"/applications/{self.app}/auth"), request.args)
        self.assertEqual({"Content-Type": "application/json"}, request.kwargs["headers"])
        self.assertEqual({"logins": [{"loginKind": "email", "identity": self.recipient}]},
                         json.loads(request.kwargs["body"]))
        response.read.assert_called_once_with(1025)
        self.conn.close.assert_called_once()

    def test_untrusted_context_or_invalid_fixture_never_connects(self):
        changes = {
            "GITHUB_REPOSITORY": ["elsewhere/Niobium.Identity"], "GITHUB_REF": ["refs/heads/feature/other"],
            "GITHUB_EVENT_NAME": ["pull_request", "push"], "GITHUB_RUN_ATTEMPT": ["2"],
            "GITHUB_REF_PROTECTED": ["false"], "GITHUB_SERVER_URL":["https://elsewhere.invalid"], "GITHUB_API_URL":["https://elsewhere.invalid"], "GITHUB_WORKFLOW_REF":["other"],
            "GITHUB_WORKFLOW_SHA":["c"*40], "GITHUB_SHA":["c"*40],
            "GITHUB_RUN_ID":["123","01"], "TEST_DEPLOYMENT_RUN":["124"],
            "AZURE_ENV_NAME": ["prod"], "AZURE_RESOURCE_GROUP": ["rg-niobium-identity-prod"],
            "CUSTOM_DOMAIN_NAME": ["api.identity.niobium.co.nz", "test.api.identity.niobium.co.nz/other"],
            "TEST_IDENTITY_APP_ID": [str(uuid.UUID(int=0)), self.app + "?query", self.app.replace("-", "")],
            "TEST_NOTIFICATION_RECIPIENT": ["ivc-" + uuid.uuid4().hex + "@test.invalid", "other@TEST.INVALID",
                                            "x@a.invalid.", "x@a.test", "x@a.example", "x@a.localhost",
                                            "xx", "x@ab.co,y@ab.co", "x@ab.co\r\n", "a" * 51 + "@ab.co"],
        }
        for name, invalid in changes.items():
            self.invoke({k: v for k, v in self.env.items() if k != name})
            for value in invalid:
                self.invoke(self.env | {name: value})
        self.factory.assert_not_called()

    def test_no_redirect_no_retry_and_no_provider_diagnostics(self):
        for status in (200, 204, 302, 307, 308, 400, 401, 403, 404, 429, 503):
            self.conn.reset_mock()
            response = self.respond(status, self.recipient.encode(), Location="https://elsewhere.invalid")
            self.invoke()
            self.conn.request.assert_called_once()
            response.read.assert_not_called()
            self.conn.close.assert_called_once()
        for call in (self.conn.request, self.conn.getresponse, self.respond().read):
            self.conn.reset_mock()
            call.side_effect = TimeoutError(self.recipient + " synthetic-diagnostics")
            self.invoke()
            self.conn.request.assert_called_once()
            self.conn.close.assert_called_once()
            call.side_effect = None

    def test_acceptance_requires_one_exact_bounded_prompt_and_no_assertion(self):
        for body in (b"", b"{", b'{"method":"email","method":"email"}', b'{"method":"authenticator"}',
                     b'[["method","email"]]', b'{"method":"email","extra":null}', b'{"method":"email"}' + b" " * 1024,
                     b'{"method":"email"}\xff', self.recipient.encode()):
            self.respond(body=body)
            self.invoke()
        for headers in ({"Authorization": "synthetic-diagnostics"}, {"X-IDT": "synthetic-diagnostics"},
                        {"WWW-Authenticate": "Bearer"}, {"Content-Encoding": "gzip"}, {"Content-Length": "99"},
                        {"Content-Length": str(len(self.prompt)), "Transfer-Encoding": "chunked"},
                        {"Cache-Control": "private"}, {"Content-Type": "text/plain"},
                        {"Content-Type": "application/json; charset=utf-16"}):
            self.respond(**headers)
            self.invoke()

    def test_wrong_or_duplicate_readiness_marker_never_sends_and_changed_response_never_retries(self):
        for values in ([],[(HEADER,"b"*64)],[(HEADER,self.mark),(HEADER.lower(),self.mark)]):
            self.ready_conn.reset_mock();self.conn.reset_mock();self.factory.reset_mock()
            self.ready_response.getheaders.return_value=values
            self.respond()
            self.invoke()
            self.ready_conn.request.assert_called_once()
            self.conn.request.assert_not_called()
            self.assertEqual(1,self.factory.call_count)
        self.ready_response.getheaders.return_value=[(HEADER,self.mark)]
        for values in ([],[(HEADER,"b"*64)],[(HEADER,self.mark),(HEADER.lower(),self.mark)]):
            self.conn.reset_mock();self.factory.reset_mock()
            result=self.respond();result.getheaders.return_value=values
            self.invoke()
            self.conn.request.assert_called_once()
            self.assertEqual(2,self.factory.call_count)

    def test_exact_local_archive_and_receipt_are_bound_before_any_request(self):
        from dataclasses import asdict
        raw=archive(); selected=native(raw)
        pins=asdict(selected)
        pins["deploymentStatus"]=pins.pop("deployment_status")
        pins.update(schema=1,repository="niobium-nz/Niobium.Identity")
        with tempfile.TemporaryDirectory() as temp:
            directory=Path(temp)
            path=directory/"identity-v2-deployment-archive.zip"
            path.write_bytes(raw);path.chmod(0o600)
            env=self.env|{"RUNNER_TEMP":temp,"NATIVE_DEPLOYMENT_SELECTION":json.dumps(pins)}
            actual=delivery.load_selected(env)
            self.assertEqual(self.mark,actual.release_marker)
            delivery.write_handoff(env,HandoffObservation(actual,actual.release_marker,202))
            result=json.loads((directory/"identity-v2-handoff-receipt.json").read_text())
            self.assertFalse(result["receiptVerified"])
            self.assertFalse(result["loginCompleted"])
            self.assertNotIn(self.recipient,repr(result))
            with self.assertRaises(ValueError):
                delivery.load_selected(env)
            self.factory.assert_not_called()

    def test_dispatch_is_explicit_serialized_test_only_and_separate_from_deployment(self):
        root = Path(__file__).resolve().parents[1]
        workflow = (root / ".github/workflows/request-test-email.yml").read_text()
        self.assertIn("on:\n  workflow_dispatch:\n    inputs:\n      ready:", workflow)
        self.assertIn("default: false", workflow)
        self.assertIn("if: inputs.ready && github.repository == 'niobium-nz/Niobium.Identity' && "
                      "github.ref == 'refs/heads/main' && github.ref_protected && github.run_attempt == '1'", workflow)
        self.assertIn("environment:\n      name: test\n      deployment: false",workflow)
        self.assertIn("group: test-deploy\n      cancel-in-progress: false", workflow)
        self.assertIn("permissions:\n  contents: read", workflow)
        self.assertIn("persist-credentials: false", workflow)
        self.assertIn("timeout-minutes: 5", workflow)
        self.assertIn("TEST_NOTIFICATION_RECIPIENT: ${{ secrets.TEST_NOTIFICATION_RECIPIENT }}", workflow)
        self.assertIn("TEST_IDENTITY_APP_ID: ${{ vars.TEST_IDENTITY_APP_ID }}", workflow)
        self.assertNotRegex(workflow, r"(?m)^\s*(?:push|pull_request\w*|schedule|workflow_call|workflow_run|id-token):")
        self.assertIn("actions: read\n  deployments: read", workflow)
        self.assertIn("deployment_run:", workflow)
        self.assertLess(workflow.index("Select exact successful current TEST native deployment"),workflow.index("Materialize only the exact bounded deployment receipt archive"))
        self.assertLess(workflow.index("Materialize only the exact bounded deployment receipt archive"),workflow.index("Reconfirm exact native deployment selection before notification"))
        self.assertLess(workflow.index("Reconfirm exact native deployment selection before notification"),workflow.index("run: python3 -B scripts/request_test_email.py"))
        self.assertIn("JSON.stringify(selected)!==process.env.EXPECTED_SELECTION",workflow)
        self.assertIn("head -c 16385",workflow)
        self.assertIn("identity-v2-handoff-receipt.json",workflow)
        self.assertNotIn("GH_TOKEN:",workflow.split("Request notification handoff once",1)[1])
        for path in ("azure-deploy.yml", "verify.yml"):
            text = (root / ".github/workflows" / path).read_text()
            self.assertNotIn("request_test_email.py", text)
            self.assertNotIn("TEST_NOTIFICATION_RECIPIENT", text)
