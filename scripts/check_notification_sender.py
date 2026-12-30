"""Read back the deployed Function's exact queue assignment without sending a message."""
import argparse
import json
import subprocess
import sys
import time

from check_identity_environment import BoundaryError, POLICY, read_metadata, require
from email_delivery_resource_binding import attached_workload, guid, verify_queue

SENDER = "69a216fc-b8fb-44d8-bc22-1f3c2cd27a39"


def check(stage, read=read_metadata):
    row = json.loads(POLICY.read_text())[stage]
    subscription = guid(read(["account", "show", "--query", "id"]))
    _, principal = attached_workload(stage, subscription, row, read)
    queue = verify_queue(stage, subscription, read)
    verify(subscription, queue, principal, read)


def verify(subscription, queue, principal, read=read_metadata, pause=time.sleep):
    role = f"/providers/microsoft.authorization/roledefinitions/{SENDER}"
    roles = (role, f"/subscriptions/{subscription}{role}")
    # Allow up to five minutes for ARM to expose a newly provisioned assignment.
    for attempt in range(21):
        grants = read(["role", "assignment", "list", "--scope", queue,
                       "--subscription", subscription, "--assignee-object-id", principal,
                       "--fill-principal-name", "false", "--fill-role-definition-name", "false",
                       "--query", "[].{scope:scope,principal:principalId,role:roleDefinitionId,condition:condition}"])
        require(isinstance(grants, list), "Invalid sender role metadata.")
        for grant in grants:
            require(isinstance(grant, dict) and "condition" in grant
                    and all(isinstance(grant.get(k), str) for k in ("scope", "principal", "role")),
                    "Invalid sender role metadata.")
            if (grant["scope"].lower() == queue.lower() and grant["principal"].lower() == principal
                    and grant["role"].lower() in roles and grant["condition"] in (None, "")):
                return
        if attempt < 20:
            pause(15)
    raise BoundaryError("Missing direct Azure Service Bus Data Sender assignment on notifycommand.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", choices=("test", "prod"), nargs="?", default="prod")
    args = parser.parse_args()
    try:
        check(args.stage)
    except BoundaryError as error:
        sys.exit(str(error))
    except (AttributeError, KeyError, TypeError, ValueError, OSError, subprocess.TimeoutExpired):
        sys.exit("Notification sender metadata unavailable or invalid.")
    print(f"Verified niobiumidentity-id-{args.stage} has Azure Service Bus Data Sender directly on notifycommand.")
