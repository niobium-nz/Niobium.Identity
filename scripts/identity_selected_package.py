"""Tier-bound selected package evidence. Never deploys, provisions or authenticates."""
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import struct
import subprocess
import sys
import zipfile
import zlib

from identity_release_receipt import MARKER_NAME, RECEIPT, marker as release_marker

from verify_identity_publish import (
    MAX_PACKAGE_BYTES, PublishError,
    decode_json, file_epoch, held_regular, require, sha256_file, verify_package_v2,
)

ROOT = Path(__file__).resolve().parents[1]
RETIRED_PROJECTION = "src/Niobium.Identity.API.Server/identity-email-delivery.generated.json"
RETIRED_RUNTIME = "identity-email-delivery.json"
CONTRACT = "identity-selected-package-v2"
MARKER = ".identity-selected-package-qualification.json"
PACKAGE = "identity.zip"
VERSION = "1.41.0"
# The public release tag is one unrelated extension commit ahead of its
# published Linux AMD64 executable's positively verified build commit.
COMMIT = "d277f37ccfe19749cae4b21bd72fc0fbf19c4f5c"
BINARY_SHA256 = "47280b59b6d3b34436f42b426ab1001e65244cca216be3f48248fba2013310ce"
SERVICE = "niobiumidentity"
MODE = "IDENTITY_SELECTED_PACKAGE_MODE"
REQUIRED_MODES = {"test-v2-required": "test", "prod-v2-required": "prod"}
DIRECTORY = "IDENTITY_SELECTED_PACKAGE_DIR"
BINARY = "IDENTITY_SELECTED_PACKAGE_AZD"
RECORD_LIMIT = 8192
BINARY_LIMIT = 512 * 1024 * 1024
MESSAGE = "Identity selected package qualification refused."


def check(condition):
    require(condition, MESSAGE)


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode("ascii")


def exact_path(value):
    path = Path(value)
    check(path.is_absolute() and path.resolve(strict=True) == path)
    return path


def absent(path):
    try:
        path.lstat()
    except FileNotFoundError:
        return True
    return False


def identity(path, maximum, mode=None, owner=False):
    with held_regular(path, maximum, mode) as (file, size):
        info = os.fstat(file.fileno())
        check(not owner or info.st_uid == os.getuid())
        return {"epoch": list(file_epoch(info)), "sha256": sha256_file(file, size)}


def private_directory(path):
    info = path.lstat()
    check(stat.S_ISDIR(info.st_mode) and stat.S_IMODE(info.st_mode) == 0o700
          and info.st_uid == os.getuid())
    # Directory timestamps change as the fixed records are created.
    return [info.st_dev, info.st_ino, info.st_mode, info.st_uid]


def read_record(path):
    with held_regular(path, RECORD_LIMIT, 0o600) as (file, size):
        check(os.fstat(file.fileno()).st_uid == os.getuid())
        raw = file.read(RECORD_LIMIT + 1)
        check(len(raw) == size)
        value = decode_json(raw, RECORD_LIMIT)
        check(type(value) is dict and canonical(value) == raw)
        return value


def write_record(path, value):
    raw = canonical(value)
    check(0 < len(raw) <= RECORD_LIMIT and absent(path))
    flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_NOFOLLOW", 0)
    with os.fdopen(os.open(path, flags, 0o600), "wb") as file:
        check(stat.S_IMODE(os.fstat(file.fileno()).st_mode) == 0o600)
        file.write(raw)
    check(read_record(path) == value)


def private_state(env):
    parent = exact_path(env["RUNNER_TEMP"])
    state = exact_path(env[DIRECTORY])
    check(state.parent == parent and state.name.startswith("identity-selected."))
    return state, private_directory(state)


def run_binding(root, env):
    result = subprocess.run(["git", "rev-parse", "--verify", "HEAD"], cwd=root,
                            capture_output=True, check=True, timeout=10)
    revision = result.stdout.decode("ascii").strip()
    check(re.fullmatch(r"[0-9a-f]{40}", revision) is not None)
    run, attempt = env["GITHUB_RUN_ID"], env["GITHUB_RUN_ATTEMPT"]
    job = env["GITHUB_JOB"]
    check(re.fullmatch(r"[1-9][0-9]{0,19}", run) is not None
          and re.fullmatch(r"[1-9][0-9]{0,9}", attempt) is not None
          and re.fullmatch(r"[A-Za-z0-9_-]{1,100}", job) is not None)
    return {"source": revision, "run": run, "attempt": attempt, "job": job, "service": SERVICE}


CLI_BINARY_UNSUPPORTED = "Identity selected package CLI executable digest is unsupported."
CLI_VERSION_OUTPUT_INVALID = "Identity selected package CLI version output is not canonical."
CLI_VERSION_UNSUPPORTED = "Identity selected package CLI version, commit or channel is unsupported."
CLI_PACKAGE_HELP_INVALID = "Identity selected package CLI package help output is invalid."
CLI_DEPLOY_HELP_INVALID = "Identity selected package CLI deploy help output is invalid."
CLI_PACKAGE_USAGE_MISSING = "Identity selected package CLI named package usage is unavailable."
CLI_DEPLOY_USAGE_MISSING = "Identity selected package CLI named deploy usage is unavailable."
CLI_OUTPUT_PATH_MISSING = "Identity selected package CLI --output-path option is unavailable."
CLI_FROM_PACKAGE_MISSING = "Identity selected package CLI --from-package option is unavailable."
CLI_VERSION_PROBE_FAILED = "Identity selected package CLI version probe failed."
CLI_PACKAGE_PROBE_FAILED = "Identity selected package CLI package help probe failed."
CLI_DEPLOY_PROBE_FAILED = "Identity selected package CLI deploy help probe failed."
SAFE_CLI_FAILURES = frozenset({
    CLI_BINARY_UNSUPPORTED, CLI_VERSION_OUTPUT_INVALID, CLI_VERSION_UNSUPPORTED, CLI_PACKAGE_HELP_INVALID,
    CLI_DEPLOY_HELP_INVALID, CLI_PACKAGE_USAGE_MISSING, CLI_DEPLOY_USAGE_MISSING,
    CLI_OUTPUT_PATH_MISSING, CLI_FROM_PACKAGE_MISSING, CLI_VERSION_PROBE_FAILED,
    CLI_PACKAGE_PROBE_FAILED, CLI_DEPLOY_PROBE_FAILED,
})


def validate_cli_version(version):
    # Emit only the bounded public canonical version contract, even when a
    # different installed release must be refused. Never print raw output.
    require(type(version) is bytes and 0 < len(version) <= 256, CLI_VERSION_OUTPUT_INVALID)
    match = re.fullmatch(
        rb"azd version ((?:0|[1-9][0-9]{0,3})\.(?:0|[1-9][0-9]{0,3})\.(?:0|[1-9][0-9]{0,3}))"
        rb"(-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?"
        rb" \(commit ([0-9a-f]{40})\) \((stable|daily)\)\n",
        version,
    )
    require(match is not None, CLI_VERSION_OUTPUT_INVALID)
    observed, prerelease, build, commit, channel = match.groups()
    require(prerelease is None or (len(prerelease) <= 65 and all(
        not part.isdigit() or len(part) == 1 or not part.startswith(b"0")
        for part in prerelease[1:].split(b".")
    )), CLI_VERSION_OUTPUT_INVALID)
    require(build is None or len(build) <= 65, CLI_VERSION_OUTPUT_INVALID)
    observed, commit, channel = (value.decode("ascii") for value in (observed, commit, channel))
    suffix = "; prerelease or build suffix present" if prerelease or build else ""
    # Version suffix labels may be arbitrary text; report presence, not contents.
    print(f"Identity installed azd version {observed}, commit {commit}, channel {channel}{suffix}.")
    require(prerelease is None and build is None and
            (observed, commit, channel) == (VERSION, COMMIT, "stable"), CLI_VERSION_UNSUPPORTED)


def validate_cli_help(content, command, flag, invalid, usage_missing, flag_missing):
    require(type(content) is bytes and 0 < len(content) <= 65536, invalid)
    try:
        text = content.decode("utf-8")
    except UnicodeError:
        raise PublishError(invalid) from None
    require(re.search(rf"(?m)^[ \t]*azd {command} <service> \[flags\][ \t]*$", text) is not None,
            usage_missing)
    require(re.search(rf"(?m)^[ \t]+{re.escape(flag)}[ \t]+string(?:[ \t]|$)", text) is not None,
            flag_missing)


def validate_cli(version, package_help, deploy_help):
    validate_cli_version(version)
    validate_cli_help(package_help, "package", "--output-path", CLI_PACKAGE_HELP_INVALID,
                      CLI_PACKAGE_USAGE_MISSING, CLI_OUTPUT_PATH_MISSING)
    validate_cli_help(deploy_help, "deploy", "--from-package", CLI_DEPLOY_HELP_INVALID,
                      CLI_DEPLOY_USAGE_MISSING, CLI_FROM_PACKAGE_MISSING)


def probe_cli(binary, state):
    # Only read-only, explicitly named version/help; no deployment or login.
    # Do not pass the workflow's provider environment to these commands.
    env = {"PATH": "/usr/bin:/bin", "HOME": str(state), "NO_COLOR": "1",
           "AZD_TELEMETRY_OPTOUT": "true"}
    def call(failure, *args):
        try:
            result = subprocess.run([str(binary), *args], cwd=state, env=env,
                                    capture_output=True, check=True, timeout=15)
        except (OSError, subprocess.SubprocessError):
            raise PublishError(failure) from None
        require(0 < len(result.stdout) <= 65536 and len(result.stderr) <= 65536, failure)
        return result.stdout
    # Refuse an unsupported release before probing its other commands.
    validate_cli_version(call(CLI_VERSION_PROBE_FAILED, "version"))
    validate_cli_help(call(CLI_PACKAGE_PROBE_FAILED, "package", "--help"),
                      "package", "--output-path", CLI_PACKAGE_HELP_INVALID,
                      CLI_PACKAGE_USAGE_MISSING, CLI_OUTPUT_PATH_MISSING)
    validate_cli_help(call(CLI_DEPLOY_PROBE_FAILED, "deploy", "--help"),
                      "deploy", "--from-package", CLI_DEPLOY_HELP_INVALID,
                      CLI_DEPLOY_USAGE_MISSING, CLI_FROM_PACKAGE_MISSING)

def required_mode(root, env, action):
    mode = env.get(MODE, "")
    marker = root / MARKER
    tier = REQUIRED_MODES.get(mode)
    if tier is not None:
        check(env.get("AZURE_ENV_NAME") == tier and env.get("GITHUB_JOB") == tier)
        check(tier != "prod" or env.get("GITHUB_REF") == "refs/heads/main")
        return tier
    check(mode == "")
    # Only an ordinary unqualified developer hook with no selected-package
    # or GitHub run context may skip this evidence. Neither hosted tier may
    # silently use a legacy mode, even if its hook lost every marker field.
    check(absent(marker) and not env.get(DIRECTORY) and not env.get(BINARY))
    check(not any(env.get(key) for key in ("GITHUB_ACTIONS", "GITHUB_RUN_ID", "GITHUB_JOB", "GITHUB_RUN_ATTEMPT")))
    check(action in ("project-predeploy", "service-predeploy"))
    return None


def prepare(root, env, *, binding=run_binding, probe=probe_cli):
    tier = required_mode(root, env, "prepare")
    check(tier is not None)
    state, directory = private_state(env)
    marker = root / MARKER
    check(absent(marker) and not any(state.iterdir()))
    binary = exact_path(env[BINARY])
    before = identity(binary, BINARY_LIMIT)
    check(stat.S_IMODE(before["epoch"][2]) & 0o111 != 0)
    print(f"Identity installed azd executable SHA256 {before['sha256']}.")
    require(before["sha256"] == BINARY_SHA256, CLI_BINARY_UNSUPPORTED)
    probe(binary, state)
    check(identity(binary, BINARY_LIMIT) == before and private_directory(state) == directory
          and absent(state / PACKAGE) and absent(state / "prepared.json"))
    context = {"contract": CONTRACT, "binding": binding(root, env), "tier": tier, "directory": directory, "state": str(state),
               "binary": str(binary), "binaryIdentity": before, "version": VERSION, "commit": COMMIT}
    marker_path = state / MARKER_NAME
    flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_NOFOLLOW", 0)
    with os.fdopen(os.open(marker_path, flags, 0o600), "wb") as file:
        # Nonsecret marker is readable by the packaged worker; its input
        # remains under the exact 0700 owner-private state directory.
        os.fchmod(file.fileno(), 0o644)
        file.write(release_marker(context["binding"], context["tier"]).encode("ascii"))
    check(identity(marker_path, 64, 0o644, owner=True)["sha256"] ==
          hashlib.sha256(release_marker(context["binding"], context["tier"]).encode("ascii")).hexdigest())
    write_record(state / "prepared.json", context)
    write_record(marker, context)
    print(f"Identity selected package CLI {VERSION} commit {COMMIT}, SHA256 {before['sha256']}; required flags verified.")
    run = context["binding"]
    print(f"Identity selected package source {run['source']}, run {run['run']}, attempt {run['attempt']}, "
          f"job {run['job']}, service {run['service']}, tier {tier}.")


def context_for(root, env, *, binding=run_binding):
    tier = required_mode(root, env, "context")
    check(tier is not None)
    state, directory = private_state(env)
    context = read_record(root / MARKER)
    check(context == read_record(state / "prepared.json")
          and set(context) == {"contract", "binding", "tier", "directory", "state", "binary", "binaryIdentity", "version", "commit"})
    check(context["contract"] == CONTRACT and context["tier"] == tier and context["binding"] == binding(root, env) and context["directory"] == directory
          and context["state"] == str(state) and context["version"] == VERSION and context["commit"] == COMMIT)
    binary = exact_path(env[BINARY])
    check(context["binary"] == str(binary) and context["binaryIdentity"]["sha256"] == BINARY_SHA256
          and identity(binary, BINARY_LIMIT) == context["binaryIdentity"])
    return state, context


def selection_for(root, state, context, existing=None):
    package = state / PACKAGE
    # Reject stale v1 source projection, including a case alias or symlink,
    # rather than quietly accepting a package from the previous contract.
    server = root / RETIRED_PROJECTION
    check(absent(server) and (not server.parent.exists() or all(
        entry.name.casefold() not in (server.name.casefold(), RETIRED_RUNTIME) for entry in server.parent.iterdir())))
    release = release_marker(context["binding"], context["tier"])
    check(identity(state / MARKER_NAME, 64, 0o644, owner=True)["sha256"] ==
          hashlib.sha256(release.encode("ascii")).hexdigest())
    selected = {
        "contract": CONTRACT,
        "releaseMarker": release,
        "contextSha256": hashlib.sha256(canonical(context)).hexdigest(),
        "package": identity(package, MAX_PACKAGE_BYTES, owner=True),
    }
    check(not stat.S_IMODE(selected["package"]["epoch"][2]) & 0o022)
    if existing is not None:
        check(selected == existing)
    verify_package_v2(package, selected["package"]["sha256"], release)
    check(identity(package, MAX_PACKAGE_BYTES, owner=True) == selected["package"])
    return selected


PHASES = ("workflow-predeploy", "project-predeploy", "service-predeploy", "complete")


def selected_phase(root, env, action, *, binding=run_binding):
    if not required_mode(root, env, action):
        return
    state, context = context_for(root, env, binding=binding)
    if action == "select":
        check(all(absent(state / f"{phase}.json") for phase in ("selection", *PHASES)))
        selected = selection_for(root, state, context)
        write_record(state / "selection.json", selected)
        receipt = hashlib.sha256(canonical(selected)).hexdigest()
        print(f"Identity exact selected package SHA256 {selected['package']['sha256']}; "
              f"bytes {selected['package']['epoch'][3]}; contract {CONTRACT}; "
              f"selection receipt SHA256 {receipt}.")
        return
    check(action in PHASES)
    selected = read_record(state / "selection.json")
    check(selection_for(root, state, context, selected) == selected)
    index = PHASES.index(action)
    phase_record = {"selectionSha256": hashlib.sha256(canonical(selected)).hexdigest()}
    for prior in PHASES[:index]:
        check(read_record(state / f"{prior}.json") == {**phase_record, "phase": prior})
    for later in PHASES[index:]:
        check(absent(state / f"{later}.json"))
    write_record(state / f"{action}.json", {**phase_record, "phase": action})
    print(f"Identity selected package {action} verified SHA256 {selected['package']['sha256']}; "
          f"selection receipt SHA256 {phase_record['selectionSha256']}.")


def export_deployment_receipt(root, env, *, binding=run_binding):
    # Only the exact owning TEST workflow can export a categorical receipt
    # after the existing successful package phase and workflow checks.
    state, context = context_for(root, env, binding=binding)
    check(context["tier"] == "test" and env.get("GITHUB_REPOSITORY") == "niobium-nz/Niobium.Identity"
          and env.get("GITHUB_SHA") == context["binding"]["source"])
    selected = read_record(state / "selection.json")
    check(selection_for(root, state, context, selected) == selected)
    digest = hashlib.sha256(canonical(selected)).hexdigest()
    for phase in PHASES:
        check(not absent(state / f"{phase}.json"))
        check(read_record(state / f"{phase}.json") == {"selectionSha256": digest, "phase": phase})
    value = {"contract": RECEIPT, "tier": "test", **context["binding"],
             "packageSha256": selected["package"]["sha256"],
             "releaseMarker": selected["releaseMarker"]}
    write_record(exact_path(env["RUNNER_TEMP"]) / "identity-v2-deployment-receipt.json", value)


def cleanup(root, env, *, binding=run_binding):
    # Only remove the owned fixed checkout marker. The private runner-temp
    # directory is not uploaded; ordinary hosted runner cleanup owns it.
    # Do not broadly delete a path after a refusal.
    marker = root / MARKER
    if absent(marker):
        return
    check(required_mode(root, env, "cleanup"))
    _, context = context_for(root, env, binding=binding)
    check(read_record(marker) == context)
    marker.unlink()


def main():
    try:
        check(len(sys.argv) == 2)
        action = sys.argv[1]
        if action == "prepare":
            prepare(ROOT, os.environ)
        elif action == "export-deployment-receipt":
            export_deployment_receipt(ROOT, os.environ)
        elif action == "cleanup":
            cleanup(ROOT, os.environ)
        else:
            check(action in ("select", *PHASES))
            selected_phase(ROOT, os.environ, action)
    except PublishError as exc:
        message = str(exc)
        sys.exit(message if message in SAFE_CLI_FAILURES else MESSAGE)
    except (OSError, ValueError, TypeError, KeyError, AttributeError, RuntimeError,
            subprocess.SubprocessError, UnicodeError, struct.error, zlib.error,
            zipfile.BadZipFile, zipfile.LargeZipFile):
        sys.exit(MESSAGE)


if __name__ == "__main__":
    main()
