"""Fail closed before Identity provisioning/publication. Never print settings or access Table data."""
import argparse
import json
import os
from pathlib import Path
import subprocess

POLICY = Path(__file__).resolve().parents[1] / "config" / "identity-profile-environments.json"


class BoundaryError(ValueError):
    pass


def require(condition, message):
    if not condition:
        raise BoundaryError(message)


# Bicep supplies these settings. Reject aliases while the original names are visible.
TABLE_URI = "AzureWebJobsStorage__tableServiceUri"
TABLE_CLIENT = "AzureWebJobsStorage__clientId"
TABLE_CREDENTIAL = "AzureWebJobsStorage__credential"
TABLE_SETTINGS = {name.upper() for name in (
    TABLE_URI, TABLE_CLIENT, TABLE_CREDENTIAL, "StorageTableOptions__FullyQualifiedDomainName",
    "StorageTableOptions__EnableInteractiveIdentity")}


def check_plan(stage, env, policy):
    row = policy[stage]
    require(env.get("AZURE_ENV_NAME") == stage, "Unexpected Identity deployment environment.")
    require(env.get("AZURE_RESOURCE_GROUP") == row["resourceGroup"], "Unexpected Identity resource group.")
    require(env.get("APP_SHORT_NAME", "niobiumidentity") == "niobiumidentity", "Unexpected Identity resource prefix.")
    require(env.get("CUSTOM_DOMAIN_NAME", "").lower() == row["publicHost"], "Incorrect Identity custom domain for this environment.")
    for name in env:
        key = name.upper().replace(":", "__")
        for prefix in ("APPSETTING_", "APPSETTING_KV_"):
            require(not key.startswith(prefix) or key[len(prefix):] not in TABLE_SETTINGS,
                    "Table routing is owned by infrastructure.")
    return row


def read_metadata(command):
    result = subprocess.run(["az", *command, "--output", "json", "--only-show-errors"], capture_output=True,
                            timeout=60, check=False)
    require(result.returncode == 0, "Cannot verify the Identity deployment resources.")
    try:
        return json.loads(result.stdout)
    except ValueError as exc:
        raise BoundaryError("Invalid Azure metadata response.") from exc


def verify_table_settings(row, client, read=read_metadata):
    # The predeploy hook has already checked the subscription and obtained the
    # attached workload GUID. Project names and matching names in one snapshot.
    endpoint = "https://" + row["dataAccount"] + ".table.core.windows.net"
    query = ("{names:[].name, matched:[?"
             f"(name=='{TABLE_URI}' && (value=='{endpoint}' || value=='{endpoint}/')) || "
             f"(name=='{TABLE_CLIENT}' && value=='{client}') || "
             f"(name=='{TABLE_CREDENTIAL}' && value=='managedidentity')].name}}")
    data = read(["functionapp", "config", "appsettings", "list", "--resource-group", row["resourceGroup"],
                 "--name", row["functionApp"], "--query", query])
    mismatch = "Identity Table settings differ from the deployment. Check provisioning."
    require(isinstance(data, dict) and all(isinstance(data.get(k), list)
            and all(isinstance(n, str) for n in data[k]) for k in ("names", "matched")), mismatch)
    names = [n for n in data["names"] if n.upper().replace(":", "__") in TABLE_SETTINGS]
    require(sorted(names) == sorted(data["matched"]) == sorted([TABLE_URI, TABLE_CLIENT, TABLE_CREDENTIAL]), mismatch)


def check_resources(stage, row, policy, read=read_metadata):
    # Deliberately use ARM metadata APIs, not appsettings/list, Storage listKeys or a data-plane request.
    hosts = read(["functionapp", "config", "hostname", "list", "--resource-group", row["resourceGroup"],
                  "--webapp-name", row["functionApp"], "--query", "[].name"])
    require(isinstance(hosts, list) and all(isinstance(h, str) for h in hosts), "Invalid Identity hostname metadata.")
    hosts = {h.lower() for h in hosts}
    require(row["publicHost"] in hosts, "Expected Identity hostname is not bound to this app.")
    require(not any(p["publicHost"] in hosts for e, p in policy.items() if e != stage),
            "A different environment's Identity hostname is bound to this app.")
    endpoint = read(["storage", "account", "show", "--resource-group", row["resourceGroup"],
                     "--name", row["dataAccount"], "--query", "primaryEndpoints.table"])
    host = row["dataAccount"] + ".table.core.windows.net"
    require(isinstance(endpoint, str) and endpoint.lower() in ("https://" + host, "https://" + host + "/"),
            "The application data account is missing its expected Table endpoint.")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("stage", choices=["test", "prod"])
    parser.add_argument("--verify-resources", action="store_true", help="read back deployed resource metadata before code publication")
    args = parser.parse_args()
    policy = json.loads(POLICY.read_text())
    try:
        row = check_plan(args.stage, os.environ, policy)
        if args.verify_resources:
            check_resources(args.stage, row, policy)
    except (BoundaryError, subprocess.TimeoutExpired, OSError) as exc:
        parser.exit(1, f"Identity isolation check failed: {exc if isinstance(exc, BoundaryError) else 'metadata check unavailable'}\n")
    print(f"Identity {args.stage} {'deployment resources' if args.verify_resources else 'deployment inputs'} verified.")


if __name__ == "__main__":
    main()
