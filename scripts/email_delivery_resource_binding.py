"""Read only existing non-secret management metadata for the packaged delivery authority."""
from uuid import UUID

from check_identity_environment import BoundaryError, require, read_metadata


def guid(value):
    require(isinstance(value, str), "Invalid Identity resource identity.")
    try:
        parsed = UUID(value)
    except ValueError as exc:
        raise BoundaryError("Invalid Identity resource identity.") from exc
    require(parsed.int != 0, "Invalid Identity resource identity.")
    return str(parsed)


def workload_binding(stage, env, row, read=read_metadata):
    require(stage in ("test", "prod"), "Explicit hosted stage required.")
    subscription = guid(env.get("AZURE_SUBSCRIPTION_ID"))
    tenant = guid(env.get("AZURE_TENANT_ID"))
    account = read(["account", "show", "--query", "{id:id,tenantId:tenantId,environmentName:environmentName,state:state}"])
    require(isinstance(account, dict) and account.get("environmentName") == "AzureCloud"
            and account.get("state") == "Enabled" and guid(account.get("id")) == subscription
            and guid(account.get("tenantId")) == tenant, "Identity deployment account does not match.")
    resource_group = row["resourceGroup"]
    identity_name = "niobiumidentity-id-" + stage
    expected = (f"/subscriptions/{subscription}/resourceGroups/{resource_group}"
                f"/providers/Microsoft.ManagedIdentity/userAssignedIdentities/{identity_name}").lower()
    attached = read(["functionapp", "identity", "show", "--resource-group", resource_group,
                     "--name", row["functionApp"], "--subscription", subscription,
                     "--query", "{type:type,userAssignedIdentities:userAssignedIdentities}"])
    require(isinstance(attached, dict) and attached.get("type") == "UserAssigned",
            "Identity Function does not have the existing sole user-assigned identity.")
    identities = attached.get("userAssignedIdentities")
    require(isinstance(identities, dict) and len(identities) == 1,
            "Identity Function does not have the existing sole user-assigned identity.")
    path, credentials = next(iter(identities.items()))
    require(isinstance(path, str) and path.lower() == expected and isinstance(credentials, dict),
            "Identity Function attachment does not match its environment.")
    client = guid(credentials.get("clientId"))
    principal = guid(credentials.get("principalId"))
    existing = read(["identity", "show", "--resource-group", resource_group,
                     "--name", identity_name, "--subscription", subscription,
                     "--query", "{id:id,clientId:clientId,principalId:principalId}"])
    require(isinstance(existing, dict) and isinstance(existing.get("id"), str)
            and existing["id"].lower() == expected and guid(existing.get("clientId")) == client
            and guid(existing.get("principalId")) == principal, "Identity workload binding does not match.")
    if stage == "prod":
        expected_queue = (f"/subscriptions/{subscription}/resourceGroups/rg-niobium-notify-prod"
                          "/providers/Microsoft.ServiceBus/namespaces/niobiumnotify-sb-prod/queues/notifycommand").lower()
        queue = read(["servicebus", "queue", "show", "--resource-group", "rg-niobium-notify-prod",
                      "--namespace-name", "niobiumnotify-sb-prod", "--name", "notifycommand",
                      "--subscription", subscription, "--query", "id"])
        require(isinstance(queue, str) and queue.lower() == expected_queue,
                "Existing production Notification queue does not match.")
    return client
