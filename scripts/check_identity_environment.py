"""Fail closed before Identity provisioning/publication. No credentials, app settings or Table rows are fetched."""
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


def check_plan(stage, env, policy):
    row = policy[stage]
    require(env.get("AZURE_ENV_NAME") == stage, "Unexpected Identity deployment environment.")
    require(env.get("AZURE_RESOURCE_GROUP") == row["resourceGroup"], "Unexpected Identity resource group.")
    require(env.get("APP_SHORT_NAME", "niobiumidentity") == "niobiumidentity", "Unexpected Identity resource prefix.")
    require(env.get("CUSTOM_DOMAIN_NAME", "").lower() == row["publicHost"], "Incorrect Identity custom domain for this environment.")
    # Provisioning hooks project APPSETTING_ into Function app configuration. Never resolve Key Vault
    # references for routing checks, or inspect/echo other settings. The effective worker checks again.
    host = row["dataAccount"] + ".table.core.windows.net"
    for key in ("STORAGETABLEOPTIONS__FULLYQUALIFIEDDOMAINNAME", "AZUREWEBJOBSSTORAGE__TABLESERVICEURI"):
        names = [n for n in env if n.upper().replace(":", "__") == "APPSETTING_" + key]
        require(not any(n.upper().replace(":", "__") == "APPSETTING_KV_" + key for n in env),
                "Table endpoints must not depend on unresolved Key Vault references.")
        require(len(names) <= 1, "Ambiguous projected Table configuration.")
        if names:
            name = names[0]
            valid = ["https://" + host, "https://" + host + "/"]
            if key.startswith("STORAGETABLEOPTIONS"):
                valid.append(host)
            require(env[name].lower() in valid, "Incorrect projected Table endpoint for this environment.")
    return row


def read_metadata(command):
    result = subprocess.run(["az", *command, "--output", "json", "--only-show-errors"], capture_output=True,
                            timeout=60, check=False)
    require(result.returncode == 0, "Cannot verify the Identity deployment resources.")
    try:
        return json.loads(result.stdout)
    except ValueError as exc:
        raise BoundaryError("Invalid Azure metadata response.") from exc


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
