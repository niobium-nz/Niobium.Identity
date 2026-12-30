"""Configure app-scoped verification without exposing key material."""
import base64
import http.client
import json
import os
import secrets
import subprocess
import tempfile
import sys
import time
import uuid

from check_identity_environment import BoundaryError, POLICY, check_plan, require
from identity_startup_diagnostics import (report_startup_aggregate, report_test_function_index,
    report_test_indexed_challenge_route, test_default_hostname, require_test_default_hostname)

KEY_NAME = "EMAIL-VERIFICATION-KEY"
NAMES = ("IDENTITYAPIOPTIONS__SELFREGISTRATION", "IDENTITYAPIOPTIONS__EMAILCODEKEY")
# Until the generic writer is enabled, a second binding is deployment drift.
# Inspect the new name only. Never include its value in the reference query.
RESERVED_NAMES = (*NAMES, "IDENTITYAPIOPTIONS__TOTPKEY")


def settings(env):
    stage = env.get("AZURE_ENV_NAME")
    require(stage in ("test", "prod"), "Missing Identity tier.")
    return {
        NAMES[0] + "LIMITPERMINUTE": "30",
        NAMES[1]: f"@Microsoft.KeyVault(SecretUri=https://niobiumidentity-kv-{stage}.vault.azure.net/secrets/{KEY_NAME}/)",
    }


def project(env):
    for key in env:
        field = key.upper().replace(":", "__")
        require(not any(field.startswith(("APPSETTING_" + name, "APPSETTING_KV_" + name)) for name in RESERVED_NAMES),
                "Unexpected email registration setting.")
    return "\n".join(f"APPSETTING_{key}={value}" for key, value in settings(env).items())


def ensure_key(env, run=subprocess.run):
    # The environment's workflow serializes deployments. Check metadata only.
    # Do not replace a disabled key or rotate outstanding codes during deploys.
    policy = json.loads(POLICY.read_text())
    stage = env["AZURE_ENV_NAME"]
    require(stage in policy, "Unknown Identity tier.")
    row = check_plan(stage, env, policy)
    vault = f"niobiumidentity-kv-{stage}"
    metadata = run(["az", "keyvault", "secret", "list", "--vault-name", vault, "--only-show-errors",
                    "--query", "[].{name:name,enabled:attributes.enabled}", "-o", "json"],
                   capture_output=True, check=False, timeout=90)
    require(metadata.returncode == 0, "Could not verify verification key metadata.")
    entries = json.loads(metadata.stdout)
    require(isinstance(entries, list), "Invalid verification key metadata.")
    found = [item["enabled"] for item in entries if item["name"].upper() == KEY_NAME]
    if found:
        require(len(found) == 1 and found[0] is True, "Verification key is disabled or ambiguous.")
        return
    with tempfile.NamedTemporaryFile() as key:
        key.write(base64.b64encode(secrets.token_bytes(32)))
        key.flush()
        created = run(["az", "keyvault", "secret", "set", "--vault-name", vault, "--name", KEY_NAME,
                       "--file", key.name, "--only-show-errors", "-o", "none"],
                      capture_output=True, check=False, timeout=90)
        require(created.returncode == 0, "Could not initialize the verification key.")


def verify_reference(env, run=subprocess.run, pause=time.sleep):
    # A prior deployment can fail after creating the key and before the host
    # refreshes its cached reference. Check this even when the key already exists.
    policy = json.loads(POLICY.read_text())
    stage = env["AZURE_ENV_NAME"]
    require(stage in policy, "Unknown Identity tier.")
    row = check_plan(stage, env, policy)
    resource = run(["az", "functionapp", "show", "-g", row["resourceGroup"], "-n", row["functionApp"],
                    "--query", "id", "-o", "tsv", "--only-show-errors"],
                   capture_output=True, text=True, check=False, timeout=60)
    require(resource.returncode == 0 and resource.stdout.strip().startswith("/subscriptions/"),
            "Could not locate Identity host.")
    root = "https://management.azure.com" + resource.stdout.strip() + "/config/configreferences/appsettings"
    for attempt in range(7):
        status = run(["az", "rest", "--method", "get", "--uri", root + "/" + NAMES[1] + "?api-version=2022-09-01",
                      "--query", "properties.status", "-o", "tsv", "--only-show-errors"],
                     capture_output=True, text=True, check=False, timeout=30)
        if status.returncode == 0 and status.stdout.strip() == "Resolved":
            return
        if attempt == 0:
            refresh = run(["az", "rest", "--method", "post", "--uri", root + "/refresh?api-version=2022-03-01",
                           "--only-show-errors", "-o", "none"], capture_output=True, check=False, timeout=90)
            require(refresh.returncode == 0, "Could not refresh Identity references.")
        if attempt < 6:
            pause(5)
    raise BoundaryError("The Identity host could not resolve its email verification key.")


def verify(env, run=subprocess.run):
    policy = json.loads(POLICY.read_text())
    stage = env["AZURE_ENV_NAME"]
    require(stage in policy, "Unknown Identity tier.")
    row = check_plan(stage, env, policy)
    expected = settings(env)

    def read(query):
        result = run(["az", "functionapp", "config", "appsettings", "list",
                      "--name", row["functionApp"], "--resource-group", row["resourceGroup"],
                      "--only-show-errors", "--output", "json", "--query", query],
                     capture_output=True, check=False, timeout=60)
        require(result.returncode == 0, "Cannot verify email registration.")
        values = json.loads(result.stdout)
        require(isinstance(values, list), "Invalid email registration settings.")
        return values

    mismatch = "Email registration differs. Check this environment and rerun with force_provision."
    names = [name for name in read("[].name") if name.upper().replace(":", "__").startswith(RESERVED_NAMES)]
    require(sorted(names) == sorted(expected), mismatch)
    if expected:
        query = " || ".join(f"starts_with(name, '{prefix}')" for prefix in NAMES)
        items = read("[?" + query + "].{name:name,value:value}")
        require(len(items) == len(expected) and {i["name"]: i["value"] for i in items} == expected, mismatch)


def challenge_response(host, app, payload, *, prefix=""):
    require(prefix in ("", "/api"), "Unexpected Identity diagnostic prefix.")
    # No mailbox, credentials, query, redirect following or response content.
    conn = http.client.HTTPSConnection(host, timeout=10)
    try:
        conn.request("POST", f"{prefix}/applications/{app}/email-challenges", body=payload,
                     headers={"Content-Type": "application/json"})
        with conn.getresponse() as response:
            directives = response.getheader("Cache-Control", "").lower().split(",")
            return response.status, any(d.strip() == "no-store" for d in directives)
    finally:
        conn.close()


class TestRouteFailure(BoundaryError):
    def __init__(self, status, expected, private):
        self.status = status
        super().__init__(f"TEST email route expected HTTP {expected} with no-store, got HTTP {status}, no-store={private}.")


def check_test_route(env, send=challenge_response, pause=time.sleep, clock=time.monotonic):
    policy = json.loads(POLICY.read_text())
    host = check_plan("test", env, policy)["publicHost"]
    require(host == "test.api.identity.niobium.co.nz", "Unexpected TEST Identity origin.")
    # Never supply an address. An empty object cannot create a Login. A fresh
    # nonempty app must reach input validation without any client registration.
    zero = str(uuid.UUID(int=0))
    checks = [(zero, b"null", 400), (zero, b"{}", 404), (str(uuid.uuid4()), b"{}", 400)]
    deadline = clock() + 180
    for app, body, expected in checks:
        for attempt in range(24):
            if clock() >= deadline:
                raise TestRouteFailure(0, expected, False)
            try:
                status, private = send(host, app, body)
            except (OSError, http.client.HTTPException):
                status, private = 0, False
            if status == expected and private and clock() <= deadline:
                break
            if status not in (0, 404, 429, 500, 502, 503, 504) or attempt == 23 or clock() + 5 >= deadline:
                raise TestRouteFailure(status, expected, private)
            pause(5)


def report_test_route_prefix(env, send=challenge_response):
    try:
        policy = json.loads(POLICY.read_text())
        host = check_plan("test", env, policy)["publicHost"]
        require(host == "test.api.identity.niobium.co.nz", "Unexpected TEST Identity origin.")
        # Compare only the documented default prefix (no address/body data,
        # no redirect, credential or other route). This is not acceptance.
        status, private = send(host, str(uuid.UUID(int=0)), b"null", prefix="/api")
        category = ("alternate-prefix-responded" if (status, private) == (400, True)
                    else "alternate-prefix-unmapped" if (status, private) == (404, False)
                    else "alternate-prefix-unexpected")
        print("Identity TEST route prefix diagnostic: " + category + " (not readiness proof).", flush=True)
        report_route_observation("custom-default-prefix", status, private)
    except Exception:
        print("Identity TEST route prefix diagnostic unavailable.", flush=True)


def report_route_observation(label, status, private):
    # Fixed labels and scalar protocol result only. No hostname, redirect,
    # response content, other headers, credentials or provider exception.
    require(label in ("custom-default-prefix", "same-site-root", "same-site-default-prefix")
            and type(status) is int and 100 <= status <= 599 and type(private) is bool,
            "TEST route observation unavailable.")
    print(f"Identity TEST route observation {label}: HTTP {status}, no-store={private} (not readiness proof).", flush=True)


def report_same_test_site_routes(env, select=test_default_hostname, send=challenge_response):
    try:
        host = select(env)
        if host is None:
            return
        row = check_plan("test", env, json.loads(POLICY.read_text()))
        host = require_test_default_hostname(row["functionApp"], host)
    except Exception:
        print("Identity TEST same-site default hostname unavailable.", flush=True)
        return
    # The selector has independently attested this exact site's default
    # AzureCloud hostname. Only the same original empty request is compared.
    for prefix, label in (("", "same-site-root"), ("/api", "same-site-default-prefix")):
        try:
            status, private = send(host, str(uuid.UUID(int=0)), b"null", prefix=prefix)
            report_route_observation(label, status, private)
        except Exception:
            print("Identity TEST route observation " + label + " unavailable.", flush=True)


def check_test_route_with_startup(env, check=check_test_route, report=report_startup_aggregate,
                                  report_index=report_test_function_index, report_prefix=report_test_route_prefix,
                                  report_trigger=report_test_indexed_challenge_route, report_same_site=report_same_test_site_routes):
    try:
        check(env)
    except TestRouteFailure as error:
        # The same deployed host has returned both 404 and 502. Preserve
        # these fixed independent observations on every terminal route
        # refusal, even if its final status differs from an earlier attempt.
        for diagnostic in (report_index, report_prefix, report_trigger, report_same_site):
            try:
                diagnostic(env)
            except Exception:
                pass
        if error.status in (404, 500, 502, 503, 504):
            try:
                report(env)
            except Exception:
                # Even an unexpected diagnostic failure must not replace the
                # actual route refusal or disclose its provider exception.
                try:
                    print("Identity TEST startup aggregate unavailable.", flush=True)
                except Exception:
                    pass
        raise


if __name__ == "__main__":
    try:
        if sys.argv[1:] == ["--verify"]:
            verify(os.environ)
            verify_reference(os.environ)
            print("Verified the Identity host resolved its email verification key.")
        elif sys.argv[1:] == ["--ensure-key"]:
            ensure_key(os.environ)
        elif sys.argv[1:] == ["--check-test-route"]:
            check_test_route_with_startup(os.environ)
            print("Verified TEST email challenge routing for a new App ID without issuing a code.")
        elif not sys.argv[1:]:
            print(project(os.environ))
        else:
            raise BoundaryError("Unexpected arguments.")
    except BoundaryError as error:
        sys.exit(str(error))
    except (OSError, TypeError, ValueError, AttributeError, KeyError, subprocess.TimeoutExpired):
        sys.exit("Could not validate email registration.")
