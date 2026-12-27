"""Select the reviewed non-secret email delivery descriptor for the code package only."""
import argparse
import json
import os
from pathlib import Path
import tempfile
import subprocess

from check_identity_environment import BoundaryError, check_plan
from email_delivery_resource_binding import guid, workload_binding

ROOT = Path(__file__).resolve().parents[1]
POLICY = ROOT / "config" / "identity-profile-environments.json"
DESCRIPTORS = ROOT / "config" / "email-delivery"
OUTPUT = ROOT / "src" / "Niobium.Identity.API.Server" / "identity-email-delivery.generated.json"


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise BoundaryError("Ambiguous email delivery descriptor.")
        result[key] = value
    return result


def selected(stage, env, policy, descriptor_dir, workload_client_id):
    if stage not in ("test", "prod"):
        raise BoundaryError("Identity email deployment needs an explicit hosted stage.")
    check_plan(stage, env, policy)
    raw = (descriptor_dir / (stage + ".json")).read_bytes()
    if not 0 < len(raw) <= 1024:
        raise BoundaryError("Invalid email delivery descriptor.")
    value = json.loads(raw, object_pairs_hook=unique)
    expected = {
        "test": {"stage": "test", "mode": "operator-assisted", "namespace": None},
        "prod": {"stage": "prod", "mode": "check-mailbox", "namespace": "niobiumnotify-sb-prod.servicebus.windows.net"},
    }[stage]
    if value != expected:
        raise BoundaryError("Email delivery descriptor conflicts with the approved deployment.")
    value["workloadClientId"] = guid(workload_client_id)
    return (json.dumps(value, separators=(",", ":")) + "\n").encode("utf-8")


def project(stage, env, policy, descriptor_dir, output, workload_client_id, verify=False):
    raw = selected(stage, env, policy, descriptor_dir, workload_client_id)
    if verify:
        if output.is_symlink() or not output.is_file() or output.stat().st_size != len(raw) or output.read_bytes() != raw:
            raise BoundaryError("Projected email delivery descriptor does not match the current deployment.")
        return
    # Each packaging attempt projects the current selection rather than reusing a previous tier.
    # This is only a small non-secret file in the isolated build worktree.
    temp = None
    try:
        with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as stream:
            temp = Path(stream.name)
            stream.write(raw)
        os.replace(temp, output)
        temp = None
    finally:
        if temp is not None:
            temp.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--verify", action="store_true")
    args = parser.parse_args()
    try:
        stage = os.environ.get("AZURE_ENV_NAME")
        policy = json.loads(POLICY.read_text())
        row = check_plan(stage, os.environ, policy) if stage in ("test", "prod") else None
        if row is None:
            raise BoundaryError("Explicit hosted stage required.")
        client_id = workload_binding(stage, os.environ, row)
        project(stage, os.environ, policy, DESCRIPTORS, OUTPUT, client_id, args.verify)
    except (BoundaryError, ValueError, OSError, subprocess.TimeoutExpired):
        parser.exit(1, "Identity email delivery projection failed.\n")
    print(f"Identity {stage} non-secret email delivery descriptor {'verified' if args.verify else 'projected'}.")


if __name__ == "__main__":
    main()
