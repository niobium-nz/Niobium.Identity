"""Check the actual hosted publish output's fixed public HTTP trigger contract."""
import json
import os
import stat
from pathlib import Path
import sys

from project_email_delivery import DESCRIPTOR_MODE


class PublishError(ValueError):
    pass


def require(condition, message="Identity publish route metadata mismatch."):
    if not condition:
        raise PublishError(message)


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result)
        result[key] = value
    return result


def read_json(path, maximum=65536):
    with path.open("rb") as file:
        raw = file.read(maximum + 1)
    require(0 < len(raw) <= maximum)
    return json.loads(raw, object_pairs_hook=unique_object)


def verify(directory):
    descriptor = directory / "identity-email-delivery.json"
    require(not descriptor.is_symlink() and descriptor.is_file() and 0 < descriptor.stat().st_size <= 1024
            and (os.name != "posix" or stat.S_IMODE(descriptor.stat().st_mode) == DESCRIPTOR_MODE),
            "Identity publish non-secret descriptor is absent or unreadable by the worker.")
    host = read_json(directory / "host.json")
    require(isinstance(host, dict) and host.get("version") == "2.0")
    extensions = host.get("extensions")
    require(isinstance(extensions, dict) and isinstance(extensions.get("http"), dict))
    require(extensions["http"].get("routePrefix") == "")
    worker_data = read_json(directory / "worker.config.json")
    require(isinstance(worker_data, dict) and isinstance(worker_data.get("description"), dict))
    worker = worker_data["description"]
    require(worker.get("language") == "dotnet-isolated"
            and worker.get("defaultWorkerPath") == "Niobium.Identity.API.Server.dll"
            and worker.get("workerIndexing") == "true")
    assembly = directory / "Niobium.Identity.API.Server.dll"
    require(assembly.is_file() and assembly.stat().st_size > 0)
    functions = read_json(directory / "functions.metadata")
    require(isinstance(functions, list) and 0 < len(functions) <= 64)
    require(all(isinstance(row, dict) and isinstance(row.get("name"), str) for row in functions))
    names = [row["name"] for row in functions]
    require(len(names) == len(set(names)))
    require({"Authenticate", "EmailChallenges", "GetProfile", "SetProfile"}.issubset(names))
    challenge = next(row for row in functions if row["name"] == "EmailChallenges")
    require(challenge.get("language") == "dotnet-isolated"
            and challenge.get("scriptFile") == "Niobium.Identity.API.Server.dll"
            and challenge.get("entryPoint") == "Niobium.Identity.API.Server.EmailChallenges.RunAsync")
    bindings = challenge.get("bindings")
    require(isinstance(bindings, list) and all(isinstance(row, dict) for row in bindings))
    triggers = [row for row in bindings if row.get("type") == "httpTrigger"]
    require(len(triggers) == 1)
    trigger = triggers[0]
    require(trigger.get("direction") == "In" and trigger.get("authLevel") == "Anonymous"
            and trigger.get("methods") == ["post"]
            and trigger.get("route") == "applications/{application:guid}/email-challenges")


def main():
    try:
        require(len(sys.argv) == 2)
        verify(Path(sys.argv[1]))
    except PublishError as exc:
        sys.exit(str(exc))
    except (ValueError, TypeError, KeyError, AttributeError, OSError, StopIteration, RecursionError):
        sys.exit("Identity publish route metadata mismatch.")
    print("Verified Identity publish descriptor readability, host prefix, worker index and four required function entries.")


if __name__ == "__main__":
    main()
