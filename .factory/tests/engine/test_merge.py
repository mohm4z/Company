"""Merges into a worktree: git's merge, the carried-lines proof, generated files, a hand-finished record, the lock, the gate."""
import json
import os
import subprocess
import threading
import time
import unittest

import _util
from factory import cycle, gitutil, journal, merge


def git(cwd, *args):
    return subprocess.run(["git", "-c", "core.quotepath=off"] + list(args), cwd=cwd, capture_output=True, text=True,
                          encoding="utf-8", check=True).stdout.strip()


def write(root, rel, text, mode="w"):
    path = os.path.join(root, *rel.split("/"))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, mode, encoding="utf-8", newline="") as f:
        f.write(text)


class Repo(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self, "factory-merge-")
        self.wt = os.path.join(self.dir, "repo")
        os.makedirs(self.wt)
        git(self.wt, "init", "-q", "-b", "main")
        git(self.wt, "config", "user.email", "t@t"); git(self.wt, "config", "user.name", "t")
        git(self.wt, "config", "core.autocrlf", "false")
        write(self.wt, "src/A.cs", "one\ntwo\nthree\n")
        write(self.wt, "db/Migrations/M1.cs", "m1\n")
        git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "base")
        self.base = git(self.wt, "rev-parse", "HEAD")

    def side(self, name, changes):
        git(self.wt, "checkout", "-q", "-b", name, self.base)
        for rel, text in changes.items():
            write(self.wt, rel, text)
        git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", name)
        sha = git(self.wt, "rev-parse", "HEAD")
        git(self.wt, "checkout", "-q", "main")
        return sha


class MergeIn(Repo):
    def test_up_to_date_fast_forward_and_one_merge_commit(self):
        self.assertEqual(merge.merge_in(self.wt, self.base, "m")["status"], "up-to-date")
        ahead = self.side("ahead", {"src/B.cs": "b\n"})
        self.assertEqual(merge.merge_in(self.wt, ahead, "m")["status"], "fast-forward")
        other = self.side("other", {"src/C.cs": "c\n"})
        write(self.wt, "src/D.cs", "d\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "ours")
        out = merge.merge_in(self.wt, other, "Merge other")
        self.assertEqual(out["status"], "merged")
        self.assertIn("Factory-Merge: clean", git(self.wt, "log", "-1", "--format=%B"))
        self.assertEqual(merge.check_merges(self.wt, self.base), [])

    def test_no_fast_forward_when_one_merge_commit_is_asked(self):
        ahead = self.side("ahead", {"src/B.cs": "b\n"})
        self.assertEqual(merge.merge_in(self.wt, ahead, "m", allow_ff=False)["status"], "merged")

    def test_a_dirty_tree_is_refused_and_left_as_it_is(self):
        other = self.side("other", {"src/C.cs": "c\n"})
        write(self.wt, "src/A.cs", "one\ntwo\nthree\nfour\n")
        with self.assertRaises(merge.MergeError):
            merge.merge_in(self.wt, other, "m")
        with open(os.path.join(self.wt, "src", "A.cs"), encoding="utf-8") as f:
            self.assertEqual(f.read(), "one\ntwo\nthree\nfour\n")

    def test_a_conflict_on_a_generated_file_aborts(self):
        other = self.side("other", {"db/Migrations/M1.cs": "theirs\n"})
        write(self.wt, "db/Migrations/M1.cs", "ours\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "ours")
        with self.assertRaises(merge.ProtectedConflict):
            merge.merge_in(self.wt, other, "m")
        self.assertEqual(subprocess.run(["git", "rev-parse", "-q", "--verify", "MERGE_HEAD"], cwd=self.wt,
                                        capture_output=True).returncode, 1)

    def test_a_conflict_waits_and_a_hand_resolution_needs_its_map(self):
        other = self.side("other", {"src/A.cs": "one\nTHEIRS\nthree\n"})
        write(self.wt, "src/A.cs", "one\nOURS\nthree\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "ours")
        out = merge.merge_in(self.wt, other, "m")
        self.assertEqual((out["status"], out["files"]), ("conflict", ["src/A.cs"]))
        with self.assertRaises(merge.MergeError):                 # still conflicted
            merge.resolved(self.wt)
        write(self.wt, "src/A.cs", "one\n<<<<<<< HEAD\nOURS\n=======\nTHEIRS\n>>>>>>> x\nthree\n")
        git(self.wt, "add", "src/A.cs")
        with self.assertRaises(merge.MergeError) as cm:
            merge.resolved(self.wt)
        self.assertIn("marker", str(cm.exception))
        write(self.wt, "src/A.cs", "one\nOURS\nthree\n")           # their line dropped
        git(self.wt, "add", "src/A.cs")
        with self.assertRaises(merge.MergeError) as cm:
            merge.resolved(self.wt)
        self.assertIn("missing: src/A.cs:2", str(cm.exception))
        mp = os.path.join(self.dir, "map.txt")
        write(self.dir, "map.txt", "missing: src/A.cs:2 => OURS (the newer rule replaces it)\n")
        done = merge.resolved(self.wt, mp)
        self.assertEqual((done["status"], done["mapped"]), ("resolved", 1))
        body = git(self.wt, "log", "-1", "--format=%B")
        self.assertIn("missing: src/A.cs:2 => OURS (the newer rule replaces it)", body)
        self.assertIn("Factory-Merge: by-hand", body)
        self.assertEqual(merge.check_merges(self.wt, self.base), [])

    def test_a_merge_with_no_record_is_found_before_the_push(self):
        other = self.side("other", {"src/C.cs": "c\n"})
        write(self.wt, "src/D.cs", "d\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "ours")
        git(self.wt, "merge", "-q", "--no-ff", "--no-edit", other)
        self.assertIn("no «Factory-Merge:» record", merge.check_merges(self.wt, self.base)[0])

    def test_a_record_that_says_clean_but_lost_lines_is_found(self):
        other = self.side("other", {"src/C.cs": "c1\nc2\n"})
        write(self.wt, "src/D.cs", "d\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "ours")
        git(self.wt, "merge", "-q", "--no-ff", "--no-commit", other)
        write(self.wt, "src/C.cs", "c1\n"); git(self.wt, "add", "src/C.cs")
        git(self.wt, "commit", "-qm", "m\n\nFactory-Merge: clean")
        self.assertIn("says clean but leaves out src/C.cs:2", merge.check_merges(self.wt, self.base)[0])

    def test_a_binary_is_carried_whole(self):
        git(self.wt, "checkout", "-q", "-b", "bin", self.base)
        with open(os.path.join(self.wt, "doc.bin"), "wb") as f:
            f.write(b"\x00\x01\x02binary")
        git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "bin")
        theirs = git(self.wt, "rev-parse", "HEAD")
        git(self.wt, "checkout", "-q", "main")
        write(self.wt, "src/D.cs", "d\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "ours")
        self.assertEqual(merge.merge_in(self.wt, theirs, "m")["status"], "merged")
        with open(os.path.join(self.wt, "doc.bin"), "rb") as f:
            self.assertEqual(f.read(), b"\x00\x01\x02binary")

    def test_crlf_lines_are_matched_as_lines(self):
        other = self.side("other", {"src/C.cs": "c1\r\nc2\r\n"})
        write(self.wt, "src/D.cs", "d\n"); git(self.wt, "add", "-A"); git(self.wt, "commit", "-qm", "ours")
        self.assertEqual(merge.merge_in(self.wt, other, "m")["status"], "merged")


class GitUtil(Repo):
    def test_an_arabic_name_with_a_space_comes_back_as_written(self):
        write(self.wt, "docs/ملف تجربة.md", "x\n")
        self.assertIn("docs/ملف تجربة.md", gitutil.changed_files(self.wt, self.base))

    def test_the_snapshot_leaves_build_output_out(self):
        before = gitutil.tree_hash(self.wt)
        write(self.wt, "src/bin/Debug/x.dll", "built\n")
        write(self.wt, "client/node_modules/p/index.js", "pkg\n")
        self.assertEqual(gitutil.tree_hash(self.wt), before)
        write(self.wt, "src/New.cs", "n\n")
        self.assertNotEqual(gitutil.tree_hash(self.wt), before)

    def test_the_lock_serialises_and_a_dead_holders_lock_is_stale(self):
        order = []

        def hold():
            with gitutil.repo_lock(self.wt, "merge", "main"):
                order.append("a-in"); time.sleep(0.6); order.append("a-out")
        th = threading.Thread(target=hold); th.start(); time.sleep(0.2)
        with gitutil.repo_lock(self.wt, "merge", "main", poll=0.1):
            order.append("b-in")
        th.join()
        self.assertEqual(order, ["a-in", "a-out", "b-in"])
        with self.assertRaises(gitutil.Locked):
            with gitutil.repo_lock(self.wt, "merge", "x"):
                with gitutil.repo_lock(self.wt, "merge", "x", wait=0.3, poll=0.1):
                    pass
        folder = os.path.join(gitutil.common_dir(self.wt), "factory-locks")
        import socket
        with open(os.path.join(folder, "merge-y.lock"), "w") as f:
            json.dump({"pid": 999999, "host": socket.gethostname()}, f)
        with gitutil.repo_lock(self.wt, "merge", "y", wait=0.5, poll=0.1):
            pass


class Gate(Repo):
    def test_a_gate_is_cut_once_and_takes_branches_one_at_a_time(self):
        pcs = os.path.join(self.dir, "pcs")
        a = self.side("feature/1-a-task", {"src/B.cs": "b\n"})
        b = self.side("feature/2-b-task", {"src/C.cs": "c\n"})
        cut = cycle.gate_cut(pcs, "lead1", "g1", self.wt, "main")
        self.assertEqual(cut["status"], "cut")
        self.assertEqual(cycle.gate_cut(pcs, "lead1", "g1", self.wt, "main")["status"], "already cut")
        self.assertEqual(cycle.gate_merge(pcs, "lead1", "g1", a)["status"], "merged")
        self.assertEqual(cycle.gate_merge(pcs, "lead1", "g1", b)["status"], "merged")
        with open(os.path.join(os.path.dirname(cut["worktree"]), "g1.json"), encoding="utf-8") as f:
            rec = json.load(f)
        self.assertEqual([m["ref"] for m in rec["merges"]], [a, b])
        self.assertEqual(rec["merges"][1]["pre"], rec["merges"][0]["head"])

    def test_a_half_made_gate_is_refused(self):
        pcs = os.path.join(self.dir, "pcs")
        os.makedirs(os.path.join(pcs, "lead1", ".factory", "gates", "g2"))
        with self.assertRaises(cycle.Refused):
            cycle.gate_cut(pcs, "lead1", "g2", self.wt, "main")


class Synced(unittest.TestCase):
    def test_a_merge_voids_verify_hunt_and_refute(self):
        d = _util.tempdir(self, "factory-synced-")
        p = journal.path_for(d, 9)
        lg = os.path.join(d, "x.log")
        with open(lg, "w") as f:
            f.write("ok\n")
        for s in ("spec", "argue", "code", "verify", "hunt"):
            journal.done(p, s, lg)
        journal.synced(p, "0" * 40, "merged")
        st = journal.state(p)
        self.assertEqual(st["done"], ["spec", "argue", "code"])
        self.assertEqual(st["next"], "verify")


if __name__ == "__main__":
    unittest.main()
