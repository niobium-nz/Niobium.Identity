"""Configure app-scoped verification without exposing key material."""
import http.client
import json
import os
import subprocess
import sys
import time
import uuid

from check_identity_environment import BoundaryError, POLICY, check_plan, require
from identity_startup_diagnostics import (report_startup_aggregate, report_test_function_index,
    report_test_indexed_auth_route, test_default_hostname, require_test_default_hostname)

# The generic vault hook is the sole owner of the delivered-code key. This
# script has no need to read a key, initialize a vault secret or refresh a
# reference. Keep its independent public registration-limit check.
LIMIT_PREFIX = "IDENTITYAPIOPTIONS__SELFREGISTRATION"
LIMIT_SETTING = LIMIT_PREFIX + "LIMITPERMINUTE"
TOTP_SETTING = "IDENTITYAPIOPTIONS__TOTPKEY"
LEGACY_SETTING = "IDENTITYAPIOPTIONS__EMAILCODEKEY"
RESERVED_NAMES = (LIMIT_PREFIX, TOTP_SETTING, LEGACY_SETTING)


def settings(env):
    require(env.get("AZURE_ENV_NAME") in ("test", "prod"), "Missing Identity tier.")
    return {LIMIT_SETTING: "30"}


def project(env):
    for key in env:
        if key == "APPSETTING_KV_" + TOTP_SETTING:
            continue
        field = key.upper().replace(":", "__")
        require(not any(field.startswith(("APPSETTING_" + name, "APPSETTING_KV_" + name))
                        for name in RESERVED_NAMES), "Unexpected registration setting.")
    return "\n".join(f"APPSETTING_{key}={value}" for key, value in settings(env).items())


def verify(env, run=subprocess.run):
    policy = json.loads(POLICY.read_text())
    stage = env["AZURE_ENV_NAME"]
    require(stage in policy, "Unknown Identity tier.")
    row = check_plan(stage, env, policy)
    expected = settings(env)

    # Restrict values to a boolean equality for the public integer limit.
    # Neither old nor current delivered-code key (or reference) is read.
    # The generic hook independently verifies the exact TOTP reference.
    query = ("{total:length(@),names:[].name,matchedLimit:[?name=='" + LIMIT_SETTING
             + "' && value=='" + expected[LIMIT_SETTING] + "'].name}")
    result = run(["az", "functionapp", "config", "appsettings", "list",
                  "--name", row["functionApp"], "--resource-group", row["resourceGroup"],
                  "--only-show-errors", "--output", "json", "--query", query],
                 capture_output=True, check=False, timeout=60)
    mismatch = "Registration settings differ. Check this environment before publishing."
    require(result.returncode == 0, mismatch)
    snapshot = json.loads(result.stdout)
    require(isinstance(snapshot, dict) and set(snapshot) == {"total", "names", "matchedLimit"}
            and type(snapshot["total"]) is int and 1 <= snapshot["total"] <= 4096
            and isinstance(snapshot["names"], list) and all(isinstance(n, str) and n for n in snapshot["names"])
            and snapshot["total"] == len(snapshot["names"]) and snapshot["matchedLimit"] == [LIMIT_SETTING], mismatch)
    names = [n for n in snapshot["names"] if n.upper().replace(":", "__").startswith(RESERVED_NAMES)]
    require(sorted(names) == sorted([LIMIT_SETTING, TOTP_SETTING]), mismatch)


def typed_route_response(host, app, payload, *, prefix="", retired=False):
    require(prefix in ("", "/api"), "Unexpected Identity diagnostic prefix.")
    require(type(retired) is bool and (not retired or prefix == ""), "Unexpected Identity diagnostic route.")
    require(type(app) is str and str(uuid.UUID(app)) == app and payload in (b"null", b"{}"),
            "Unexpected Identity diagnostic request.")
    # No mailbox, credentials, query, redirect following or response content.
    conn = http.client.HTTPSConnection(host, timeout=10)
    try:
        route = "email-challenges" if retired else "auth"
        conn.request("POST", f"{prefix}/applications/{app}/{route}", body=payload,
                     headers={"Content-Type": "application/json"})
        with conn.getresponse() as response:
            directives = response.getheader("Cache-Control", "").lower().split(",")
            require(all(response.getheader(name) is None for name in ("Authorization", "X-IDT")),
                    "Unexpected Identity diagnostic response.")
            return response.status, any(d.strip() == "no-store" for d in directives)
    finally:
        conn.close()


class TestRouteFailure(BoundaryError):
    def __init__(self, status, expected, private):
        self.status = status
        super().__init__(f"TEST route expected HTTP {expected}" + (" with no-store" if expected != 404 else "") +
                         f", got HTTP {status}, no-store={private}.")


def check_test_route(env, send=typed_route_response, pause=time.sleep, clock=time.monotonic):
    policy = json.loads(POLICY.read_text())
    host = check_plan("test", env, policy)["publicHost"]
    require(host == "test.api.identity.niobium.co.nz", "Unexpected TEST Identity origin.")
    # Never supply an address. An empty object cannot create a Login. A fresh
    # nonempty app must reach input validation without any client registration.
    zero = str(uuid.UUID(int=0))
    checks = [(zero, b"null", 400), (zero, b"{}", 400), (str(uuid.uuid4()), b"{}", 400)]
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
    # Confirm the retired route is absent, not merely the new route present.
    # No address, assertion, credential or issuance is supplied. The host's
    # unmapped 404 need not have application-level no-store headers.
    if clock() >= deadline:
        raise TestRouteFailure(0, 404, False)
    try:
        status, private = send(host, zero, b"null", retired=True)
    except (OSError, http.client.HTTPException):
        raise TestRouteFailure(0, 404, False) from None
    if status != 404 or clock() > deadline:
        raise TestRouteFailure(status, 404, private)


def report_test_route_prefix(env, send=typed_route_response):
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


def report_same_test_site_routes(env, select=test_default_hostname, send=typed_route_response):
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
                                  report_trigger=report_test_indexed_auth_route, report_same_site=report_same_test_site_routes):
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
            print("Verified Identity registration limit and delivered-code setting names.")
        elif sys.argv[1:] == ["--check-test-route"]:
            check_test_route_with_startup(os.environ)
            print("Verified TEST typed auth routing and retired route absence without issuing a code.")
        elif not sys.argv[1:]:
            print(project(os.environ))
        else:
            raise BoundaryError("Unexpected arguments.")
    except BoundaryError as error:
        sys.exit(str(error))
    except (OSError, TypeError, ValueError, AttributeError, KeyError, subprocess.TimeoutExpired):
        sys.exit("Could not validate email registration.")
