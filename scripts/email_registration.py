"""Project explicit public email registrations and verify their deployed references without resolving secrets."""
import json
import os
import subprocess
import sys

from check_identity_environment import BoundaryError, POLICY, check_plan, require
from profile_grants import guid

APPS = "EMAIL_REGISTRATION_APP_IDS"
NAMES = ("IDENTITYAPIOPTIONS__SELFREGISTRATION", "IDENTITYAPIOPTIONS__EMAILCODEKEY")


def settings(env):
    raw = env.get(APPS) or ""
    if not raw:
        return {}
    stage = env.get("AZURE_ENV_NAME")
    require(stage in ("test", "prod"), "Missing Identity tier.")
    apps = [guid(item.strip(), APPS) for item in raw.split(",")]
    require(len(apps) <= 100 and len(set(apps)) == len(apps), "Invalid email application list.")
    return {
        **{NAMES[0] + f"APPS__{i}": app for i, app in enumerate(apps)},
        NAMES[0] + "LIMITPERMINUTE": "30",
        NAMES[1]: f"@Microsoft.KeyVault(SecretUri=https://niobiumidentity-kv-{stage}.vault.azure.net/secrets/EMAIL-VERIFICATION-KEY/)",
    }


def project(env):
    for key in env:
        field = key.upper().replace(":", "__")
        require(not any(field.startswith(("APPSETTING_" + name, "APPSETTING_KV_" + name)) for name in NAMES),
                "Unexpected email registration setting.")
    return "\n".join(f"APPSETTING_{key}={value}" for key, value in settings(env).items())


def verify(env, run=subprocess.run):
    policy = json.loads(POLICY.read_text())
    stage = env["AZURE_ENV_NAME"]
    require(stage in policy, "Unknown Identity tier.")
    row = check_plan(stage, env, policy)
    expected = settings(env)

    def read(query):
        result = run(["az", "functionapp", "config", "appsettings", "list",
                      "--name", row["functionApp"], "--resource-group", row["resourceGroup"],
                      "--only-show-errors", "--output", "json", "--query", query],
                     capture_output=True, check=False, timeout=60)
        require(result.returncode == 0, "Cannot verify email registration.")
        values = json.loads(result.stdout)
        require(isinstance(values, list), "Invalid email registration settings.")
        return values

    mismatch = "Email registration differs. Check this environment and rerun with force_provision."
    names = [name for name in read("[].name") if name.upper().replace(":", "__").startswith(NAMES)]
    require(sorted(names) == sorted(expected), mismatch)
    if expected:
        query = " || ".join(f"starts_with(name, '{prefix}')" for prefix in NAMES)
        items = read("[?" + query + "].{name:name,value:value}")
        require(len(items) == len(expected) and {i["name"]: i["value"] for i in items} == expected, mismatch)


if __name__ == "__main__":
    try:
        if sys.argv[1:] == ["--verify"]:
            verify(os.environ)
        elif not sys.argv[1:]:
            print(project(os.environ))
        else:
            raise BoundaryError("Unexpected arguments.")
    except BoundaryError as error:
        sys.exit(str(error))
    except (OSError, TypeError, ValueError, AttributeError, KeyError, subprocess.TimeoutExpired):
        sys.exit("Could not validate email registration.")
