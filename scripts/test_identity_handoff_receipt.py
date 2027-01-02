"""Invented exact deployment receipt bytes; no actual artifact access."""
from dataclasses import replace
from hashlib import sha256
from io import BytesIO
import json
import stat
import unittest
import zipfile

from identity_release_receipt import RECEIPT, marker
import identity_handoff_receipt as evidence

SOURCE="a"*40


def receipt():
    binding={"source":SOURCE,"run":"123","attempt":"2","job":"test","service":"niobiumidentity"}
    return {"contract":RECEIPT,"tier":"test",**binding,"packageSha256":"b"*64,
            "releaseMarker":marker(binding,"test")}


def archive(rows=None):
    out=BytesIO()
    with zipfile.ZipFile(out,"w",compression=zipfile.ZIP_DEFLATED) as z:
        for name,data in rows if rows is not None else [(evidence.MEMBER,evidence.canonical(receipt()))]:
            z.writestr(name,data)
    return out.getvalue()


def native(raw):
    return evidence.parse_native_selection(json.dumps({
        "schema":1,"repository":evidence.REPOSITORY,"source":SOURCE,"run":"123","attempt":"2",
        "job":"45","deployment":"67","deploymentStatus":"89","artifact":"56",
        "size":len(raw),"digest":sha256(raw).hexdigest()}).encode())


class ReceiptShapeTests(unittest.TestCase):
    def check(self, raw):
        return evidence.verify_deployment_receipt(native(raw),raw)

    def test_exact_selected_receipt_and_categorical_handoff_only(self):
        selected=self.check(archive())
        observed=evidence.HandoffObservation(selected,selected.release_marker,202)
        result=evidence.handoff_receipt(observed,SOURCE,"999","1")
        self.assertEqual(result["outcome"],"handoff-accepted")
        self.assertFalse(result["receiptVerified"])
        self.assertFalse(result["loginCompleted"])
        self.assertEqual("b"*64,result["packageSha256"])
        self.assertNotIn("recipient",repr(result))
        for bad in (selected,replace(observed,status=400),replace(observed,response_marker="d"*64)):
            with self.assertRaises(ValueError):
                evidence.handoff_receipt(bad,SOURCE,"999","1")
        for source,run,attempt in (("c"*40,"999","1"),(SOURCE,"123","1"),(SOURCE,"999","2")):
            with self.assertRaises(ValueError):
                evidence.handoff_receipt(observed,source,run,attempt)

    def test_repin_does_not_allow_mismatch_duplicate_or_alias(self):
        original=receipt()
        changes=[{"tier":"prod"},{"job":"prod"},{"run":"124"},{"attempt":"1"},{"source":"c"*40},
                 {"releaseMarker":"d"*64},{"packageSha256":"other"},{"extra":"invented"}]
        for change in changes:
            raw=archive([(evidence.MEMBER,evidence.canonical(original|change))])
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.check(raw)
        for rows in ([],[("other/"+evidence.MEMBER,evidence.canonical(original))],
                     [(evidence.MEMBER,evidence.canonical(original)),("extra",b"other")],
                     [(evidence.MEMBER,evidence.canonical(original).replace(b'"tier":"test"',b'"tier":"test","tier":"test"'))]):
            with self.assertRaises(ValueError):
                self.check(archive(rows))
        symlink=zipfile.ZipInfo(evidence.MEMBER);symlink.create_system=3
        symlink.external_attr=(stat.S_IFLNK|0o777)<<16
        with self.assertRaises(ValueError):
            self.check(archive([(symlink,b"invented")]))

    def test_pin_and_bounds_refuse_before_any_receipt_projection(self):
        raw=archive(); selected=native(raw)
        for pin in (replace(selected,digest="f"*64),replace(selected,size=len(raw)+1),
                    replace(selected,source="c"*40)):
            with self.assertRaises(ValueError):
                evidence.verify_deployment_receipt(pin,raw)
        for raw_selection in (b'{}',b'{"schema":1,"schema":1}',b'x'*5000):
            with self.assertRaises(ValueError):
                evidence.parse_native_selection(raw_selection)


if __name__=="__main__":
    unittest.main()
