"""Verify the current published function contract, or one explicitly selected package offline."""
import hashlib
import json
import os
from contextlib import contextmanager
import stat
import struct
from pathlib import Path
import sys
import unicodedata
import zipfile
import zlib

from project_email_delivery import DESCRIPTOR_MODE
from verify_functions_metadata import (
    ASSEMBLY, PublishError, require, require_canonical_fields, verify_current_http_functions,
)


# Conservative verifier input bounds, not a claim about the current native
# artifact's unobserved size/layout. No ZIP extraction or alternate path.
MAX_PACKAGE_BYTES = 512 * 1024 * 1024
MAX_UNCOMPRESSED_BYTES = 1024 * 1024 * 1024
MAX_CENTRAL_BYTES = 8 * 1024 * 1024
MAX_MEMBERS = 10000
MAX_PATH_BYTES = 512
MAX_COMPONENT_BYTES = 255
MAX_PATH_DEPTH = 16
MAX_METADATA_BYTES = 65536
MAX_DESCRIPTOR_BYTES = 1024
DESCRIPTOR = "identity-email-delivery.json"
REQUIRED = {DESCRIPTOR, ASSEMBLY, "host.json", "worker.config.json", "functions.metadata"}
ZIP_ERROR = "Identity selected package is invalid or ambiguous."
DESCRIPTOR_ERROR = "Identity publish non-secret descriptor is absent or unreadable by the worker."


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result)
        result[key] = value
    return result


def invalid_json_constant(_):
    raise PublishError("Identity publish route metadata mismatch.")


def decode_json(raw, maximum=MAX_METADATA_BYTES):
    require(0 < len(raw) <= maximum)
    return json.loads(raw, object_pairs_hook=unique_object, parse_constant=invalid_json_constant)


def read_json(path, maximum=MAX_METADATA_BYTES):
    with path.open("rb") as file:
        raw = file.read(maximum + 1)
    return decode_json(raw, maximum)


def verify_metadata(host, worker_data, functions):
    require_canonical_fields(host, "version", "extensions")
    require(host.get("version") == "2.0")
    extensions = host.get("extensions")
    require_canonical_fields(extensions, "http")
    http = extensions.get("http")
    require_canonical_fields(http, "routePrefix")
    require(http.get("routePrefix") == "")
    require_canonical_fields(worker_data, "description")
    worker = worker_data.get("description")
    require_canonical_fields(worker, "language", "defaultWorkerPath", "workerIndexing")
    require(worker.get("language") == "dotnet-isolated"
            and worker.get("defaultWorkerPath") == ASSEMBLY
            and worker.get("workerIndexing") == "true")
    verify_current_http_functions(functions)


def verify(directory):
    """Existing publish-directory interface; keep all current descriptor checks."""
    descriptor = directory / DESCRIPTOR
    require(not descriptor.is_symlink() and descriptor.is_file() and 0 < descriptor.stat().st_size <= MAX_DESCRIPTOR_BYTES
            and (os.name != "posix" or stat.S_IMODE(descriptor.stat().st_mode) == DESCRIPTOR_MODE),
            DESCRIPTOR_ERROR)
    verify_directory_metadata(directory)


def verify_unconfigured_publish(directory):
    """CI-only check. An unconfigured developer build is not a deployment package."""
    require(not os.path.lexists(directory / DESCRIPTOR),
            "Unexpected deployment descriptor in unconfigured Identity publish.")
    verify_directory_metadata(directory)


def verify_directory_metadata(directory):
    assembly = directory / ASSEMBLY
    require(assembly.is_file() and assembly.stat().st_size > 0)
    verify_metadata(read_json(directory / "host.json"), read_json(directory / "worker.config.json"),
                    read_json(directory / "functions.metadata"))


def file_epoch(info):
    return (info.st_dev, info.st_ino, info.st_mode, info.st_size, info.st_mtime_ns, info.st_ctime_ns)


@contextmanager
def held_regular(path, maximum, mode=None):
    before = path.lstat()
    require(stat.S_ISREG(before.st_mode) and 0 < before.st_size <= maximum, ZIP_ERROR)
    require(mode is None or os.name != "posix" or stat.S_IMODE(before.st_mode) == mode, DESCRIPTOR_ERROR)
    # A non-regular replacement between lstat and open must not block before
    # the exact descriptor epoch/regular-file check can run.
    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_BINARY", 0)
    if os.name == "posix":
        flags |= os.O_NONBLOCK
    with os.fdopen(os.open(path, flags), "rb") as file:
        require(file_epoch(os.fstat(file.fileno())) == file_epoch(before), ZIP_ERROR)
        yield file, before.st_size
        require(file_epoch(os.fstat(file.fileno())) == file_epoch(before)
                and file_epoch(path.lstat()) == file_epoch(before), ZIP_ERROR)


def sha256_file(file, size):
    file.seek(0)
    digest = hashlib.sha256()
    remaining = size
    while remaining:
        block = file.read(min(1024 * 1024, remaining))
        require(0 < len(block) <= remaining, ZIP_ERROR)
        digest.update(block)
        remaining -= len(block)
    require(file.read(1) == b"", ZIP_ERROR)
    return digest.hexdigest()


def ordinary_central_directory(file, size):
    """Bound the ordinary, single-disk, indexed ZIP before ZipFile reads its directory."""
    require(size >= 22, ZIP_ERROR)
    file.seek(0)
    require(file.read(4) == b"PK\x03\x04", ZIP_ERROR)
    file.seek(size - 22)
    record = file.read(22)
    require(len(record) == 22, ZIP_ERROR)
    signature, disk, central_disk, disk_count, count, central_size, offset, comment = struct.unpack("<4s4H2IH", record)
    require(signature == b"PK\x05\x06" and disk == central_disk == comment == 0
            and disk_count == count and 0 < count <= MAX_MEMBERS
            and 0 < central_size <= MAX_CENTRAL_BYTES and offset > 0
            and offset + central_size == size - 22, ZIP_ERROR)
    return offset, count


def canonical_name(info):
    name = info.filename
    require(name and len(name.encode("utf-8")) <= MAX_PATH_BYTES
            and name == info.orig_filename and not name.startswith(("/", "\\"))
            and "\\" not in name and ":" not in name and unicodedata.normalize("NFC", name) == name
            and not any(unicodedata.category(ch).startswith("C") for ch in name), ZIP_ERROR)
    directory = info.is_dir()
    parts = name[:-1].split("/") if directory else name.split("/")
    require(0 < len(parts) <= MAX_PATH_DEPTH
            and all(part and len(part.encode("utf-8")) <= MAX_COMPONENT_BYTES
                    and part not in (".", "..") and not part.endswith((" ", "."))
                    for part in parts), ZIP_ERROR)
    return parts, directory


def ordinary_extras(raw):
    # Retain only ordinary non-path timestamp/Unix ownership metadata. Do not
    # admit ZIP64, encrypted records, alternate Unicode paths or unknown extras
    # into this conservative canonical selected-package contract.
    known = {0x5455, 0x000A, 0x7875, 0x5855}
    seen = set()
    offset = 0
    while offset < len(raw):
        require(offset + 4 <= len(raw), ZIP_ERROR)
        kind, length = struct.unpack_from("<HH", raw, offset)
        offset += 4
        require(kind in known and kind not in seen and offset + length <= len(raw), ZIP_ERROR)
        seen.add(kind)
        offset += length


def verify_member_layout(file, infos, central_offset):
    """Require the ordinary local records to account for the indexed ZIP payload."""
    ordered = sorted(infos, key=lambda item: item.header_offset)
    require(ordered and ordered[0].header_offset == 0, ZIP_ERROR)
    data_offsets = {}
    for index, info in enumerate(ordered):
        limit = ordered[index + 1].header_offset if index + 1 < len(ordered) else central_offset
        require(0 <= info.header_offset < limit <= central_offset, ZIP_ERROR)
        file.seek(info.header_offset)
        raw = file.read(30)
        require(len(raw) == 30, ZIP_ERROR)
        signature, version, flags, method, modtime, moddate, crc, compressed, uncompressed, name_len, extra_len = struct.unpack("<4s5H3I2H", raw)
        require(signature == b"PK\x03\x04" and flags == info.flag_bits and method == info.compress_type
                and name_len > 0 and version <= 63, ZIP_ERROR)
        data_start = info.header_offset + 30 + name_len + extra_len
        require(data_start <= limit and data_start + info.compress_size <= limit, ZIP_ERROR)
        name_bytes = file.read(name_len)
        require(name_bytes.decode("utf-8" if flags & 0x800 else "cp437") == info.orig_filename, ZIP_ERROR)
        extra = file.read(extra_len)
        require(len(extra) == extra_len, ZIP_ERROR)
        ordinary_extras(extra)
        if flags & 8:
            # Ordinary 32-bit streaming data descriptor from a ZIP writer.
            require((crc, compressed, uncompressed) in ((0, 0, 0), (info.CRC, info.compress_size, info.file_size)), ZIP_ERROR)
            file.seek(data_start + info.compress_size)
            tail = limit - data_start - info.compress_size
            require(tail in (12, 16), ZIP_ERROR)
            descriptor = file.read(tail)
            if tail == 16:
                require(descriptor[:4] == b"PK\x07\x08", ZIP_ERROR)
                descriptor = descriptor[4:]
            require(struct.unpack("<3I", descriptor) == (info.CRC, info.compress_size, info.file_size), ZIP_ERROR)
        else:
            require((crc, compressed, uncompressed) == (info.CRC, info.compress_size, info.file_size)
                    and data_start + info.compress_size == limit, ZIP_ERROR)
        data_offsets[info.filename] = data_start
    return data_offsets


def package_members(file, package, central_count, central_offset):
    infos = package.infolist()
    require(package.start_dir == central_offset and len(infos) == central_count
            and not package.comment, ZIP_ERROR)
    entries = {}
    observed = {}
    spellings = {}
    directories = set()
    files = set()
    total = 0
    for info in infos:
        parts, directory = canonical_name(info)
        key = "/".join(parts).casefold()
        require(key not in observed, ZIP_ERROR)
        observed[key] = info
        for length in range(1, len(parts) + 1):
            actual = "/".join(parts[:length])
            folded = actual.casefold()
            require(spellings.setdefault(folded, actual) == actual, ZIP_ERROR)
        parents = {"/".join(parts[:length]).casefold() for length in range(1, len(parts))}
        require(not parents.intersection(files), ZIP_ERROR)
        directories.update(parents)
        mode = info.external_attr >> 16
        require(not info.comment and (directory or not (info.external_attr & 0x10))
                and stat.S_IFMT(mode) in (0, stat.S_IFDIR if directory else stat.S_IFREG)
                and info.compress_type in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED)
                and not (info.flag_bits & ~0x080E), ZIP_ERROR)
        ordinary_extras(info.extra)
        require(0 <= info.file_size <= MAX_UNCOMPRESSED_BYTES and 0 <= info.compress_size <= MAX_PACKAGE_BYTES, ZIP_ERROR)
        total += info.file_size
        require(total <= MAX_UNCOMPRESSED_BYTES, ZIP_ERROR)
        if directory:
            require(info.file_size == 0 and key not in files, ZIP_ERROR)
            directories.add(key)
        else:
            require(key not in directories and key != "local.settings.json", ZIP_ERROR)
            files.add(key)
            entries[info.filename] = info
    require(REQUIRED.issubset(entries), ZIP_ERROR)
    return entries, verify_member_layout(file, infos, central_offset)


def read_member(file, info, data_offset, maximum):
    """Verify exactly the bounded stored or DEFLATE data of an inspected member."""
    require(0 < info.file_size <= maximum and 0 < info.compress_size <= 2 * maximum, ZIP_ERROR)
    file.seek(data_offset)
    if info.compress_type == zipfile.ZIP_STORED:
        require(info.compress_size == info.file_size, ZIP_ERROR)
        raw = file.read(info.compress_size)
    else:
        require(info.compress_type == zipfile.ZIP_DEFLATED, ZIP_ERROR)
        decoder = zlib.decompressobj(-zlib.MAX_WBITS)
        output = bytearray()
        remaining = info.compress_size
        while remaining:
            block = file.read(min(8192, remaining))
            require(0 < len(block) <= remaining and not decoder.eof, ZIP_ERROR)
            remaining -= len(block)
            # max_length is always positive: 0 means unlimited in zlib.
            output.extend(decoder.decompress(block, info.file_size + 1 - len(output)))
            require(len(output) <= info.file_size and not decoder.unconsumed_tail
                    and not decoder.unused_data and (not decoder.eof or remaining == 0), ZIP_ERROR)
        require(decoder.eof, ZIP_ERROR)
        raw = bytes(output)
    require(len(raw) == info.file_size and zlib.crc32(raw) == info.CRC, ZIP_ERROR)
    return raw


def verify_package(path, projected_descriptor, expected_sha256):
    """Verify one explicit exact selected ZIP and nonsecret projection, without extraction."""
    require(isinstance(expected_sha256, str) and len(expected_sha256) == 64
            and all(c in "0123456789abcdef" for c in expected_sha256), ZIP_ERROR)
    with held_regular(projected_descriptor, MAX_DESCRIPTOR_BYTES, DESCRIPTOR_MODE) as (projection, projection_size):
        projected = projection.read(MAX_DESCRIPTOR_BYTES + 1)
        require(len(projected) == projection_size, DESCRIPTOR_ERROR)
        with held_regular(path, MAX_PACKAGE_BYTES) as (file, size):
            require(sha256_file(file, size) == expected_sha256, ZIP_ERROR)
            central_offset, central_count = ordinary_central_directory(file, size)
            with zipfile.ZipFile(file, "r", allowZip64=False) as package:
                entries, data_offsets = package_members(file, package, central_count, central_offset)
                descriptor = entries[DESCRIPTOR]
                mode = descriptor.external_attr >> 16
                require(descriptor.create_system == 3 and stat.S_IFMT(mode) == stat.S_IFREG
                        and stat.S_IMODE(mode) == DESCRIPTOR_MODE, DESCRIPTOR_ERROR)
                require(read_member(file, descriptor, data_offsets[DESCRIPTOR], MAX_DESCRIPTOR_BYTES)
                        == projected, DESCRIPTOR_ERROR)
                require(entries[ASSEMBLY].file_size > 0, ZIP_ERROR)
                verify_metadata(*(decode_json(read_member(file, entries[name], data_offsets[name], MAX_METADATA_BYTES))
                                  for name in ("host.json", "worker.config.json", "functions.metadata")))
            require(sha256_file(file, size) == expected_sha256, ZIP_ERROR)
        projection.seek(0)
        require(projection.read(MAX_DESCRIPTOR_BYTES + 1) == projected, DESCRIPTOR_ERROR)
    return expected_sha256


def main():
    try:
        if len(sys.argv) == 2:
            verify(Path(sys.argv[1]))
            print("Verified Identity publish descriptor readability, host prefix, worker index and three required HTTP trigger contracts.")
        elif len(sys.argv) == 3 and sys.argv[1] == "--unconfigured-publish":
            verify_unconfigured_publish(Path(sys.argv[2]))
            print("Verified unconfigured Identity publish: assembly, worker and HTTP trigger contracts. Not release evidence.")
        elif len(sys.argv) == 5 and sys.argv[1] == "--package":
            digest = verify_package(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4])
            print("Verified selected Identity package SHA256 " + digest + " and descriptor/worker/three HTTP trigger contracts.")
        else:
            require(False)
    except PublishError as exc:
        sys.exit(str(exc))
    except (ValueError, TypeError, KeyError, AttributeError, OSError, StopIteration, RecursionError,
            struct.error, zlib.error, zipfile.BadZipFile, zipfile.LargeZipFile, RuntimeError, NotImplementedError):
        sys.exit("Identity publish route metadata mismatch.")


if __name__ == "__main__":
    main()
