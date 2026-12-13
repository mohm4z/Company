"""Who and where (the lead's ruling after the second PC): the person is the token's Azure identity and the PC is the computer's
own name; neither is ever asked, and the clone stays wherever the developer put it. Nothing reaches Azure: FakeBoards
answers who is calling."""
import json
import os
import unittest
from unittest import mock

import _util
from factory import boards as B
from factory import claims, doctor, identity, launcher

ONE = {"id": "id-dev1", "name": "Dev One"}
TWO = {"id": "id-dev2", "name": "Dev Two"}


class ThisPc(unittest.TestCase):
    def test_the_windows_computer_name(self):
        self.assertEqual(identity.this_pc(env={"COMPUTERNAME": "DESKTOP-S6UB0I5"}, windows=True,
                                          hostname=lambda: "other"), "DESKTOP-S6UB0I5")

    def test_elsewhere_the_host_name_without_its_domain(self):
        self.assertEqual(identity.this_pc(env={"COMPUTERNAME": "ignored"}, windows=False,
                                          hostname=lambda: "devbox.corp.example"), "devbox")

    def test_factory_pc_overrides_and_nothing_is_asked(self):
        with mock.patch("builtins.input", side_effect=AssertionError("asked")):
            self.assertEqual(identity.this_pc(env={"FACTORY_PC": "lead-laptop", "COMPUTERNAME": "DESKTOP-1"}, windows=True),
                             "lead-laptop")
            self.assertEqual(identity.this_pc(env={"FACTORY_PC": "  ", "COMPUTERNAME": "DESKTOP-1"}, windows=True), "DESKTOP-1")

    def test_a_name_that_is_no_folder_name_is_refused(self):
        with self.assertRaises(launcher.LaunchRefused):
            identity.this_pc(env={"FACTORY_PC": "..\\x"}, windows=True)


class WorkFolder(unittest.TestCase):
    """Lanes and sessions go beside the clone, <clone>-work, unless FACTORY_PCS names another folder."""

    def test_a_clone_anywhere_has_its_work_folder_beside_it(self):
        for root in (os.path.join("E:" + os.sep, "Work", "Shop"), os.path.join("C:" + os.sep, "src", "Shop")):
            with self.subTest(root=root):
                self.assertEqual(identity.work_root(root, env={}), root + "-work")
                self.assertEqual(identity.work_root(root + os.sep, env={}), root + "-work")

    def test_factory_pcs_overrides(self):
        other = os.path.join("D:" + os.sep, "lanes")
        self.assertEqual(identity.work_root(os.path.join("E:" + os.sep, "Shop"), env={"FACTORY_PCS": other + os.sep}), other)

    def test_the_folder_name_an_old_layout_gave(self):
        pcs = os.path.join("D:" + os.sep, "work")
        self.assertEqual(identity.legacy_pc(os.path.join(pcs, "pc1", "shop"), pcs), "pc1")
        self.assertEqual(identity.legacy_pc(os.path.join(pcs, "pc1", "shop"), pcs + os.sep), "pc1")
        self.assertIsNone(identity.legacy_pc(os.path.join(pcs, "shop"), pcs))
        self.assertIsNone(identity.legacy_pc(os.path.join("E:" + os.sep, "x", "pc1", "shop"), pcs))
        self.assertIsNone(identity.legacy_pc(os.path.join(pcs, "pc1", "shop"), None))


class Claims(unittest.TestCase):
    """A claim is held by a person on a PC: «<display name> — <pc>» in Custom.FactoryClaimPC."""

    def setUp(self):
        self.dir = _util.tempdir(self)
        self.b = B.FakeBoards(os.path.join(self.dir, "boards.json"))
        self.item = self.b.create("Task", {"System.Title": "cancel endpoint", "System.State": "Ready"})["id"]

    def field(self):
        return self.b.get(self.item)["fields"][B.FIELD_CLAIM_PC]

    def test_the_claim_names_the_person_and_the_pc(self):
        rec = claims.claim(self.b, self.item, "DESKTOP-1", me=ONE)
        self.assertEqual(self.field(), "Dev One — DESKTOP-1")
        self.assertEqual((rec["pc"], rec["claim"]), ("DESKTOP-1", "Dev One — DESKTOP-1"))

    def test_two_pcs_of_one_person_are_kept_apart(self):
        claims.claim(self.b, self.item, "DESKTOP-1", me=ONE)
        with self.assertRaises(claims.ClaimRefused) as e:
            claims.claim(self.b, self.item, "LAPTOP-2", me=ONE)
        self.assertIn("Dev One — DESKTOP-1", str(e.exception))
        with self.assertRaises(claims.ClaimRefused):
            claims.release(self.b, self.item, "LAPTOP-2", me=ONE)
        rec = claims.claim(self.b, self.item, "desktop-1", me=ONE)        # the same PC again, the name's case aside
        self.assertEqual(rec["generation"], 2)

    def test_another_person_on_a_pc_of_the_same_name_is_refused(self):
        claims.claim(self.b, self.item, "DESKTOP-1", me=ONE)
        with self.assertRaises(claims.ClaimRefused):
            claims.claim(self.b, self.item, "DESKTOP-1", me=TWO)

    def test_an_old_claim_by_this_computer_is_honoured(self):
        it = self.b.get(self.item)
        self.b.update(self.item, {B.FIELD_CLAIM_PC: "dev1", B.FIELD_CLAIM_GEN: 4}, it["rev"])   # written before identity
        old_binding = {"item": self.item, "pc": "dev1", "generation": 4}
        self.assertIsNone(claims.confirm(self.b, old_binding), "a session bound to it goes on")
        with self.assertRaises(claims.ClaimRefused):                     # another computer's old claim stands
            claims.claim(self.b, self.item, "DESKTOP-1", me=ONE)
        rec = claims.claim(self.b, self.item, "DESKTOP-1", me=ONE, old_pcs=("dev1",))   # this clone's old folder name
        self.assertEqual((rec["generation"], self.field()), (5, "Dev One — DESKTOP-1"))
        self.assertIn("Dev One — DESKTOP-1", claims.confirm(self.b, old_binding))

    def test_an_old_claim_under_the_computer_name_is_this_pcs(self):
        it = self.b.get(self.item)
        self.b.update(self.item, {B.FIELD_CLAIM_PC: "DESKTOP-1", B.FIELD_CLAIM_GEN: 1}, it["rev"])
        claims.release(self.b, self.item, "DESKTOP-1", me=ONE)
        self.assertEqual(self.field(), "")

    def test_a_session_confirms_the_exact_value_it_was_bound_to(self):
        rec = claims.claim(self.b, self.item, "DESKTOP-1", me=ONE)
        b = {"item": self.item, "pc": "DESKTOP-1", "claim": rec["claim"], "generation": rec["generation"]}
        self.assertIsNone(claims.confirm(self.b, b))
        claims.reassign(self.b, self.item, "Dev Two — LAPTOP-9")
        self.assertIn("Dev Two — LAPTOP-9", claims.confirm(self.b, b))

    def test_the_holder_text_is_read_back(self):
        self.assertEqual(claims.holder("Dev One — DESKTOP-1"), ("Dev One", "DESKTOP-1"))
        self.assertEqual(claims.holder("dev1"), (None, "dev1"))
        self.assertEqual(claims.holder(""), (None, ""))


class LaneFolder(unittest.TestCase):
    """A task begun under the old folder name keeps its folder until it ends; a new one goes under this PC's name."""

    def setUp(self):
        self.pcs = _util.tempdir(self)

    def test_this_pc_unless_only_the_old_folder_holds_the_task(self):
        self.assertEqual(identity.lane_pc(self.pcs, "DESKTOP-1", 7, legacy="dev1"), "DESKTOP-1")
        os.makedirs(os.path.join(launcher.pc_dir(self.pcs, "dev1"), "bindings"))
        with open(os.path.join(launcher.pc_dir(self.pcs, "dev1"), "bindings", "7.json"), "w") as f:
            f.write("{}")
        self.assertEqual(identity.lane_pc(self.pcs, "DESKTOP-1", 7, legacy="dev1"), "dev1")
        self.assertEqual(identity.lane_pc(self.pcs, "DESKTOP-1", 8, legacy="dev1"), "DESKTOP-1")
        self.assertEqual(identity.lane_pc(self.pcs, "DESKTOP-1", 7, legacy=None), "DESKTOP-1")


class DoctorAnywhere(unittest.TestCase):
    def test_a_clone_anywhere_passes_and_the_work_folder_is_named(self):
        env = {k: v for k, v in os.environ.items() if k != "FACTORY_PCS"}
        with mock.patch.dict(os.environ, env, clear=True):
            status, text, fix = doctor.check_pcs()
        self.assertEqual(status, doctor.OK, text)
        self.assertIn(identity.work_root(), text)
        self.assertNotIn("<pc>", text + (fix or ""))

    def test_an_override_that_names_a_missing_folder_fails(self):
        missing = os.path.join(_util.tempdir(self), "nowhere")
        with mock.patch.dict(os.environ, {"FACTORY_PCS": missing}):
            status, text, fix = doctor.check_pcs()
        self.assertEqual(status, doctor.FAIL)
        self.assertIn("FACTORY_PCS", text)


class Cli(unittest.TestCase):
    """--pc is an override: without it the CLI uses FACTORY_PC, else the computer's name; the person comes from the token."""

    def setUp(self):
        self.dir = _util.tempdir(self)
        self.bpath = os.path.join(self.dir, "boards.json")
        self.boards = B.FakeBoards(self.bpath)
        with open(self.bpath, encoding="utf-8") as f:
            data = json.load(f)
        data["me"] = ONE                                   # the stand-in's answer to «who is calling»
        with open(self.bpath, "w", encoding="utf-8") as f:
            json.dump(data, f)
        self.item = self.boards.create("Task", {"System.Title": "x", "System.State": "Ready"})["id"]

    def cli(self, *args, **env):
        import subprocess
        import sys
        full = dict(os.environ, PYTHONPATH=_util.LIB, **env)
        full.pop("TF_BUILD", None)
        r = subprocess.run([sys.executable, "-B", "-m", "factory", "--boards", "fake:" + self.bpath,
                            "--pcs", os.path.join(self.dir, "pcs")] + list(args), capture_output=True, text=True, env=full)
        return r.returncode, r.stdout, r.stderr

    def test_claim_without_pc_uses_factory_pc_and_the_tokens_person(self):
        code, out, err = self.cli("claim", str(self.item), FACTORY_PC="LAPTOP-2")
        self.assertEqual(code, 0, err)
        self.assertEqual(json.loads(out)["claim"], "Dev One — LAPTOP-2")
        self.assertTrue(os.path.exists(os.path.join(self.dir, "pcs", "LAPTOP-2", ".factory", "claims", "%d.json" % self.item)))
        code, _, err = self.cli("claim", str(self.item), FACTORY_PC="DESKTOP-1")      # the same person's other PC
        self.assertEqual(code, 3)
        self.assertIn("Dev One — LAPTOP-2", err)
        code, out, err = self.cli("release", str(self.item), "--pc", "LAPTOP-2", FACTORY_PC="DESKTOP-1")   # --pc overrides
        self.assertEqual(code, 0, err)

    def test_whoami_prints_the_person_the_pc_and_the_work_folder(self):
        code, out, err = self.cli("whoami", FACTORY_PC="LAPTOP-2")
        self.assertEqual(code, 0, err)
        got = json.loads(out)
        self.assertEqual((got["you"], got["pc"]), ("Dev One", "LAPTOP-2"))
        self.assertEqual(list(got)[:2], ["you", "sign-in"])     # item 28a: the name first; the e-mail only beside it
        self.assertEqual(got["work"], os.path.join(self.dir, "pcs"))


if __name__ == "__main__":
    unittest.main()
