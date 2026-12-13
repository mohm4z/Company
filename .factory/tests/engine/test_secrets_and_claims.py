import json
import os
import subprocess
import sys
import tempfile
import unittest

import _util
from factory import boards as B
from factory import claims, evidence, secrets_scan


class SecretScanTests(unittest.TestCase):
    def test_kinds_found(self):
        cases = {
            "a private key": "-----BEGIN RSA " + "PRIVATE KEY-----",
            "an Azure DevOps token": "abcdefghijklmnopqrstuvwxyz" + "234567abcdefghijklmnopqrst",
            "a GitHub token": "ghp_" + "a1" * 15,
            "a connection string with a password": "Server=x;Pass" + "word=hunter22;",
            "a JSON web token": "eyJhbGciOiJIUzI1." + "eyJzdWIiOiIxMjM0.SflKxwRJSMeKKF2QT4fw",
            "a national identity number": "id 10000" + "00008 here",
            "a card number": "4111 1111 " + "1111 1111",
            "an IBAN": "SA03 8000 0000 " + "6080 1016 7519",
        }
        for kind, text in cases.items():
            with self.subTest(kind=kind):
                self.assertEqual(secrets_scan.find_secret(text), kind)

    def test_ordinary_numbers_pass(self):
        for text in ["order 1234567890 total 4111", "timestamp 1733779200", "build 2026.12.09.1", "the cancel story US-12"]:
            with self.subTest(text=text):
                self.assertIsNone(secrets_scan.find_secret(text))

    def test_mentions(self):
        d = _util.tempdir(self)
        with open(os.path.join(d, "clean.md"), "w") as f:
            f.write("cancel before shipping")
        with open(os.path.join(d, "leak.txt"), "w") as f:
            f.write("Pass" + "word=hunter22;")
        with open(os.path.join(d, "big.log"), "w") as f:
            f.write("x" * (secrets_scan.MAX_MENTION_BYTES + 10))
        os.makedirs(os.path.join(d, "folder"))
        self.assertIsNone(secrets_scan.scan_prompt("see @clean.md", d))
        self.assertIn("leak.txt", secrets_scan.scan_prompt("see @leak.txt", d))
        self.assertNotIn("hunter22", secrets_scan.scan_prompt("see @leak.txt", d))
        self.assertIn("over the", secrets_scan.scan_prompt("see @big.log", d))
        self.assertIn("folder", secrets_scan.scan_prompt("see @folder/", d))
        self.assertIsNone(secrets_scan.scan_prompt("ask @lead about it", d))


class ClaimTests(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self)
        self.path = os.path.join(self.dir, "boards.json")
        self.b = B.FakeBoards(self.path)
        self.item = self.b.create("Task", {"System.Title": "cancel endpoint", "System.State": "Ready"})["id"]

    def test_claim_increments_generation_and_records_outside(self):
        rec = claims.claim(self.b, self.item, "dev1", record_dir=os.path.join(self.dir, "dev1"))
        self.assertEqual(rec["generation"], 1)
        self.assertTrue(os.path.exists(os.path.join(self.dir, "dev1", "%d.json" % self.item)))
        rec2 = claims.claim(self.b, self.item, "dev1")
        self.assertEqual(rec2["generation"], 2)                    # a repeat claim by the same PC moves it too

    def test_another_pcs_claim_refused_reassign_moves_it(self):
        claims.claim(self.b, self.item, "dev1")
        with self.assertRaises(claims.ClaimRefused):
            claims.claim(self.b, self.item, "dev2")
        rec = claims.reassign(self.b, self.item, "dev2")
        self.assertEqual(rec["pc"], "dev2")
        binding = {"item": self.item, "pc": "dev1", "generation": 1}
        self.assertIn("dev2", claims.confirm(self.b, binding))

    def test_release_only_by_holder(self):
        claims.claim(self.b, self.item, "dev1")
        with self.assertRaises(claims.ClaimRefused):
            claims.release(self.b, self.item, "dev2")
        claims.release(self.b, self.item, "dev1")
        self.assertEqual(self.b.get(self.item)["fields"][B.FIELD_CLAIM_PC], "")

    def test_stale_revision_is_a_conflict(self):
        it = self.b.get(self.item)
        self.b.update(self.item, {"System.Title": "x"}, it["rev"])
        with self.assertRaises(B.Conflict):
            self.b.update(self.item, {"System.Title": "y"}, it["rev"])

    def test_two_racing_claims_exactly_one_wins(self):
        code = ("import sys; sys.path.insert(0, %r); from factory import boards as B, claims\n"
                "b = B.FakeBoards(%r)\n"
                "try:\n    claims.claim(b, %d, sys.argv[1]); print('WON')\n"
                "except (claims.ClaimRefused, B.Conflict) as e:\n    print('LOST')\n") % (_util.LIB, self.path, self.item)
        script = os.path.join(self.dir, "race.py")
        with open(script, "w") as f:
            f.write(code)
        procs = [subprocess.Popen([sys.executable, script, pc], stdout=subprocess.PIPE) for pc in ("dev1", "dev2", "dev3")]
        results = sorted(p.communicate()[0].decode().strip() for p in procs)
        self.assertEqual(results, ["LOST", "LOST", "WON"])
        self.assertEqual(self.b.get(self.item)["fields"][B.FIELD_CLAIM_GEN], 1)

    def test_closed_item_not_claimable(self):
        it = self.b.get(self.item)
        self.b.update(self.item, {"System.State": "Closed"}, it["rev"])
        with self.assertRaises(claims.ClaimRefused):
            claims.claim(self.b, self.item, "dev1")


class EvidenceShapeTests(unittest.TestCase):
    def test_missing_sections(self):
        full = "\n".join("%s: x" % s for s in evidence.SECTIONS)
        self.assertEqual(evidence.missing_sections(full), [])
        self.assertEqual(evidence.missing_sections("## RESULT\nok\n**TESTS**: 3"), [s for s in evidence.SECTIONS if s not in ("RESULT", "TESTS")])

    def test_schema(self):
        self.assertEqual(evidence.schema_errors({"artifact_type": "nope"}), ["unknown artifact type nope version 1"])
        self.assertIn("item is not int", evidence.schema_errors({"artifact_type": "review-findings", "item": True, "revision": "a", "findings": []}))


if __name__ == "__main__":
    unittest.main()
