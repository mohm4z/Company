"""The CLI entry point (python -m factory): exit codes and refusals as a person or an agent sees them."""
import json
import os
import subprocess
import sys
import unittest

import _util
from factory import boards as B


def cli(*args, cwd=None):
    env = dict(os.environ, PYTHONPATH=_util.LIB)
    env.pop("TF_BUILD", None)
    r = subprocess.run([sys.executable, "-m", "factory"] + list(args), capture_output=True, text=True, env=env, cwd=cwd)
    return r.returncode, r.stdout, r.stderr


class CliEntryTests(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self)
        self.bpath = os.path.join(self.dir, "boards.json")
        self.boards = B.FakeBoards(self.bpath)
        self.spec = "fake:" + self.bpath

    def test_spec_check_exit_codes(self):
        self.assertEqual(cli("spec-check", os.path.join(_util.FIXTURES, "spec_good.md"))[0], 0)
        code, out, _ = cli("spec-check", os.path.join(_util.FIXTURES, "spec_bad.md"), "--kind", "defect")
        self.assertEqual(code, 1)
        self.assertIn("AC-2 has no scenario", out)

    def test_spec_check_lane_kind_reads_excerpts_from_the_root(self):
        good = os.path.join(_util.FIXTURES, "lane-spec", "good-v3.md")
        code, out, _ = cli("spec-check", good, "--kind", "lane", "--root", _util.PROJECT)
        self.assertEqual((code, json.loads(out)["problems"]), (0, []))
        code, out, _ = cli("spec-check", good, "--kind", "lane", "--root", self.dir)
        self.assertEqual(code, 1)
        self.assertTrue(any(p.startswith("S11") for p in json.loads(out)["problems"]))
        code, _, err = cli("spec-check", good, "--kind", "lane", "--root", os.path.join(self.dir, "missing"))
        self.assertEqual(code, 2)
        self.assertIn("no such root", err)

    def test_claim_then_a_second_pc_is_refused(self):
        item = self.boards.create("Task", {"System.Title": "x", "System.State": "Ready"})["id"]
        pcs = os.path.join(self.dir, "pcs")
        code, out, _ = cli("--boards", self.spec, "--pcs", pcs, "claim", str(item), "--pc", "dev1")
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["generation"], 1)
        code, _, err = cli("--boards", self.spec, "--pcs", pcs, "claim", str(item), "--pc", "dev2")
        self.assertEqual(code, 3)
        self.assertIn("refused", err)
        self.assertIn("dev1", err)

    def test_publish_dry_run_writes_nothing(self):
        feature = self.boards.create("Feature", {"System.Title": "Cancel an order"})["id"]
        with open(os.path.join(_util.FIXTURES, "split.json"), encoding="utf-8") as f:
            split = json.load(f)
        split["feature"] = feature
        sp = os.path.join(self.dir, "split.json")
        with open(sp, "w", encoding="utf-8") as f:
            json.dump(split, f)
        code, out, _ = cli("--boards", self.spec, "publish", sp, "--dry-run")
        self.assertEqual(code, 0)
        self.assertEqual(len(json.loads(out)), 3)
        self.assertEqual(B.FakeBoards(self.bpath).children(feature), [])

    def test_no_command_runs_in_a_pipeline_any_more(self):
        # no build agent and no Azure pipeline: the gate commands and the person's queued completion are gone
        for cmd in (["gate-publish", "--pr", "41", "--post"], ["gate-complete", "--pr", "41"], ["complete", "41"]):
            with self.subTest(cmd=cmd[0]):
                self.assertEqual(cli(*cmd)[0], 2)

    def test_unknown_command_is_an_error(self):
        self.assertEqual(cli("deploy-everything")[0], 2)


if __name__ == "__main__":
    unittest.main()
