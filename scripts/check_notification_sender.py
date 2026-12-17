"""Read back the production Function's exact queue assignment without sending a message."""
import json
import subprocess
import sys
import time
from uuid import UUID

from check_identity_environment import BoundaryError, POLICY, read_metadata, require

SENDER = "69a216fc-b8fb-44d8-bc22-1f3c2cd27a39"


def verify(read=read_metadata, pause=time.sleep):
    prod = json.loads(POLICY.read_text())["prod"]
    subscription = "/subscriptions/" + str(UUID(read(["account", "show", "--query", "id"])))
    identity = (f"{subscription}/resourceGroups/{prod['resourceGroup']}/providers/"
                "Microsoft.ManagedIdentity/userAssignedIdentities/niobiumidentity-id-prod")
    attached = read(["functionapp", "identity", "show", "--resource-group", prod["resourceGroup"],
                     "--name", prod["functionApp"], "--query", "userAssignedIdentities"])
    matches = [value for key, value in (attached or {}).items() if key.lower() == identity.lower()]
    require(len(matches) == 1, "Expected production managed identity is not attached.")
    principal = UUID(matches[0]["principalId"])
    require(principal.int != 0, "Invalid managed identity principal.")

    queue = (f"{subscription}/resourceGroups/rg-niobium-notify-prod/providers/"
             "Microsoft.ServiceBus/namespaces/niobiumnotify-sb-prod/queues/notifycommand")
    role = f"/providers/microsoft.authorization/roledefinitions/{SENDER}"
    # Allow up to five minutes for ARM to expose a newly provisioned assignment.
    for attempt in range(21):
        grants = read(["role", "assignment", "list", "--scope", queue,
                       "--assignee-object-id", str(principal), "--fill-principal-name", "false",
                       "--fill-role-definition-name", "false",
                       "--query", "[].{scope:scope,principal:principalId,role:roleDefinitionId,condition:condition}"])
        if any(g["scope"].lower() == queue.lower() and g["principal"].lower() == str(principal)
               and g["role"].lower() in (role, subscription + role) and not g["condition"] for g in grants):
            return
        if attempt < 20:
            pause(15)
    raise BoundaryError("Missing direct Azure Service Bus Data Sender assignment on notifycommand.")


if __name__ == "__main__":
    try:
        verify()
    except BoundaryError as error:
        sys.exit(str(error))
    except (AttributeError, KeyError, TypeError, ValueError, OSError, subprocess.TimeoutExpired):
        sys.exit("Production sender metadata unavailable or invalid.")
    print("Verified niobiumidentity-id-prod has Azure Service Bus Data Sender directly on notifycommand.")
