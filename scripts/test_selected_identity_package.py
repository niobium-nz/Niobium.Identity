"""Invented selected ZIPs only. No extraction, actual packaged service or provider."""
import hashlib
import io
import json
import os
from pathlib import Path
import stat
import struct
import tempfile
import unittest
from unittest.mock import patch
import zipfile
import zlib

from test_functions_metadata import current_functions
from verify_identity_publish import ASSEMBLY, DESCRIPTOR, PublishError, verify_package

HOST = {"version": "2.0", "extensions": {"http": {"routePrefix": ""}}}
WORKER = {"description": {"language": "dotnet-isolated", "defaultWorkerPath": ASSEMBLY, "workerIndexing": "true"}}
PROJECTION = b'{"fictional":"nonsecret descriptor fixture"}'


def entries():
    return [(DESCRIPTOR, PROJECTION), (ASSEMBLY, b"fictional nonempty assembly"),
            ("host.json", json.dumps(HOST).encode()), ("worker.config.json", json.dumps(WORKER).encode()),
            ("functions.metadata", json.dumps(current_functions()).encode()), ("extra/fictional.txt", b"unrelated invented file")]


class NonSeekable(io.BytesIO):
    def seek(self, *args):
        raise OSError("finite fictional streaming writer")


class SelectedPackageTests(unittest.TestCase):
    def setUp(self):
        self.scratch = tempfile.TemporaryDirectory()
        self.addCleanup(self.scratch.cleanup)
        self.root = Path(self.scratch.name)
        self.projected = self.root / "projected.json"
        self.projected.write_bytes(PROJECTION)
        if os.name == "posix":
            self.projected.chmod(0o644)

    def make(self, contents=None, *, streaming=False, mode=0o644, extra_mode=None, comment=b"", compression=zipfile.ZIP_DEFLATED, member_extra=None, member_comment=None):
        target = self.root / "selected.zip"
        sink = NonSeekable() if streaming else target
        with zipfile.ZipFile(sink, "w", compression=compression) as package:
            package.comment = comment
            for name, value in entries() if contents is None else contents:
                member = zipfile.ZipInfo(name)
                member.create_system = 3
                member.compress_type = compression
                if name.endswith("/"):
                    kind = stat.S_IFDIR | 0o755
                elif name == DESCRIPTOR:
                    kind = stat.S_IFREG | mode
                else:
                    kind = stat.S_IFREG | 0o644
                if extra_mode and name == extra_mode[0]:
                    kind = extra_mode[1]
                member.external_attr = kind << 16
                if member_extra and name == member_extra[0]:
                    member.extra = member_extra[1]
                if member_comment and name == member_comment[0]:
                    member.comment = member_comment[1]
                package.writestr(member, value)
        if streaming:
            target.write_bytes(sink.getvalue())
            sink.close()
        return target

    @staticmethod
    def digest(path):
        return hashlib.sha256(path.read_bytes()).hexdigest()

    def check(self, path, digest=None):
        return verify_package(path, self.projected, self.digest(path) if digest is None else digest)

    def refuse(self, path):
        with self.assertRaises((PublishError, ValueError, OSError, zipfile.BadZipFile)):
            self.check(path)

    def test_ordinary_and_streaming_selected_archives_share_exact_current_contract(self):
        for streaming in (False, True):
            for compression in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED):
                with self.subTest(streaming=streaming, compression=compression):
                    path = self.make(entries() + [("extra/", b"")], streaming=streaming, compression=compression)
                    self.assertEqual(self.digest(path), self.check(path))
                    self.assertEqual(["projected.json", "selected.zip"], sorted(p.name for p in self.root.iterdir()))

    def test_expected_sha_is_required_and_actual_bytes_cannot_change(self):
        path = self.make()
        digest = self.digest(path)
        for wrong in ("", "0" * 64, digest.upper(), digest + " "):
            with self.assertRaises(PublishError):
                self.check(path, wrong)
        with path.open("ab") as file:
            file.write(b"fictional trailing data")
        with self.assertRaises(PublishError):
            self.check(path, digest)
        self.refuse(path)  # even matching digest must refuse a noncanonical archive

    def test_digest_and_projection_rechecked_after_successful_metadata_validation(self):
        from verify_identity_publish import verify_metadata
        for changed in ("package", "projection"):
            with self.subTest(changed=changed):
                self.projected.write_bytes(PROJECTION)
                archive = self.make()
                expected = self.digest(archive)
                def mutate_after_validation(*args):
                    verify_metadata(*args)
                    target = archive if changed == "package" else self.projected
                    with target.open("r+b") as file:
                        original = file.read(1)
                        file.seek(0)
                        file.write(bytes([original[0] ^ 1]))
                with patch("verify_identity_publish.verify_metadata", side_effect=mutate_after_validation), self.assertRaises(PublishError):
                    self.check(archive, expected)
        self.projected.write_bytes(PROJECTION)

    def test_exact_descriptor_projection_and_archive_mode_mandatory(self):
        path = self.make()
        self.projected.write_bytes(b"different fictional projection")
        self.refuse(path)
        self.projected.write_bytes(PROJECTION)
        for mode in (0o600, 0o666, 0o777):
            self.refuse(self.make(mode=mode))
        self.refuse(self.make(extra_mode=(DESCRIPTOR, stat.S_IFLNK | 0o777)))
        self.refuse(self.make([(n, v) for n, v in entries() if n != DESCRIPTOR]))

    @unittest.skipUnless(os.name == "posix", "Unix file permissions and symbolic link")
    def test_projection_and_selected_path_must_be_exact_ordinary_files(self):
        path = self.make()
        self.projected.chmod(0o600)
        self.refuse(path)
        self.projected.chmod(0o644)
        alias = self.root / "alias.zip"
        alias.symlink_to(path)
        self.refuse(alias)
        descriptor_alias = self.root / "alias.json"
        descriptor_alias.symlink_to(self.projected)
        with self.assertRaises(PublishError):
            verify_package(path, descriptor_alias, self.digest(path))

    def test_duplicate_aliases_traversal_and_conflicting_paths_refuse_without_extraction(self):
        for extras in ([("HOST.JSON", b"alias")], [("../fictional.txt", b"escape")],
                       [("extra\\alias.txt", b"alias")], [("/absolute.txt", b"absolute")],
                       [("Extra/another.txt", b"case-conflicting parent")],
                       [("extra", b"file replacing parent")], [("local.settings.json", b"must not publish")]):
            with self.subTest(case=extras[0][0]):
                self.refuse(self.make(entries() + extras))
        self.refuse(self.make(extra_mode=("extra/fictional.txt", stat.S_IFLNK | 0o777)))
        self.assertEqual(["projected.json", "selected.zip"], sorted(p.name for p in self.root.iterdir()))

    def test_zip_comment_prefix_and_unapproved_compression_refuse_even_with_matching_sha(self):
        self.refuse(self.make(comment=b"fictional comment"))
        path = self.make()
        path.write_bytes(b"fictional prefix" + path.read_bytes())
        self.refuse(path)
        self.refuse(self.make(compression=zipfile.ZIP_BZIP2))

    def test_only_known_non_path_extra_metadata_and_unambiguous_member_spelling(self):
        timestamp = struct.pack("<HHBI", 0x5455, 5, 1, 1)
        path = self.make(member_extra=(DESCRIPTOR, timestamp))
        self.assertEqual(self.digest(path), self.check(path))
        for tag in (0x7075, 0x0001, 0x9901, 0x1234):
            self.refuse(self.make(member_extra=(DESCRIPTOR, struct.pack("<HH", tag, 0))))
        self.refuse(self.make(member_extra=(DESCRIPTOR, timestamp + timestamp)))
        self.refuse(self.make(member_comment=(DESCRIPTOR, b"fictional comment")))
        self.refuse(self.make(entries() + [("extra/ambiguous.", b"fictional")]))
        self.refuse(self.make(entries() + [("extra/ambiguous ", b"fictional")]))

    def test_each_required_member_and_exact_route_contract_checked(self):
        for missing in ("host.json", "worker.config.json", "functions.metadata", ASSEMBLY):
            self.refuse(self.make([(n, v) for n, v in entries() if n != missing]))
        changed = current_functions()
        changed[1]["bindings"][0]["methods"] = ["post"]
        self.refuse(self.make([(n, json.dumps(changed).encode() if n == "functions.metadata" else v) for n, v in entries()]))
        self.refuse(self.make([(n, b'{"version":"2.0","version":"2.0"}' if n == "host.json" else v) for n, v in entries()]))
        self.refuse(self.make([(n, b'{"version":NaN}' if n == "host.json" else v) for n, v in entries()]))
        self.refuse(self.make([(n, b"x" * 65537 if n == "worker.config.json" else v) for n, v in entries()]))
        self.refuse(self.make([(n, b"" if n == ASSEMBLY else v) for n, v in entries()]))

    def test_cli_requires_selected_digest_and_returns_only_fixed_receipt(self):
        from contextlib import redirect_stdout
        import sys
        from verify_identity_publish import main
        path = self.make()
        digest = self.digest(path)
        out = io.StringIO()
        with patch.object(sys, "argv", ["verify", "--package", str(path), str(self.projected), digest]), redirect_stdout(out):
            main()
        self.assertIn(digest, out.getvalue())
        self.assertNotIn(str(path), out.getvalue())
        self.assertNotIn(PROJECTION.decode(), out.getvalue())
        with patch.object(sys, "argv", ["verify", "--package", str(path), str(self.projected), "0" * 64]), self.assertRaises(SystemExit) as denied:
            main()
        self.assertEqual("Identity selected package is invalid or ambiguous.", str(denied.exception))

    def test_bounded_canonical_path_before_prefix_bookkeeping(self):
        accepted = ("a" * 255 + "/" + "b" * 254 + "/c", "x" * 255,
                    "/".join(["d"] * 16), "é" * 127)
        rejected = ("a" * 255 + "/" + "b" * 255 + "/c", "x" * 256,
                    "/".join(["d"] * 17), "é" * 128)
        for name in accepted:
            with self.subTest(boundary="accepted", length=len(name)):
                self.assertEqual(self.digest(self.make(entries() + [(name, b"fixture")])),
                                 self.check(self.root / "selected.zip"))
        for name in rejected:
            with self.subTest(boundary="refused", length=len(name)):
                self.refuse(self.make(entries() + [(name, b"fixture")]))

    def test_stdlib_directory_offset_matches_exact_ordinary_precheck(self):
        from verify_identity_publish import ordinary_central_directory, package_members
        path = self.make()
        with path.open("rb") as file:
            offset, count = ordinary_central_directory(file, path.stat().st_size)
            with zipfile.ZipFile(file, "r") as package:
                self.assertEqual(offset, package.start_dir)
                verified, offsets = package_members(file, package, count, offset)
                self.assertEqual(set(verified), set(offsets))
                with self.assertRaises(PublishError):
                    package_members(file, package, count, offset + 1)

    @unittest.skipUnless(os.name == "posix", "POSIX non-blocking ordinary file open")
    def test_held_open_includes_nonblocking_flag_before_epoch_check(self):
        from verify_identity_publish import held_regular
        path = self.make()
        original_open = os.open
        flags_seen = []
        def observe_open(name, flags):
            flags_seen.append(flags)
            return original_open(name, flags)
        with patch("verify_identity_publish.os.open", side_effect=observe_open):
            with held_regular(path, path.stat().st_size) as (file, size):
                self.assertEqual(b"PK", file.read(2))
                self.assertEqual(path.stat().st_size, size)
        self.assertEqual(1, len(flags_seen))
        self.assertTrue(flags_seen[0] & os.O_NONBLOCK)

    def test_inspected_member_completion_and_length_are_exact(self):
        # Small ordinary local compression buffers, not a fabricated package
        # or an actual deployed artifact.
        from verify_identity_publish import read_member
        value = b'{"fictional":"ordinary metadata"}'
        compressor = zlib.compressobj(wbits=-zlib.MAX_WBITS)
        compressed = compressor.compress(value) + compressor.flush()
        from types import SimpleNamespace
        def info(raw, expected, method):
            return SimpleNamespace(file_size=len(expected), compress_size=len(raw),
                                   CRC=zlib.crc32(expected), compress_type=method)
        self.assertEqual(value, read_member(io.BytesIO(compressed),
                                            info(compressed, value, zipfile.ZIP_DEFLATED), 0, 64))
        self.assertEqual(value, read_member(io.BytesIO(value),
                                            info(value, value, zipfile.ZIP_STORED), 0, 64))
        for raw, expected in ((compressed[:-1], value), (compressed + b"x", value),
                              (compressed, value[:-1]), (compressed, value + b"x")):
            with self.subTest(length=len(raw), declared=len(expected)), self.assertRaises((PublishError, zlib.error)):
                read_member(io.BytesIO(raw), info(raw, expected, zipfile.ZIP_DEFLATED), 0, 64)
        with self.assertRaises(PublishError):
            read_member(io.BytesIO(value), info(value, value[:-1], zipfile.ZIP_STORED), 0, 64)
        with self.assertRaises(PublishError):
            read_member(io.BytesIO(compressed), info(compressed, value, zipfile.ZIP_DEFLATED), 0, 8)

    def test_input_directory_count_and_expanded_bounds_are_positive_gates(self):
        path = self.make()
        with patch("verify_identity_publish.MAX_PACKAGE_BYTES", path.stat().st_size - 1):
            self.refuse(path)
        with patch("verify_identity_publish.MAX_CENTRAL_BYTES", 10):
            self.refuse(path)
        with patch("verify_identity_publish.MAX_MEMBERS", 2):
            self.refuse(path)
        with patch("verify_identity_publish.MAX_UNCOMPRESSED_BYTES", 10):
            self.refuse(path)


if __name__ == "__main__":
    unittest.main()
