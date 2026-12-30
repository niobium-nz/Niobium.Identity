"""Request one real TEST email. Never retry, redeem, read a Login or claim inbox receipt."""
import http.client
import json
import os
import re
import sys
import uuid

from check_identity_environment import POLICY, check_plan, require


def check_acceptance(response):
    # Only the approved, bounded, non-cacheable method prompt is acceptance.
    require(response.status == 202, "Request not accepted.")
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


def request_once(env):
    require(env.get("GITHUB_REPOSITORY") == "niobium-nz/Niobium.Identity"
            and env.get("GITHUB_EVENT_NAME") == "workflow_dispatch"
            and env.get("GITHUB_REF") == "refs/heads/main"
            and env.get("GITHUB_RUN_ATTEMPT") == "1", "Expected a fresh manual dispatch on main.")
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
    payload = json.dumps({"logins": [{"loginKind": "email", "identity": mailbox}]}).encode("utf-8")
    # The readiness probe retries requests without a mailbox. Never reuse that retry loop for an issuance.
    conn = http.client.HTTPSConnection(host, timeout=10)
    try:
        conn.request("POST", f"/applications/{app}/auth", body=payload, headers={"Content-Type": "application/json"})
        with conn.getresponse() as response:
            check_acceptance(response)
    finally:
        conn.close()


def main():
    try:
        request_once(os.environ)
    except Exception:
        # Neither provider diagnostics nor response fields may reach the runner log.
        sys.exit("TEST email request not confirmed. Receipt unverified. Check privately before any new dispatch.")
    print("TEST email request accepted. Receipt unverified. Confirm the new message privately before expiry.")


if __name__ == "__main__":
    main()
