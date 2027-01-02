"""Read only existing non-secret management metadata for ordinary same-tier delivery authority."""
from contextlib import contextmanager
import subprocess
from uuid import UUID

from check_identity_environment import BoundaryError, require, read_metadata, notification_namespace_name


# Closed diagnostic categories, never raw CLI output, environment values,
# resource identifiers or exception strings.
PROJECTION_DIAGNOSTICS = frozenset({
    "deployment-stage", "deployment-map", "deployment-group", "deployment-prefix",
    "deployment-domain", "deployment-table", "deployment-notification", "deployment-workload", "deployment-inputs",
    "subscription-input", "tenant-input", "account-read", "account-match",
    "attachment-read", "attachment-type", "attachment-count", "attachment-coordinate",
    "attachment-client", "attachment-principal", "identity-read", "identity-match",
    "queue-read", "queue-match", "descriptor-selection", "descriptor-output",
    "descriptor-readback", "projection-unavailable",
})


class ProjectionFailure(BoundaryError):
    def __init__(self, category):
        self.category = category if category in PROJECTION_DIAGNOSTICS else "projection-unavailable"
        super().__init__(self.category)


@contextmanager
def projection_step(category):
    try:
        yield
    except ProjectionFailure:
        raise
    except (BoundaryError, ValueError, OSError, subprocess.TimeoutExpired, KeyError, TypeError):
        raise ProjectionFailure(category) from None


def checked_metadata(read, command, category):
    with projection_step(category):
        return read(command)


def guid(value):
    require(isinstance(value, str), "Invalid Identity resource identity.")
    try:
        parsed = UUID(value)
    except ValueError as exc:
        raise BoundaryError("Invalid Identity resource identity.") from exc
    require(parsed.int != 0, "Invalid Identity resource identity.")
    return str(parsed)


def workload_binding(stage, env, row, read=read_metadata):
    with projection_step("deployment-stage"):
        require(stage in ("test", "prod"), "Explicit hosted stage required.")
    with projection_step("subscription-input"):
        subscription = guid(env.get("AZURE_SUBSCRIPTION_ID"))
    with projection_step("tenant-input"):
        tenant = guid(env.get("AZURE_TENANT_ID"))
    account = checked_metadata(read, ["account", "show", "--query",
        "{id:id,tenantId:tenantId,environmentName:environmentName,state:state}"], "account-read")
    with projection_step("account-match"):
        require(isinstance(account, dict) and account.get("environmentName") == "AzureCloud"
                and account.get("state") == "Enabled" and guid(account.get("id")) == subscription
                and guid(account.get("tenantId")) == tenant, "Identity deployment account does not match.")
    client, _ = attached_workload(stage, subscription, row, read)
    verify_queue(stage, subscription, read)
    return client


def attached_workload(stage, subscription, row, read=read_metadata):
    resource_group = row["resourceGroup"]
    identity_name = "niobiumidentity-id-" + stage
    expected = (f"/subscriptions/{subscription}/resourceGroups/{resource_group}"
                f"/providers/Microsoft.ManagedIdentity/userAssignedIdentities/{identity_name}").lower()
    attached = checked_metadata(read, ["functionapp", "identity", "show", "--resource-group", resource_group,
                     "--name", row["functionApp"], "--subscription", subscription,
                     "--query", "{type:type,userAssignedIdentities:userAssignedIdentities}"], "attachment-read")
    # The unchanged function-app.bicep explicitly declares the existing
    # system-assigned identity AND one user-assigned identity. Microsoft.Web
    # serializes that identity type as "SystemAssigned, UserAssigned".
    # The system assignment is not a selectable delivery/workload credential.
    with projection_step("attachment-type"):
        require(isinstance(attached, dict) and attached.get("type") == "SystemAssigned, UserAssigned",
                "Identity Function identity type does not match its reviewed infrastructure.")
    with projection_step("attachment-count"):
        identities = attached.get("userAssignedIdentities")
        require(isinstance(identities, dict) and len(identities) == 1,
                "Identity Function does not have exactly one approved user-assigned identity.")
    with projection_step("attachment-coordinate"):
        path, credentials = next(iter(identities.items()))
        require(isinstance(path, str) and path.lower() == expected and isinstance(credentials, dict),
                "Identity Function attachment does not match its environment.")
    with projection_step("attachment-client"):
        client = guid(credentials.get("clientId"))
    with projection_step("attachment-principal"):
        principal = guid(credentials.get("principalId"))
    existing = checked_metadata(read, ["identity", "show", "--resource-group", resource_group,
                     "--name", identity_name, "--subscription", subscription,
                     "--query", "{id:id,clientId:clientId,principalId:principalId}"], "identity-read")
    with projection_step("identity-match"):
        require(isinstance(existing, dict) and isinstance(existing.get("id"), str)
                and existing["id"].lower() == expected and guid(existing.get("clientId")) == client
                and guid(existing.get("principalId")) == principal, "Identity workload binding does not match.")
    return client, principal


def verify_queue(stage, subscription, read=read_metadata):
    group = f"rg-niobium-notify-{stage}"
    namespace = notification_namespace_name(stage)
    scope = (f"/subscriptions/{subscription}/resourceGroups/{group}/providers/"
             f"Microsoft.ServiceBus/namespaces/{namespace}/queues/notifycommand")
    queue = checked_metadata(read, ["servicebus", "queue", "show", "--resource-group", group,
                             "--namespace-name", namespace, "--name", "notifycommand",
                             "--subscription", subscription, "--query", "{id:id,status:status}"], "queue-read")
    with projection_step("queue-match"):
        require(isinstance(queue, dict) and isinstance(queue.get("id"), str)
                and queue["id"].lower() == scope.lower() and queue.get("status") == "Active",
                "The expected Notification queue is missing, mismatched or inactive.")
    return scope
