"""Fictional or locally generated manifest shapes; no service access."""
import copy
import json
import os
from pathlib import Path
import tempfile
import unittest

from verify_identity_publish import PublishError, verify, verify_unconfigured_publish
from test_functions_metadata import current_functions

HOST = {"version": "2.0", "extensions": {"http": {"routePrefix": ""}}}
WORKER = {"description": {"language": "dotnet-isolated", "defaultWorkerPath": "Niobium.Identity.API.Server.dll", "workerIndexing": "true"}}
FUNCTIONS = current_functions()
CHALLENGE = FUNCTIONS[0]


class PublishMetadataTests(unittest.TestCase):
    def check(self, host=None, worker=None, functions=None, assembly=True, descriptor=True, descriptor_mode=0o644, check=verify):
        with tempfile.TemporaryDirectory() as scratch:
            directory = Path(scratch)
            for name, value in (("host.json", HOST if host is None else host),
                                ("worker.config.json", WORKER if worker is None else worker),
                                ("functions.metadata", FUNCTIONS if functions is None else functions)):
                (directory / name).write_text(json.dumps(value), encoding="utf-8")
            if assembly:
                (directory / "Niobium.Identity.API.Server.dll").write_bytes(b"fictional")
            if descriptor:
                nonsecret = directory / "identity-email-delivery.json"
                nonsecret.write_bytes(b'{"stage":"test","mode":"operator-assisted","namespace":null,"workloadClientId":"f0000000-1111-4444-8888-000000000001"}')
                if os.name == "posix":
                    nonsecret.chmod(descriptor_mode)
            check(directory)

    def test_exact_typed_trigger_metadata(self):
        self.check()
        with self.assertRaises(PublishError):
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

    def test_unconfigured_publish_checks_generated_metadata_without_a_descriptor(self):
        self.check(descriptor=False, check=verify_unconfigured_publish)
        with self.assertRaises(PublishError):
            self.check(descriptor=False, functions=FUNCTIONS[1:], check=verify_unconfigured_publish)
        with self.assertRaises(PublishError):
            self.check(descriptor=False, assembly=False, check=verify_unconfigured_publish)

    def test_unconfigured_publish_rejects_projected_artifact(self):
        with self.assertRaisesRegex(PublishError, "Unexpected deployment descriptor"):
            self.check(descriptor=True, check=verify_unconfigured_publish)

    def test_missing_published_descriptor_refuses(self):
        with self.assertRaisesRegex(PublishError, "descriptor is absent or unreadable"):
            self.check(descriptor=False)

    @unittest.skipUnless(os.name == "posix", "Unix worker file permissions")
    def test_published_descriptor_must_be_worker_readable_not_broadly_writable(self):
        for mode in (0o600, 0o640, 0o666, 0o777):
            with self.assertRaisesRegex(PublishError, "descriptor is absent or unreadable"):
                self.check(descriptor_mode=mode)
        self.check(descriptor_mode=0o644)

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


    def test_interpreted_host_and_worker_field_aliases_refuse(self):
        for path in (("version",), ("extensions",), ("extensions", "http"),
                     ("extensions", "http", "routePrefix")):
            host = copy.deepcopy(HOST)
            obj = host
            for key in path[:-1]:
                obj = obj[key]
            obj[path[-1].swapcase()] = obj[path[-1]]
            with self.subTest(path=path), self.assertRaises(PublishError):
                self.check(host=host)
        for path in (("description",), ("description", "language"),
                     ("description", "defaultWorkerPath"), ("description", "workerIndexing")):
            worker = copy.deepcopy(WORKER)
            obj = worker
            for key in path[:-1]:
                obj = obj[key]
            obj[path[-1].swapcase()] = obj[path[-1]]
            with self.subTest(path=path), self.assertRaises(PublishError):
                self.check(worker=worker)
        host = copy.deepcopy(HOST)
        host["unrelated"] = {"Future": True, "future": False}
        self.check(host=host)
