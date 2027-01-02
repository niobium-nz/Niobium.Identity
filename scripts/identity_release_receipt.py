"""Pure nonsecret selected build marker. Not authentication or deployment proof."""
import hashlib
import json
import re

MARKER_NAME = "identity-release.marker"
HEADER = "X-Niobium-Release"
CONTRACT = "identity-release-marker-v1"
RECEIPT = "identity-deployment-handoff-v1"


def marker(binding, tier):
    if (type(binding) is not dict or set(binding) != {"source", "run", "attempt", "job", "service"}
            or any(type(binding[k]) is not str for k in binding)
            or re.fullmatch(r"[0-9a-f]{40}", binding["source"]) is None
            or re.fullmatch(r"[1-9][0-9]{0,19}", binding["run"]) is None
            or re.fullmatch(r"[1-9][0-9]{0,9}", binding["attempt"]) is None
            or tier not in ("test", "prod") or binding["job"] != tier
            or binding["service"] != "niobiumidentity"):
        raise ValueError("Identity release marker refused.")
    material = json.dumps({"contract": CONTRACT, "tier": tier, **binding},
                          sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode("ascii")
    return hashlib.sha256(b"identity-release-marker-v1\0" + material).hexdigest()


def marker_valid(value):
    return type(value) is str and re.fullmatch(r"[0-9a-f]{64}", value) is not None
