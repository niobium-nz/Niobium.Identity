"""Only invented metadata shaped by the current source; no packaged app is invoked."""
import copy
import unittest

from verify_functions_metadata import PublishError, verify_current_http_functions


def make_function(name, entry, parameter, route, methods):
    return {
        "name": name,
        "scriptFile": "Niobium.Identity.API.Server.dll",
        "entryPoint": "Niobium.Identity.API.Server." + entry,
        "language": "dotnet-isolated",
        "properties": {"IsCodeless": False},
        "bindings": [
            {"name": parameter, "direction": "In", "type": "httpTrigger",
             "authLevel": "Anonymous", "methods": list(methods), "route": route,
             "properties": {}},
            {"name": "$return", "type": "http", "direction": "Out"},
        ],
    }


def current_functions():
    # Keep this fixture independent of the validator's expected-data table.
    return [
        make_function("Authenticate", "Authenticate.RunAsync", "req",
                      "applications/{application:guid}/auth", ("post",)),
        make_function("GetProfile", "Profile.GetProfile", "req",
                      "profile/{tenant}/{user}", ("get",)),
        make_function("SetProfile", "Profile.SetProfile", "req",
                      "profile/{tenant}/{user}", ("put",)),
    ]


class CurrentFunctionsMetadataTests(unittest.TestCase):
    def test_all_current_required_http_contracts(self):
        verify_current_http_functions(current_functions())

    def test_method_and_row_order_not_semantic(self):
        functions = current_functions()
        functions[0]["bindings"][0]["methods"].reverse()
        functions.reverse()
        verify_current_http_functions(functions)

    def test_legacy_routes_and_unexpected_trigger_inventory_refuse(self):
        for extra in (make_function("EmailChallenges", "EmailChallenges.RunAsync", "request",
                                    "applications/{application:guid}/email-challenges", ("post",)),
                      make_function("LegacyAuthenticate", "Authenticate.RunAsync", "req", "auth", ("get", "post")),
                      {"name": "UnrelatedExistingDependency"}):
            with self.subTest(name=extra["name"]), self.assertRaises(PublishError):
                verify_current_http_functions(current_functions() + [extra])

    def test_missing_duplicate_or_name_only_required_functions_refuse(self):
        for index, row in enumerate(current_functions()):
            with self.subTest(name=row["name"]):
                missing = current_functions()
                del missing[index]
                with self.assertRaises(PublishError):
                    verify_current_http_functions(missing)
                with self.assertRaises(PublishError):
                    verify_current_http_functions(current_functions() + [row])
                incomplete = current_functions()
                incomplete[index] = {"name": row["name"]}
                with self.assertRaises(PublishError):
                    verify_current_http_functions(incomplete)

    def test_all_required_functions_check_language_assembly_and_entry_point(self):
        for index, row in enumerate(current_functions()):
            for key, value in (("language", "different"),
                               ("scriptFile", "Different.dll"),
                               ("entryPoint", "Different")):
                with self.subTest(name=row["name"], field=key):
                    functions = current_functions()
                    functions[index][key] = value
                    with self.assertRaisesRegex(PublishError, "^Identity publish route metadata mismatch\\.$"):
                        verify_current_http_functions(functions)

    def test_all_required_functions_check_trigger_contract(self):
        for index, row in enumerate(current_functions()):
            for key, value in (("name", "different"), ("direction", "Out"),
                               ("authLevel", "different"), ("route", "different"),
                               ("type", "different"), ("methods", ["different"])):
                with self.subTest(name=row["name"], field=key):
                    functions = current_functions()
                    functions[index]["bindings"][0][key] = value
                    with self.assertRaises(PublishError):
                        verify_current_http_functions(functions)

    def test_malformed_ambiguous_bindings_refuse(self):
        for value in (None, {}, [None], [{"type": "http"}]):
            functions = current_functions()
            functions[2]["bindings"] = value
            with self.assertRaises(PublishError):
                verify_current_http_functions(functions)
        functions = current_functions()
        functions[2]["bindings"].append(copy.deepcopy(functions[2]["bindings"][0]))
        with self.assertRaises(PublishError):
            verify_current_http_functions(functions)

    def test_methods_must_be_exact_distinct_typed_strings(self):
        for value in (None, "get", ["get"], ["post", "post"], ["get", "post", "other"],
                      ["GET", "post"], ["get", True], ["get", {}]):
            functions = current_functions()
            functions[0]["bindings"][0]["methods"] = value
            with self.subTest(value=value), self.assertRaises(PublishError):
                verify_current_http_functions(functions)

    def test_known_competing_field_and_required_function_aliases_refuse(self):
        for key in ("name", "language", "scriptFile", "entryPoint", "bindings"):
            functions = current_functions()
            functions[0][key.swapcase()] = functions[0][key]
            with self.subTest(field=key), self.assertRaises(PublishError):
                verify_current_http_functions(functions)
        for key in ("name", "direction", "type", "authLevel", "route", "methods"):
            functions = current_functions()
            trigger = functions[0]["bindings"][0]
            trigger[key.swapcase()] = trigger[key]
            with self.subTest(field=key), self.assertRaises(PublishError):
                verify_current_http_functions(functions)
        for name in ("GETPROFILE", "getprofile", "Authenticate".swapcase()):
            with self.subTest(name=name), self.assertRaises(PublishError):
                verify_current_http_functions(current_functions() + [{"name": name}])
        functions = current_functions()
        functions[0]["bindings"].append({"type": "HttpTrigger"})
        with self.assertRaises(PublishError):
            verify_current_http_functions(functions)
        functions = current_functions()
        functions[0]["bindings"].append({"Type": "httpTrigger"})
        with self.assertRaises(PublishError):
            verify_current_http_functions(functions)
        # Uninterpreted unrelated properties remain outside the check.
        functions = current_functions()
        functions[0]["futureProperty"] = {"Arbitrary": True, "arbitrary": False}
        verify_current_http_functions(functions)

    def test_bad_manifest_shape_refuses(self):
        for functions in (None, {}, [], [None], [{"name": True}],
                          current_functions() + [{"name": str(i)} for i in range(62)]):
            with self.assertRaises(PublishError):
                verify_current_http_functions(functions)


if __name__ == "__main__":
    unittest.main()
