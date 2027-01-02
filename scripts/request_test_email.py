"""Request one TEST notification trigger. Never retry, redeem, read a Login or claim inbox receipt."""
import http.client
import json
import os
import re
import sys
import uuid
from pathlib import Path

from check_identity_environment import POLICY, check_plan, require
from identity_handoff_receipt import (
    MAX_ZIP, SelectedDeployment, HandoffObservation, parse_native_selection, verify_deployment_receipt,
    handoff_receipt, decimal,
)
from identity_release_receipt import HEADER, marker_valid
from verify_identity_publish import held_regular
from identity_selected_package import write_record


def check_marker(response, expected):
    values = [value for name, value in response.getheaders() if name.casefold() == HEADER.casefold()]
    require(marker_valid(expected) and values == [expected], "Unexpected release marker.")


def check_readiness(response, expected):
    require(response.status == 400, "Address-free readiness not confirmed.")
    directives = response.getheader("Cache-Control", "").lower().split(",")
    require(any(d.strip() == "no-store" for d in directives), "Missing cache policy.")
    require(all(response.getheader(name) is None for name in
                ("Authorization", "X-IDT", "WWW-Authenticate", "Content-Encoding")), "Unexpected header.")
    check_marker(response, expected)


def runner_directory(env):
    directory=Path(env["RUNNER_TEMP"])
    require(directory.is_absolute() and directory.resolve(strict=True)==directory
            and directory.is_dir(), "Unexpected receipt directory.")
    return directory


def load_selected(env):
    native=parse_native_selection(env["NATIVE_DEPLOYMENT_SELECTION"].encode("ascii"))
    require(native.source==env.get("GITHUB_SHA") and native.run==env.get("TEST_DEPLOYMENT_RUN"),
            "Unexpected selected deployment.")
    directory=runner_directory(env)
    with held_regular(directory/"identity-v2-deployment-archive.zip",MAX_ZIP,0o600) as (file,size):
        raw=file.read(MAX_ZIP+1)
        require(len(raw)==size,"Unexpected receipt archive.")
    result=verify_deployment_receipt(native,raw)
    require(not (directory/"identity-v2-handoff-receipt.json").exists()
            and not (directory/"identity-v2-handoff-receipt.json").is_symlink(),
            "Existing handoff receipt.")
    return result


def write_handoff(env, observation):
    write_record(runner_directory(env)/"identity-v2-handoff-receipt.json",
                 handoff_receipt(observation,env["GITHUB_SHA"],env["GITHUB_RUN_ID"],env["GITHUB_RUN_ATTEMPT"]))


def check_acceptance(response, expected):
    # Only the approved, bounded, non-cacheable method prompt is acceptance.
    require(response.status == 202, "Request not accepted.")
    check_marker(response, expected)
    directives = response.getheader("Cache-Control", "").lower().split(",")
    require(any(d.strip() == "no-store" for d in directives), "Missing cache policy.")
    require(all(response.getheader(name) is None for name in
                ("Authorization", "X-IDT", "WWW-Authenticate", "Content-Encoding")), "Unexpected header.")
    media = response.getheader("Content-Type", "")
    require(re.fullmatch(r'application/json(?:\s*;\s*charset\s*=\s*(?:utf-8|"utf-8"))?', media, re.I),
            "Unexpected prompt type.")
    size = response.getheader("Content-Length")
    transfer = response.getheader("Transfer-Encoding")
    require(transfer is None or (size is None and transfer.lower() == "chunked"), "Ambiguous framing.")
    payload = response.read(1025)
    require(len(payload) <= 1024 and (size is None or size == str(len(payload))), "Invalid prompt length.")
    # Preserve duplicate properties and distinguish objects from arrays.
    require(json.loads(payload.decode("utf-8"), object_pairs_hook=tuple) == (("method", "email"),),
            "Unexpected prompt.")


def request_once(env, selected):
    require(env.get("GITHUB_REPOSITORY") == "niobium-nz/Niobium.Identity"
            and env.get("GITHUB_EVENT_NAME") == "workflow_dispatch"
            and env.get("GITHUB_REF") == "refs/heads/main"
            and env.get("GITHUB_RUN_ATTEMPT") == "1"
            and env.get("GITHUB_REF_PROTECTED") == "true"
            and env.get("GITHUB_SERVER_URL") == "https://github.com"
            and env.get("GITHUB_API_URL") == "https://api.github.com"
            and env.get("GITHUB_WORKFLOW_REF") ==
                "niobium-nz/Niobium.Identity/.github/workflows/request-test-email.yml@refs/heads/main"
            and env.get("GITHUB_WORKFLOW_SHA") == env.get("GITHUB_SHA"),
            "Expected a fresh protected manual dispatch on main.")
    require(type(selected) is SelectedDeployment and selected.native.source==env.get("GITHUB_SHA")
            and selected.native.run==env.get("TEST_DEPLOYMENT_RUN")
            and decimal(env.get("GITHUB_RUN_ID")) and env["GITHUB_RUN_ID"]!=selected.native.run
            and marker_valid(selected.release_marker), "Unexpected selected deployment.")
    host = check_plan("test", env, json.loads(POLICY.read_text()))["publicHost"]
    require(host == "test.api.identity.niobium.co.nz", "Unexpected TEST Identity origin.")
    app = uuid.UUID(env["TEST_IDENTITY_APP_ID"])
    require(app.int and str(app) == env["TEST_IDENTITY_APP_ID"].lower(), "Invalid TEST application.")

    # One private fixture only. Do not forward a display name, list or synthetic Table reader address.
    mailbox = env["TEST_NOTIFICATION_RECIPIENT"]
    require(0 < len(mailbox) <= 50 and re.fullmatch(
        r"[a-z0-9_%+-]+(?:\.[a-z0-9_%+-]+)*@(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}",
        mailbox, re.ASCII | re.I) and mailbox.rsplit(".", 1)[-1].lower() not in
        {"invalid", "test", "example", "localhost"}, "Invalid TEST recipient.")
    # One address-free check of the exact selected runtime, before the
    # existing one issuance. Never retry either or send to another route.
    ready = http.client.HTTPSConnection(host, timeout=10)
    try:
        ready.request("POST", f"/applications/{uuid.UUID(int=0)}/auth", body=b"{}",
                      headers={"Content-Type": "application/json"})
        with ready.getresponse() as response:
            check_readiness(response, selected.release_marker)
    finally:
        ready.close()
    payload = json.dumps({"logins": [{"loginKind": "email", "identity": mailbox}]}).encode("utf-8")
    # The readiness probe retries requests without a mailbox. Never reuse that retry loop for an issuance.
    conn = http.client.HTTPSConnection(host, timeout=10)
    try:
        conn.request("POST", f"/applications/{app}/auth", body=payload, headers={"Content-Type": "application/json"})
        with conn.getresponse() as response:
            check_acceptance(response, selected.release_marker)
            return HandoffObservation(selected, selected.release_marker, response.status)
    finally:
        conn.close()


def main():
    try:
        selected=load_selected(os.environ)
        observed=request_once(os.environ,selected)
        write_handoff(os.environ,observed)
    except Exception:
        # Neither provider diagnostics nor response fields may reach the runner log.
        sys.exit("TEST notification request not confirmed. Receipt unverified. No automatic retry.")
    print("TEST notification request accepted for handoff. Receipt unverified; login not completed.")


if __name__ == "__main__":
    main()
