"""The stage journal, the reviewer runner's SEAT line, and the token count from transcripts."""
import json
import os
import shutil
import subprocess
import unittest
from unittest import mock

import _util
from factory import cost, journal, review
from factory.lane_spec import check_file as lane_check

GOOD = os.path.join(_util.FIXTURES, "lane-spec", "good-v3.md")
EXCERPT = os.path.join(_util.FIXTURES, "lane-spec", "excerpt.txt")


def log(folder, name, text="ran\nexit=0\n"):
    p = os.path.join(folder, name)
    with open(p, "w", encoding="utf-8") as f:
        f.write(text)
    return p


class Journal(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self, "factory-journal-")
        self.path = journal.path_for(self.dir, 7)

    def test_a_stage_is_done_only_with_its_log_written_first(self):
        with self.assertRaises(journal.JournalError):
            journal.done(self.path, "code", os.path.join(self.dir, "missing.log"))
        with self.assertRaises(journal.JournalError):
            journal.done(self.path, "code", log(self.dir, "empty.log", ""))
        journal.done(self.path, "spec", log(self.dir, "spec.log"))
        self.assertEqual(journal.state(self.path)["done"], ["spec"])

    def test_resume_starts_at_the_first_stage_with_no_done_line(self):
        for s in ("spec", "argue", "code"):
            journal.done(self.path, s, log(self.dir, s + ".log"))
        self.assertEqual(journal.state(self.path)["next"], "verify")

    def test_a_small_task_skips_argue_hunt_and_refute_not_code_or_verify(self):
        journal.done(self.path, "spec", log(self.dir, "spec.log"))
        self.assertEqual(journal.state(self.path, small=True)["next"], "code")
        for s in ("code", "verify"):
            journal.done(self.path, s, log(self.dir, s + ".log"))
        self.assertEqual(journal.state(self.path, small=True)["next"], "gate")

    def test_at_most_two_fix_rounds_in_order(self):
        with self.assertRaises(journal.JournalError):
            journal.done(self.path, "fix", log(self.dir, "f2.log"), round=2)
        journal.done(self.path, "fix", log(self.dir, "f1.log"), round=1)
        with self.assertRaises(journal.JournalError):
            journal.done(self.path, "fix", log(self.dir, "f1b.log"), round=1)
        journal.done(self.path, "fix", log(self.dir, "f2.log"), round=2)
        with self.assertRaises(journal.JournalError) as cm:
            journal.done(self.path, "fix", log(self.dir, "f3.log"), round=3)
        self.assertIn("at most 2", str(cm.exception))
        self.assertEqual(journal.state(self.path)["fixes_left"], 0)

    def test_a_cut_last_line_is_absent_and_a_bad_middle_line_stops_the_read(self):
        journal.done(self.path, "spec", log(self.dir, "spec.log"))
        with open(self.path, "ab") as f:
            f.write(b'{"event": "done", "stage": "argue"')            # a write cut before its LF
        self.assertEqual(journal.state(self.path)["done"], ["spec"])
        with open(self.path, "ab") as f:
            f.write(b"\n")                                            # now it is a whole, malformed line
        with self.assertRaises(journal.JournalError):
            journal.state(self.path)

    def test_lines_are_ascii_with_u2028_escaped(self):
        journal.done(self.path, "spec", log(self.dir, "spec.log"), note="a b")
        with open(self.path, "rb") as f:
            data = f.read()
        self.assertEqual(data.count(b"\n"), 1)
        self.assertIn(b"\\u2028", data)

    def test_a_stop_and_a_report_write_their_note_first(self):
        folder = os.path.join(self.dir, "task")
        journal.stopped(self.path, "verify", 1, "x" * 5000, folder)
        journal.stopped(self.path, "verify", 1, "again", folder)
        journal.reported(self.path, 1, "the report", folder)
        self.assertTrue(os.path.isfile(os.path.join(folder, "stop-r1-1.md")))
        self.assertTrue(os.path.isfile(os.path.join(folder, "stop-r1-2.md")))
        with open(os.path.join(folder, "stop-r1-1.md"), encoding="utf-8") as f:
            self.assertLess(len(f.read()), 4100)
        self.assertEqual(len(journal.state(self.path)["stopped"]), 2)


class Reviewer(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self, "factory-review-")
        self.wt = os.path.join(self.dir, "wt")
        rel = os.path.relpath(EXCERPT, _util.PROJECT)
        os.makedirs(os.path.join(self.wt, os.path.dirname(rel)))
        shutil.copy(EXCERPT, os.path.join(self.wt, rel))
        spec = os.path.join(self.wt, "specs", "F", "tasks", "7", "SPEC.md")
        os.makedirs(os.path.dirname(spec))
        shutil.copy(GOOD, spec)
        self.binding = {"item": 7, "worktree": self.wt, "spec": "specs/F/tasks/7/SPEC.md", "base_sha": "0" * 40}
        self.jpath = journal.path_for(self.dir, 7)
        self.folder = os.path.join(self.dir, "task")
        self.codex = os.path.join(self.dir, "codex.exe")
        with open(self.codex, "w") as f:
            f.write("")
        self.config = {"model": "m", "effort": "high"}
        signed = mock.patch.object(review, "signed_in", lambda binary, run=None: True)   # never the real Codex
        signed.start()
        self.addCleanup(signed.stop)

    def fake(self, answer=None, log_text="", code=0, timeout=False):
        calls = []

        def runner(cmd, stdin, stdout, stderr, timeout):
            calls.append(cmd)
            if timeout_flag:
                raise subprocess.TimeoutExpired(cmd, timeout)
            stdout.write(log_text.encode())
            if answer is not None:
                with open(cmd[cmd.index("-o") + 1], "w", encoding="utf-8") as f:
                    f.write(answer)
            return subprocess.CompletedProcess(cmd, code)
        timeout_flag = timeout
        runner.calls = calls
        return runner

    def test_a_failing_spec_asks_no_model(self):
        with open(os.path.join(self.wt, "specs", "F", "tasks", "7", "SPEC.md"), "w", encoding="utf-8") as f:
            f.write("<!-- spec-template: 3 -->\n")
        runner = self.fake(answer="SOUND")
        code, line = review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check, self.codex, runner)
        self.assertEqual((code, line), (1, "SEAT argue codex=not-asked asked=0 answered=0"))
        self.assertEqual(runner.calls, [])
        with open(os.path.join(self.folder, "argue-codex.log"), encoding="utf-8") as f:
            self.assertIn("exit=1", f.read())

    def test_an_answer_is_recorded_and_the_flags_are_pinned(self):
        runner = self.fake(answer="SOUND — no exploitable gaps found.")
        code, line = review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check, self.codex, runner)
        self.assertEqual((code, line), (0, "SEAT argue codex=answered asked=1 answered=1"))
        cmd = runner.calls[0]
        for flag in ("-s", "read-only", "-m", "m", "--skip-git-repo-check", 'model_reasoning_effort="high"', "-"):
            self.assertIn(flag, cmd)
        self.assertEqual(journal.state(self.jpath)["seats"][0]["status"], "answered")

    def test_a_refusal_is_read_from_the_log_and_never_asked_again(self):
        runner = self.fake(answer=None, log_text="error: insufficient balance\n", code=1)
        code, line = review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check, self.codex, runner)
        self.assertEqual(line, "SEAT argue codex=refused asked=1 answered=0")
        again = self.fake(answer="SOUND")
        code, line = review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check, self.codex, again)
        self.assertEqual(line, "SEAT argue codex=not-asked asked=0 answered=0")
        self.assertEqual(again.calls, [])

    def test_silence_and_a_sandbox_apology_are_silent(self):
        code, line = review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check, self.codex,
                                self.fake(timeout=True))
        self.assertEqual(line, "SEAT argue codex=silent asked=1 answered=0")
        code, line = review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check, self.codex,
                                self.fake(answer="Couldn't write the file: read-only sandbox"))
        self.assertEqual(line, "SEAT argue codex=silent asked=1 answered=0")

    def test_no_reviewer_configured_is_not_asked_with_one_seat_line(self):
        code, line = review.run("argue", self.binding, self.jpath, self.folder, {}, lane_check, self.codex, self.fake())
        self.assertEqual(line, "SEAT argue codex=not-asked asked=0 answered=0")
        with open(os.path.join(self.folder, "argue-codex.log"), encoding="utf-8") as f:
            self.assertEqual(f.read().count("SEAT "), 1)

    # ---- item 32: a reviewer missing anyway stops the argue before the spec is argued, with the setup step to finish.

    def test_a_missing_reviewer_stops_the_argue_and_names_the_setup_step(self):
        said = []
        runner = self.fake(answer="SOUND")
        code, line = review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check,
                                os.path.join(self.dir, "no-codex-here.exe"), runner, say=said.append)
        self.assertEqual((code, line), (1, "SEAT argue codex=not-asked asked=0 answered=0"))
        self.assertEqual(runner.calls, [])                              # no model asked
        self.assertEqual(len(said), 1)
        self.assertIn("not installed", said[0])
        self.assertIn("«reviewer»", said[0])                            # the setup step to finish
        self.assertIn("setup.ps1", said[0])
        self.assertIn("not argued", said[0])
        self.assertEqual(journal.state(self.jpath)["seats"][0]["status"], "not-asked")   # the code gate stays closed

    def test_a_reviewer_not_signed_in_stops_the_argue_with_the_persons_step(self):
        said = []
        runner = self.fake(answer="SOUND")
        with mock.patch.object(review, "signed_in", lambda binary, run=None: False):
            code, line = review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check, self.codex,
                                    runner, say=said.append)
        self.assertEqual((code, runner.calls), (1, []))
        self.assertIn("codex login", said[0])
        self.assertIn("«reviewer»", said[0])

    def test_the_reviewer_is_checked_before_the_spec(self):
        # the developer learns it at once, before the spec is worked over for an argue that cannot run
        with open(os.path.join(self.wt, "specs", "F", "tasks", "7", "SPEC.md"), "w", encoding="utf-8") as f:
            f.write("<!-- spec-template: 3 -->\n")
        said = []
        review.run("argue", self.binding, self.jpath, self.folder, self.config, lane_check,
                   os.path.join(self.dir, "no-codex-here.exe"), self.fake(), say=said.append)
        self.assertIn("«reviewer»", said[0])

    def test_the_reviewer_is_the_manifests_pinned_command_on_path(self):
        entry = review.reviewer_entry()
        self.assertEqual(review.codex_binary(which=lambda c: "C:/npm/%s.cmd" % c if c == entry["cmd"] else None),
                         "C:/npm/codex.cmd")
        self.assertIsNone(review.codex_binary(which=lambda c: None))

    def test_factory_argue_prints_the_stop_line_before_its_seat_line(self):
        import io
        import contextlib
        from factory import __main__ as cli
        b = dict(self.binding)
        out = io.StringIO()
        with mock.patch.object(cli, "_binding_of", lambda a: b), \
                mock.patch.object(cli, "_task_paths", lambda b: (self.jpath, self.folder)), \
                mock.patch.object(review, "codex_binary", lambda explicit=None, which=None: None), \
                contextlib.redirect_stdout(out):
            code = cli.main(["argue"])
        lines = out.getvalue().splitlines()
        self.assertEqual(code, 1)
        self.assertTrue(lines[0].startswith("stopped: "), lines)
        self.assertIn("«reviewer»", lines[0])
        self.assertEqual(lines[-1], "SEAT argue codex=not-asked asked=0 answered=0")

    def test_the_hunt_leaves_secret_files_out_of_the_diff(self):
        git = lambda *a: subprocess.run(["git", "-C", self.wt] + list(a), capture_output=True, text=True, check=True).stdout.strip()
        git("init", "-q"); git("config", "user.email", "t@t"); git("config", "user.name", "t")
        git("add", "-A"); git("commit", "-qm", "base")
        base = git("rev-parse", "HEAD")
        os.makedirs(os.path.join(self.wt, "src"))
        with open(os.path.join(self.wt, "src", "A.cs"), "w") as f:
            f.write("class A {}\n")
        with open(os.path.join(self.wt, "src", "prod.env"), "w") as f:
            f.write("TOKEN=sentinel-secret-value\n")
        git("add", "-A"); git("commit", "-qm", "change")
        runner = self.fake(answer="CLEAN — no defects found.")
        code, line = review.run("hunt", dict(self.binding, base_sha=base), self.jpath, self.folder, self.config, None,
                                self.codex, runner)
        self.assertEqual(code, 0)
        with open(os.path.join(self.folder, "hunt-codex-prompt.txt"), encoding="utf-8") as f:
            sent = f.read()
        self.assertIn("class A", sent)
        self.assertNotIn("sentinel-secret-value", sent)
        self.assertIn("1 secret file(s) left out", sent)


class Cost(unittest.TestCase):
    def test_the_worktrees_messages_are_summed_once_each(self):
        d = _util.tempdir(self, "factory-cost-")
        wt = os.path.join(d, "wt")
        proj = os.path.join(d, "projects", "p")
        os.makedirs(proj)
        u = {"input_tokens": 10, "output_tokens": 5, "cache_read_input_tokens": 100}
        lines = [{"cwd": wt, "sessionId": "s1", "message": {"id": "m1", "usage": u}},
                 {"cwd": wt, "sessionId": "s1", "message": {"id": "m1", "usage": u}},          # the same message, streamed twice
                 {"cwd": os.path.join(wt, "src"), "sessionId": "s1", "message": {"id": "m2", "usage": u}},
                 {"cwd": os.path.join(d, "other"), "sessionId": "s2", "message": {"id": "m3", "usage": u}}]
        with open(os.path.join(proj, "t.jsonl"), "w", encoding="utf-8") as f:
            f.write("\n".join(json.dumps(l) for l in lines) + "\nnot json\n")
        got = cost.usage(wt, root=os.path.join(d, "projects"))
        self.assertEqual((got["input_tokens"], got["output_tokens"], got["cache_read_input_tokens"], got["messages"],
                          got["sessions"]), (20, 10, 200, 2, 1))


if __name__ == "__main__":
    unittest.main()
