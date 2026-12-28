"""Fictional or locally generated manifest shapes; no service access."""
import copy
import json
from pathlib import Path
import tempfile
import unittest

from verify_identity_publish import PublishError, verify

HOST = {"version": "2.0", "extensions": {"http": {"routePrefix": ""}}}
WORKER = {"description": {"language": "dotnet-isolated", "defaultWorkerPath": "Niobium.Identity.API.Server.dll", "workerIndexing": "true"}}
CHALLENGE = {"name": "EmailChallenges", "scriptFile": "Niobium.Identity.API.Server.dll",
             "entryPoint": "Niobium.Identity.API.Server.EmailChallenges.RunAsync", "language": "dotnet-isolated",
             "properties": {"IsCodeless": False}, "bindings": [
                 {"name": "request", "direction": "In", "type": "httpTrigger", "authLevel": "Anonymous",
                  "methods": ["post"], "route": "applications/{application:guid}/email-challenges", "properties": {}},
                 {"name": "$return", "type": "http", "direction": "Out"}]}
FUNCTIONS = [CHALLENGE, *[{"name": name} for name in ("Authenticate", "GetProfile", "SetProfile")]]


class PublishMetadataTests(unittest.TestCase):
    def check(self, host=None, worker=None, functions=None, assembly=True):
        with tempfile.TemporaryDirectory() as scratch:
            directory = Path(scratch)
            for name, value in (("host.json", HOST if host is None else host),
                                ("worker.config.json", WORKER if worker is None else worker),
                                ("functions.metadata", FUNCTIONS if functions is None else functions)):
                (directory / name).write_text(json.dumps(value), encoding="utf-8")
            if assembly:
                (directory / "Niobium.Identity.API.Server.dll").write_bytes(b"fictional")
            verify(directory)

    def test_exact_existing_trigger_metadata(self):
        self.check()
        self.check(functions=FUNCTIONS + [{"name": "UnrelatedExistingDependency"}])

    def test_missing_and_divergent_package_route_refuse(self):
        for host in ({}, {"version": "2.0", "extensions": {"http": {"routePrefix": "api"}}}):
            with self.assertRaises(PublishError):
                self.check(host=host)
        for worker in ({}, {"description": {**WORKER["description"], "workerIndexing": "false"}}):
            with self.assertRaises(PublishError):
                self.check(worker=worker)
        for functions in ([], FUNCTIONS[1:], FUNCTIONS + [CHALLENGE]):
            with self.assertRaises(PublishError):
                self.check(functions=functions)
        for key, value in (("route", "different"), ("authLevel", "Function"), ("methods", ["get"])):
            functions = copy.deepcopy(FUNCTIONS)
            functions[0]["bindings"][0][key] = value
            with self.assertRaises(PublishError):
                self.check(functions=functions)
        with self.assertRaises(PublishError):
            self.check(assembly=False)

    def test_duplicate_keys_and_oversize_refuse_before_manifest_selection(self):
        from verify_identity_publish import read_json
        with tempfile.TemporaryDirectory() as scratch:
            path = Path(scratch) / "manifest.json"
            path.write_text('{"name":"a","name":"b"}', encoding="utf-8")
            with self.assertRaises(PublishError):
                read_json(path)
            path.write_bytes(b" " * 65)
            with self.assertRaises(PublishError):
                read_json(path, maximum=64)
