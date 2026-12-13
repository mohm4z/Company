"""The lead's release to the main branches, the retention prune, the PR conflict probe and factory.json read fail-closed."""
import json
import os
import subprocess
import time
import unittest

import _util
from factory import boards as B
from factory import cycle, gatekeeper, gitutil, selection


def git(cwd, *a):
    return subprocess.run(["git"] + list(a), cwd=cwd, check=True, capture_output=True, text=True).stdout.strip()


def write(root, rel, text):
    path = os.path.join(root, *rel.split("/"))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


class FakeApi:
    def __init__(self):
        self.created = []

    def repo_id(self, name):
        return "r1"

    def find_pr(self, repo, source, target):
        return None

    def create_pr(self, repo, body):
        self.created.append(body)
        return 100 + len(self.created)


class Release(unittest.TestCase):
    def setUp(self):
        self.d = _util.tempdir(self, "factory-release-")
        self.origin = os.path.join(self.d, "origin.git")
        git(self.d, "init", "-q", "--bare", "-b", "main", self.origin)
        self.wt = os.path.join(self.d, "wt")
        git(self.d, "clone", "-q", self.origin, self.wt)
        git(self.wt, "config", "user.email", "t@t"); git(self.wt, "config", "user.name", "t")
        write(self.wt, ".gitignore", ".verify/\n")
        write(self.wt, "a.txt", "one\n")
        git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "base")
        for b in ("main", "development"):
            git(self.wt, "push", "-q", "origin", "HEAD:refs/heads/" + b)
        git(self.wt, "checkout", "-q", "-b", "sprint/01")
        write(self.wt, "b.txt", "work\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "work")
        git(self.wt, "push", "-q", "origin", "sprint/01")

    def green(self):
        os.makedirs(os.path.join(self.wt, ".verify"), exist_ok=True)
        with open(os.path.join(self.wt, ".verify", "evidence.json"), "w") as f:
            json.dump({"ok": True, "selection": {"full": True}, "tree": gitutil.tree_hash(self.wt),
                       "counts": {"passed": 9, "failed": 0}}, f)

    def test_without_check_whole_nothing_opens(self):
        with self.assertRaises(cycle.Refused):
            cycle.release(FakeApi(), self.wt, ["main"], "r")

    def test_an_unpushed_branch_is_refused(self):
        write(self.wt, "c.txt", "x\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "local")
        self.green()
        with self.assertRaises(cycle.Refused) as cm:
            cycle.release(FakeApi(), self.wt, ["main"], "r")
        self.assertIn("push it first", str(cm.exception))

    def test_one_pr_per_target_in_order(self):
        self.green()
        api = FakeApi()
        out = cycle.release(api, self.wt, ["main", "development"], "r")
        self.assertEqual([t["target"] for t in out["targets"]], ["main", "development"])
        self.assertEqual([b["targetRefName"] for b in api.created], ["refs/heads/main", "refs/heads/development"])

    def test_a_conflicting_target_stops_and_names_its_helper(self):
        git(self.wt, "checkout", "-q", "-b", "dev-side", "main")
        write(self.wt, "b.txt", "other\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "dev")
        git(self.wt, "push", "-q", "origin", "HEAD:refs/heads/development")
        git(self.wt, "checkout", "-q", "sprint/01")
        self.green()
        api = FakeApi()
        out = cycle.release(api, self.wt, ["main", "development"], "r")
        self.assertEqual(out["targets"][1]["status"], "stopped")
        self.assertIn("sprint/01-development", out["targets"][1]["why"])
        self.assertEqual(len(api.created), 1)

    def test_a_helper_that_changes_another_file_needs_a_source_change(self):
        git(self.wt, "checkout", "-q", "-b", "dev-side", "main")
        write(self.wt, "b.txt", "other\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "dev")
        git(self.wt, "push", "-q", "origin", "HEAD:refs/heads/development")
        git(self.wt, "checkout", "-q", "-b", "sprint/01-development", "sprint/01")
        subprocess.run(["git", "merge", "-q", "origin/development"], cwd=self.wt, capture_output=True)
        git(self.wt, "fetch", "-q", "origin")
        subprocess.run(["git", "merge", "-q", "origin/development"], cwd=self.wt, capture_output=True)
        write(self.wt, "b.txt", "resolved\n"); write(self.wt, "a.txt", "one\nsneaked in\n")
        git(self.wt, "add", "b.txt", "a.txt"); git(self.wt, "commit", "-qm", "resolve")
        git(self.wt, "push", "-q", "origin", "sprint/01-development")
        git(self.wt, "checkout", "-q", "sprint/01")
        self.green()
        out = cycle.release(FakeApi(), self.wt, ["development"], "r")
        self.assertEqual(out["targets"][0]["status"], "stopped")
        self.assertIn("source change required", out["targets"][0]["why"])
        self.assertIn("a.txt", out["targets"][0]["why"])


class Probe(unittest.TestCase):
    def test_merge_tree_names_the_conflicts(self):
        d = _util.tempdir(self, "factory-probe-")
        git(d, "init", "-q", "-b", "main"); git(d, "config", "user.email", "t@t"); git(d, "config", "user.name", "t")
        write(d, "x.txt", "1\n"); git(d, "add", "-A"); git(d, "commit", "-qm", "b")
        git(d, "checkout", "-q", "-b", "o"); write(d, "x.txt", "2\n"); git(d, "commit", "-qam", "o")
        git(d, "checkout", "-q", "main"); write(d, "x.txt", "3\n"); git(d, "commit", "-qam", "m")
        self.assertEqual(gatekeeper.probe(d, "main", "o"), ["x.txt"])
        git(d, "checkout", "-q", "-b", "p", "main~1"); write(d, "y.txt", "y\n"); git(d, "add", "-A"); git(d, "commit", "-qm", "p")
        self.assertEqual(gatekeeper.probe(d, "main", "p"), [])


class Prune(unittest.TestCase):
    def test_only_landed_items_past_the_days_go_and_a_dry_run_moves_nothing(self):
        d = _util.tempdir(self, "factory-prune-")
        bp = os.path.join(d, "boards.json")
        boards = B.FakeBoards(bp)
        old = boards.create("Task", {cycle.FIELD_LANDED: "PR 1 " + "a" * 40})["id"]
        fresh = boards.create("Task", {})["id"]
        folder = os.path.join(d, "pcs", "dev1", ".factory", "bindings")
        os.makedirs(folder)
        for item in (old, fresh):
            st = os.path.join(d, "state%d" % item); os.makedirs(st)
            with open(os.path.join(folder, "%d.json" % item), "w") as f:
                json.dump({"item": item, "worktree": os.path.join(d, "gone%d" % item), "state_dir": st}, f)
        past = time.time() - 40 * 86400
        os.utime(os.path.join(folder, "%d.json" % old), (past, past))
        plan = cycle.prune(boards, os.path.join(d, "pcs"), "dev1")
        self.assertEqual([e["item"] for e in plan["remove"]], [old])
        self.assertEqual([k["why"] for k in plan["kept"]], ["not landed"])
        self.assertTrue(os.path.isdir(os.path.join(d, "state%d" % old)))
        cycle.prune(boards, os.path.join(d, "pcs"), "dev1", apply=True)
        self.assertFalse(os.path.exists(os.path.join(d, "state%d" % old)))
        self.assertTrue(os.path.exists(os.path.join(folder, "%d.json" % fresh)))


class Config(unittest.TestCase):
    def test_an_unknown_or_prototype_key_is_refused(self):
        d = _util.tempdir(self, "factory-config-")
        write(d, "factory.json", json.dumps({"verify": {}, "_note": "a comment"}))
        self.assertIn("verify", selection.load_config(d))
        write(d, "factory.json", json.dumps({"verfy": {}}))
        with self.assertRaises(selection.ConfigError):
            selection.load_config(d)
        write(d, "factory.json", json.dumps({"verify": {"__proto__": {"x": 1}}}))
        with self.assertRaises(selection.ConfigError):
            selection.load_config(d)


if __name__ == "__main__":
    unittest.main()
