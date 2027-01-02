"""Verify ordinary same-tier workload bindings before deployment. No generated package descriptor."""
import argparse
import json
import os
from pathlib import Path
import subprocess

from check_identity_environment import (
    BoundaryError, check_plan, verify_workload_settings, TABLE_MISMATCH, NOTIFICATION_MISMATCH,
)
from email_delivery_resource_binding import ProjectionFailure, projection_step, workload_binding

POLICY = Path(__file__).resolve().parents[1] / "config" / "identity-profile-environments.json"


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



def verify(stage, env, policy, bind=workload_binding, settings=verify_workload_settings):
    row = deployment_plan(stage, env, policy)
    client = bind(stage, env, row)
    with projection_step("deployment-workload"):
        try:
            settings(stage, row, client)
        except BoundaryError as exc:
            category = {TABLE_MISMATCH: "deployment-table", NOTIFICATION_MISMATCH: "deployment-notification"}
            raise ProjectionFailure(category.get(str(exc), "deployment-workload")) from None


def main():
    parser = argparse.ArgumentParser()
    parser.parse_args()
    try:
        stage = os.environ.get("AZURE_ENV_NAME")
        with projection_step("deployment-map"):
            policy = json.loads(POLICY.read_text())
        verify(stage, os.environ, policy)
    except ProjectionFailure as exc:
        parser.exit(1, f"Identity delivery binding failed ({exc.category}).\n")
    except (BoundaryError, ValueError, OSError, subprocess.TimeoutExpired, KeyError, TypeError):
        parser.exit(1, "Identity delivery binding failed (projection-unavailable).\n")
    print(f"Identity {stage} ordinary workload binding verified.")


if __name__ == "__main__":
    main()
