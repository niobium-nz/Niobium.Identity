"""Bounded original deployment receipt checks. No network or receipt issuer."""
from dataclasses import dataclass
from hashlib import sha256
from io import BytesIO
import json
import re
import stat
import zipfile

from identity_release_receipt import RECEIPT, marker, marker_valid
from verify_identity_publish import (
    decode_json, ordinary_central_directory, ordinary_extras, canonical_name,
    verify_member_layout, read_member,
)

REPOSITORY = "niobium-nz/Niobium.Identity"
MAX_ZIP = 16384
MAX_RECEIPT = 4096
MEMBER = "identity-v2-deployment-receipt.json"
REFUSAL = "Identity TEST deployment receipt refused."


def require(ok):
    if not ok:
        raise ValueError(REFUSAL)


def decimal(value):
    return type(value) is str and re.fullmatch(r"[1-9][0-9]{0,14}", value) is not None


def hex_value(value, length):
    return type(value) is str and re.fullmatch(f"[0-9a-f]{{{length}}}", value) is not None


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode("ascii")


@dataclass(frozen=True)
class NativeSelection:
    source: str
    run: str
    attempt: str
    job: str
    deployment: str
    deployment_status: str
    artifact: str
    size: int
    digest: str


@dataclass(frozen=True)
class SelectedDeployment:
    native: NativeSelection
    package_digest: str
    release_marker: str
    receipt_digest: str


def valid_native(native):
    return (type(native) is NativeSelection and hex_value(native.source,40)
            and all(decimal(value) for value in (native.run,native.attempt,native.job,
                    native.deployment,native.deployment_status,native.artifact))
            and type(native.size) is int and 0<native.size<=MAX_ZIP
            and hex_value(native.digest,64))


@dataclass(frozen=True)
class HandoffObservation:
    selected: SelectedDeployment
    response_marker: str
    status: int


def parse_native_selection(raw):
    require(type(raw) is bytes and 0 < len(raw) <= MAX_RECEIPT)
    data=decode_json(raw,MAX_RECEIPT)
    require(type(data) is dict and set(data)=={"schema","repository","source","run","attempt","job",
                "deployment","deploymentStatus","artifact","size","digest"}
            and type(data["schema"]) is int and data["schema"]==1 and data["repository"]==REPOSITORY
            and hex_value(data["source"],40)
            and all(decimal(data[name]) for name in ("run","attempt","job","deployment","deploymentStatus","artifact"))
            and type(data["size"]) is int and 0<data["size"]<=MAX_ZIP
            and hex_value(data["digest"],64))
    return NativeSelection(data["source"],data["run"],data["attempt"],data["job"],data["deployment"],
                           data["deploymentStatus"],data["artifact"],data["size"],data["digest"])


def verify_deployment_receipt(native, raw_zip):
    require(valid_native(native) and type(raw_zip) is bytes
            and 0<len(raw_zip)<=MAX_ZIP and len(raw_zip)==native.size
            and sha256(raw_zip).hexdigest()==native.digest)
    file=BytesIO(raw_zip)
    offset,count=ordinary_central_directory(file,len(raw_zip))
    require(count==1 and len(raw_zip)-22-offset<=1024)
    with zipfile.ZipFile(file, "r", allowZip64=False) as archive:
        infos=archive.infolist()
        require(len(infos)==1 and archive.start_dir==offset and not archive.comment)
        info=infos[0]
        parts,directory=canonical_name(info)
        require(parts==[MEMBER] and not directory and not info.comment
                and stat.S_IFMT(info.external_attr>>16) in (0,stat.S_IFREG)
                and not (info.external_attr&0x10)
                and info.compress_type in (zipfile.ZIP_STORED,zipfile.ZIP_DEFLATED)
                and not (info.flag_bits&~0x080E) and 0<info.file_size<=MAX_RECEIPT)
        ordinary_extras(info.extra)
        offsets=verify_member_layout(file,infos,offset)
        raw=read_member(file,info,offsets[MEMBER],MAX_RECEIPT)
    data=decode_json(raw,MAX_RECEIPT)
    require(type(data) is dict and canonical(data)==raw and set(data)=={"contract","tier","source","run",
        "attempt","job","service","packageSha256","releaseMarker"}
        and data["contract"]==RECEIPT and data["tier"]=="test"
        and data["source"]==native.source and data["run"]==native.run and data["attempt"]==native.attempt
        and data["job"]=="test" and data["service"]=="niobiumidentity"
        and hex_value(data["packageSha256"],64) and marker_valid(data["releaseMarker"]))
    binding={key:data[key] for key in ("source","run","attempt","job","service")}
    require(marker(binding,"test")==data["releaseMarker"])
    return SelectedDeployment(native,data["packageSha256"],data["releaseMarker"],sha256(raw).hexdigest())


def handoff_receipt(observation, source, run, attempt):
    # Formatting requires the actual caller's explicit checked response
    # observation, not just the prior deployment receipt. It still does not
    # authenticate provenance or confer acceptance authority on its own.
    require(type(observation) is HandoffObservation and type(observation.status) is int
            and observation.status==202 and type(observation.selected) is SelectedDeployment)
    selected=observation.selected
    require(valid_native(selected.native) and hex_value(selected.package_digest,64)
            and hex_value(selected.receipt_digest,64) and marker_valid(selected.release_marker)
            and observation.response_marker==selected.release_marker
            and source==selected.native.source and decimal(run)
            and run!=selected.native.run and attempt=="1")
    return {
        "contract":"identity-notification-handoff-v1",
        "source":source, "requestRun":run, "requestAttempt":attempt,
        "deploymentRun":selected.native.run, "deploymentAttempt":selected.native.attempt,
        "deploymentJob":selected.native.job, "deployment":selected.native.deployment,
        "deploymentStatus":selected.native.deployment_status, "deploymentArtifact":selected.native.artifact,
        "deploymentArtifactSha256":selected.native.digest, "deploymentReceiptSha256":selected.receipt_digest,
        "packageSha256":selected.package_digest, "releaseMarker":selected.release_marker,
        "outcome":"handoff-accepted", "receiptVerified":False, "loginCompleted":False,
    }
