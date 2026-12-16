"""Validate the complete Profile policy and verify its app settings without logging values."""
import json
import os
import re
import subprocess
import sys
import uuid

from check_identity_environment import BoundaryError, POLICY, check_plan, require

PREFIX = "IDENTITYAPIOPTIONS__PROFILEWORKLOADCLIENTS"
CLIENT = "PROFILE_APP_CLIENT_ID"
APP = "PROFILE_APP_ID"
READ = "PROFILE_APP_CAN_READ"
WRITE = "PROFILE_APP_CAN_WRITE"
ROLE = "PROFILE_APP_REQUIRED_ROLE"


def guid(value, field):
    try:
        identifier = uuid.UUID(value) if isinstance(value, str) else None
    except ValueError:
        identifier = None
    require(identifier and identifier.int and str(identifier) == value.lower(), f"Missing or invalid {field}.")
    return str(identifier)


def flag(env, name, default):
    value = env.get(name) or default
    require(value in ("true", "false"), f"Invalid {name}.")
    return value == "true"


def settings(env):
    client = guid(env.get(CLIENT), CLIENT)
    apps = [guid(value.strip(), APP) for value in (env.get(APP) or "").split(",")]
    require(len(set(apps)) == len(apps), f"Duplicate {APP} for {CLIENT}.")
    read = flag(env, READ, "true")
    write = flag(env, WRITE, "true")
    require(read or write, f"Grant must specify {READ} or {WRITE}.")
    role = env.get(ROLE)
    if role:
        require(re.fullmatch(r"[A-Za-z0-9_.:-]{1,120}", role), f"Invalid {ROLE}.")

    # One service identity, one explicit runtime entry for each registered app.
    projected = {}
    for index, app in enumerate(apps):
        prefix = f"{PREFIX}__{index}__"
        projected[prefix + "CLIENTID"] = client
        projected[prefix + "PROFILETENANTS__0"] = app
        projected[prefix + "CANREAD"] = str(read).lower()
        projected[prefix + "CANWRITE"] = str(write).lower()
        if role:
            projected[prefix + "REQUIREDROLE"] = role
    return projected


def project(env):
    projected = settings(env)
    # Never combine indexed inputs from a second source with the reviewed policy.
    for key in env:
        canonical = key.upper().replace(":", "__")
        require(not canonical.startswith(("APPSETTING_" + PREFIX, "APPSETTING_KV_" + PREFIX)),
                "Unexpected Profile grant app setting.")
    return "\n".join(f"APPSETTING_{key}={value}" for key, value in projected.items())


def verify(env, run=subprocess.run):
    stage = env["AZURE_ENV_NAME"]
    policy = json.loads(POLICY.read_text())
    require(stage in policy, "Unknown deployment environment.")
    row = check_plan(stage, env, policy)
    expected = settings(env)
    # Check only the grant namespace. Never log CLI output, stderr or the grant values.
    def read(query):
        result = run(["az", "functionapp", "config", "appsettings", "list",
                      "--resource-group", row["resourceGroup"], "--name", row["functionApp"],
                      "--only-show-errors", "--output", "json", "--query", query],
                     capture_output=True, timeout=90, check=False)
        require(result.returncode == 0, "Could not verify deployed Profile grants.")
        data = json.loads(result.stdout)
        require(isinstance(data, list), "Invalid Profile grant readback.")
        return data

    # ASP.NET configuration keys are case insensitive. Catch any stale index or alias,
    # even one that would not match the case-sensitive, value-filtering CLI query.
    names = [name for name in read("[].name") if name.upper().replace(":", "__").startswith(PREFIX)]
    mismatch = "Profile grants differ. Check this environment and rerun with force_provision."
    require(sorted(names) == sorted(expected), mismatch)
    entries = read("[?starts_with(name, '" + PREFIX + "')].{name:name,value:value}")
    actual = {}
    for item in entries:
        name = item["name"].upper().replace(":", "__")
        require(name not in actual, "Ambiguous deployed Profile grant.")
        actual[name] = item["value"]
    require(actual == expected, mismatch)


def main():
    if sys.argv[1:] == ["--verify"]:
        verify(os.environ)
        print("Verified the full set of Profile app grants.")
    elif not sys.argv[1:]:
        print(project(os.environ))
    else:
        raise BoundaryError("Unexpected arguments.")


if __name__ == "__main__":
    try:
        main()
    except BoundaryError as error:
        sys.exit(str(error))
    except (ValueError, KeyError, AttributeError, OSError, TypeError, subprocess.TimeoutExpired):
        sys.exit("Could not validate Profile grants.")
