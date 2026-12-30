"""Select the reviewed non-secret email delivery descriptor for the code package only."""
import argparse
import json
import os
from pathlib import Path
import stat
import tempfile
import subprocess

from check_identity_environment import (
    BoundaryError, check_plan, verify_workload_settings, TABLE_MISMATCH, NOTIFICATION_MISMATCH,
)
from email_delivery_resource_binding import ProjectionFailure, guid, projection_step, workload_binding

ROOT = Path(__file__).resolve().parents[1]
POLICY = ROOT / "config" / "identity-profile-environments.json"
DESCRIPTORS = ROOT / "config" / "email-delivery"
OUTPUT = ROOT / "src" / "Niobium.Identity.API.Server" / "identity-email-delivery.generated.json"
DESCRIPTOR_MODE = 0o644


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise BoundaryError("Ambiguous email delivery descriptor.")
        result[key] = value
    return result


def deployment_plan(stage, env, policy):
    if stage not in ("test", "prod"):
        raise ProjectionFailure("deployment-stage")
    # The existing plan checker uses fixed messages; translate only these
    # exact known categories, never print an arbitrary exception value.
    categories = {
        "Unexpected Identity deployment environment.": "deployment-stage",
        "Unexpected Identity resource group.": "deployment-group",
        "Unexpected Identity resource prefix.": "deployment-prefix",
        "Incorrect Identity custom domain for this environment.": "deployment-domain",
        "Table routing is owned by infrastructure.": "deployment-table",
        "Notification routing is owned by infrastructure.": "deployment-notification",
    }
    with projection_step("deployment-inputs"):
        try:
            return check_plan(stage, env, policy)
        except BoundaryError as exc:
            raise ProjectionFailure(categories.get(str(exc), "deployment-inputs")) from None


def selected(stage, env, policy, descriptor_dir, workload_client_id):
    deployment_plan(stage, env, policy)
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
    with projection_step("descriptor-selection"):
        raw = selected(stage, env, policy, descriptor_dir, workload_client_id)
    if verify:
        if output.is_symlink() or not output.is_file() or output.stat().st_size != len(raw) or output.read_bytes() != raw:
            raise BoundaryError("Projected email delivery descriptor does not match the current deployment.")
        if os.name == "posix" and stat.S_IMODE(output.stat().st_mode) != DESCRIPTOR_MODE:
            raise BoundaryError("Projected non-secret descriptor is not readable by the hosted worker.")
        return
    # Each packaging attempt projects the current selection rather than reusing a previous tier.
    # This is only a small non-secret file in the isolated build worktree.
    temp = None
    try:
        with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as stream:
            temp = Path(stream.name)
            stream.write(raw)
            stream.flush()
            # NamedTemporaryFile starts as 0600. This is deliberately the
            # one non-secret deployment descriptor: the published file is
            # read by the Azure worker under a different Unix account.
            if os.name == "posix":
                os.fchmod(stream.fileno(), DESCRIPTOR_MODE)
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
        with projection_step("deployment-map"):
            policy = json.loads(POLICY.read_text())
        row = deployment_plan(stage, os.environ, policy)
        client_id = workload_binding(stage, os.environ, row)
        # Packaging precedes provisioning. Only the existing post-provision/
        # skipped-provision predeploy path may require the newly staged settings.
        if args.verify:
            with projection_step("deployment-workload"):
                try:
                    verify_workload_settings(stage, row, client_id)
                except BoundaryError as exc:
                    category = {TABLE_MISMATCH: "deployment-table", NOTIFICATION_MISMATCH: "deployment-notification"}
                    raise ProjectionFailure(category.get(str(exc), "deployment-workload")) from None
        with projection_step("descriptor-readback" if args.verify else "descriptor-output"):
            project(stage, os.environ, policy, DESCRIPTORS, OUTPUT, client_id, args.verify)
    except ProjectionFailure as exc:
        parser.exit(1, f"Identity email delivery projection failed ({exc.category}).\n")
    except (BoundaryError, ValueError, OSError, subprocess.TimeoutExpired, KeyError, TypeError):
        parser.exit(1, "Identity email delivery projection failed (projection-unavailable).\n")
    print(f"Identity {stage} non-secret email delivery descriptor {'verified' if args.verify else 'projected'}.")


if __name__ == "__main__":
    main()
