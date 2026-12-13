"""Item 31: a task runs in the developer's own session. No terminal tab, no second claude process, no command the developer types.

The guard (tools/hooks/command_guard.py, the one PreToolUse hook of .claude/settings.json) finds the task of a write by the write's
own path: a write inside <work>/<pc>/wt/<id>/ is judged by task <id>'s binding, <work>/<pc>/.factory/bindings/<id>.json, whatever
session makes it. A session's open task is the one its own record names (<work>/<pc>/.factory/active/<session>.json, written by
`factory start` and `factory resume` from CLAUDE_CODE_SESSION_ID): while it holds one, the clone is not written. A session with no
record keeps today's rules.
"""
import io
import json
import os
import re
import shutil
import subprocess
import sys
import unittest
from unittest import mock

import _util
from factory import binding as BND
from factory import boards as B
from factory import claims, cycle, launcher

HOOKS = os.path.join(_util.ROOT, "tools", "hooks")


def kit_clone(root):
    """A clone at <root>/clone holding the kit's guard, its rules and the factory package, in the product's layout."""
    clone = os.path.join(root, "clone")
    tools = os.path.join(clone, ".factory", "tools")
    os.makedirs(os.path.join(clone, ".git"))
    os.makedirs(os.path.join(tools, "guards"))
    for name in ("command_guard.py", "git_pointer.py", "token_probe.py"):
        os.makedirs(os.path.join(tools, "hooks"), exist_ok=True)
        shutil.copy(os.path.join(HOOKS, name), os.path.join(tools, "hooks"))
    shutil.copy(os.path.join(_util.ROOT, "tools", "guards", "command-rules.json"), os.path.join(tools, "guards"))
    shutil.copytree(os.path.join(_util.ROOT, "tools", "factory"), os.path.join(tools, "factory"),
                    ignore=shutil.ignore_patterns("__pycache__"))
    for top in ("backend", "docs"):
        os.makedirs(os.path.join(clone, top))
    return clone


def bind(work, pc, item, paths, code_gate=False, profile="coder"):
    """Task <item>'s worktree folder and binding under <work>/<pc>, as launcher.launch leaves them."""
    wt = os.path.join(work, pc, "wt", str(item))
    os.makedirs(wt, exist_ok=True)
    bpath = os.path.join(work, pc, ".factory", "bindings", "%d.json" % item)
    b = {"item": item, "generation": 1, "pc": pc, "claim": pc, "profile": profile, "class": "W", "worktree": wt, "paths": paths,
         "state_dir": os.path.join(work, pc, ".factory", "sessions", "%d-g1" % item), "boards": "fake:none", "feature": "F",
         "branch": "task/%d-some-work" % item, "base_sha": "0" * 40, "code_gate": code_gate}
    BND.save(b, bpath)
    return BND.load(bpath)


class TaskGuard(unittest.TestCase):
    """The guard judges a write by its path: the task worktree it lands in, or the clone while the session holds a task."""

    def setUp(self):
        self.dir = _util.tempdir(self, "factory-task-guard-")
        self.clone = kit_clone(self.dir)
        self.work = self.clone + "-work"
        self.guard = os.path.join(self.clone, ".factory", "tools", "hooks", "command_guard.py")
        self.a = bind(self.work, "dev1", 7, ["src/A/**", "tests/A/**"])
        self.b = bind(self.work, "dev1", 8, ["src/B/**"])

    def answer(self, tool, given, session="s-one", agent=None, cwd=None, role=None):
        call = {"hook_event_name": "PreToolUse", "session_id": session, "cwd": cwd or self.clone, "tool_name": tool,
                "tool_input": given}
        if agent:
            call.update(agent_id="a1", agent_type=agent)
        env = {k: v for k, v in os.environ.items()
               if k not in ("FACTORY_PCS", "FACTORY_BINDING", "CLAUDE_CODE_SESSION_ID", "KIT_ROLE")}
        env.update(KIT_TOKEN_STATE="ok", KIT_WORK=os.path.join(self.dir, "kit-work"), **({"KIT_ROLE": role} if role else {}))
        run = subprocess.run([sys.executable, "-I", self.guard], input=json.dumps(call), capture_output=True, text=True,
                             encoding="utf-8", timeout=60, env=env)
        self.assertEqual(run.returncode, 0, run.stderr)
        if not run.stdout.strip():
            return "allowed", ""
        said = json.loads(run.stdout)
        decision = said.get("hookSpecificOutput", {}).get("permissionDecision")
        reason = said.get("hookSpecificOutput", {}).get("permissionDecisionReason", "")
        return ("refused" if decision == "deny" else decision or "warned:" + said.get("systemMessage", "")), reason

    def write(self, path, **kw):
        return self.answer("Write", {"file_path": path, "content": "x"}, **kw)

    def shell(self, command, **kw):
        return self.answer("Bash", {"command": command}, **kw)

    def in_a(self, *parts):
        return os.path.join(self.a["worktree"], *parts)

    def in_b(self, *parts):
        return os.path.join(self.b["worktree"], *parts)

    def take(self, binding, session="s-one"):
        BND.activate(binding, session)

    # -- a write in a task's worktree is judged by that task's paths

    def test_a_write_inside_the_tasks_paths_is_allowed(self):
        self.assertEqual(self.write(self.in_a("src", "A", "Cancel.cs"))[0], "allowed")
        self.assertEqual(self.write(self.in_a("tests", "A", "CancelTests.cs"), agent="coder")[0], "allowed")

    def test_a_write_outside_the_tasks_paths_is_refused(self):
        said, why = self.write(self.in_a("src", "Other", "X.cs"))
        self.assertEqual(said, "refused")
        self.assertIn("outside the item's paths", why)
        self.assertEqual(self.write(self.in_a(".claude", "settings.json"))[0], "refused")      # protected, whatever the paths

    def test_shell_writes_in_the_worktree_are_judged_by_the_same_paths(self):
        self.assertEqual(self.shell('echo x > "%s"' % self.in_a("src", "A", "n.txt"))[0], "allowed")
        self.assertEqual(self.shell('echo x > "%s"' % self.in_a("src", "Other", "n.txt"))[0], "refused")
        self.assertEqual(self.shell('cd "%s" && mkdir src/Other/new' % self.a["worktree"])[0], "refused")
        self.assertEqual(self.shell('rm "%s"' % self.in_a("src", "Other", "old.cs"))[0], "refused")
        self.assertEqual(self.shell("sed -i s/a/b/ '%s'" % self.in_a("src", "Other", "x.cs"))[0], "refused")
        self.assertEqual(self.answer("PowerShell", {"command": "Remove-Item -Path '%s'" % self.in_a("src", "Other", "x.cs")})[0],
                         "refused")
        self.assertEqual(self.answer("PowerShell", {"command": "Set-Content -Path '%s' -Value 1" % self.in_a("src", "A", "x.cs")})[0],
                         "allowed")

    def test_only_the_tasks_coder_writes_there_among_the_sub_agents(self):
        self.assertEqual(self.write(self.in_a("src", "A", "X.cs"), agent="coder")[0], "allowed")
        said, why = self.write(self.in_a("src", "A", "X.cs"), agent="general-purpose")
        self.assertEqual(said, "refused")
        self.assertIn("general-purpose", why)

    def test_the_main_session_writes_the_tasks_spec_and_the_coder_waits_for_the_code_gate(self):
        gated = bind(self.work, "dev1", 9, ["src/C/**"], code_gate=True)
        wt = gated["worktree"]
        self.assertEqual(self.write(os.path.join(wt, "specs", "F", "tasks", "9", "SPEC.md"))[0], "allowed")
        said, why = self.write(os.path.join(wt, "src", "C", "X.cs"), agent="coder")
        self.assertEqual(said, "refused")
        self.assertIn("code-gate", why)
        self.assertEqual(self.write(os.path.join(wt, "specs", "F", "tasks", "9", "SPEC.md"), agent="coder")[0], "refused")

    def test_a_revoked_or_missing_binding_refuses_every_write_in_its_worktree(self):
        BND.revoke(self.a, "item 7 is now claimed by dev2")
        said, why = self.write(self.in_a("src", "A", "X.cs"))
        self.assertEqual(said, "refused")
        self.assertIn("dev2", why)
        os.makedirs(os.path.join(self.work, "dev1", "wt", "12"))
        self.assertEqual(self.write(os.path.join(self.work, "dev1", "wt", "12", "src", "A", "X.cs"))[0], "refused")

    # -- two tasks of one developer on one PC

    def test_a_write_for_task_a_is_never_let_through_under_task_bs_paths(self):
        said, why = self.write(self.in_a("src", "B", "X.cs"))               # B's paths, A's worktree: A's paths judge it
        self.assertEqual(said, "refused")
        self.assertIn("src/b/x.cs", why.lower())
        self.assertEqual(self.shell('cp "%s" "%s"' % (self.in_b("src", "B", "X.cs"), self.in_a("src", "B", "X.cs")))[0], "refused")
        self.assertEqual(self.write(os.path.join(self.a["worktree"], "..", "8", "src", "A", "X.cs"))[0], "refused")

    def test_a_session_on_task_a_writes_nothing_in_task_bs_worktree(self):
        self.take(self.a)
        said, why = self.write(self.in_b("src", "B", "X.cs"))
        self.assertEqual(said, "refused")
        self.assertIn("task 7", why)
        self.assertEqual(self.write(self.in_b("src", "B", "X.cs"), session="s-two")[0], "allowed")
        self.take(self.b, "s-two")
        self.assertEqual(self.write(self.in_b("src", "B", "X.cs"), session="s-two")[0], "allowed")
        self.assertEqual(self.write(self.in_a("src", "A", "X.cs"), session="s-two")[0], "refused")

    # -- while a task is open in the session, the clone is not written

    def test_a_write_elsewhere_in_the_clone_is_refused_while_the_session_holds_a_task(self):
        self.take(self.a)
        said, why = self.write(os.path.join(self.clone, "backend", "X.cs"))
        self.assertEqual(said, "refused")
        self.assertIn(self.a["worktree"].lower(), why.lower())
        self.assertEqual(self.write(os.path.join(self.clone, "backend", "X.cs"), agent="coder")[0], "refused")
        self.assertEqual(self.shell("echo x > docs/notes.md")[0], "refused")
        self.assertEqual(self.shell("cd backend && touch X.cs")[0], "refused")
        self.assertEqual(self.answer("PowerShell", {"command": "New-Item -Path docs -Name n.md"})[0], "refused")
        self.assertEqual(self.write(self.in_a("src", "A", "X.cs"))[0], "allowed")
        self.assertEqual(self.write(os.path.join(self.work, "dev1", ".factory", "tasks", "7", "argue.log"))[0], "allowed")

    def test_the_task_records_are_the_factorys_alone(self):
        for part in (("bindings", "7.json"), ("active", "s-one.json"), ("sessions", "7-g1", "code-gate.json"), ("journal", "7.jsonl"),
                     ("claims", "7.json")):
            with self.subTest(part=part):
                self.assertEqual(self.write(os.path.join(self.work, "dev1", ".factory", *part))[0], "refused")
        self.assertEqual(self.shell('rm "%s"' % os.path.join(self.work, "dev1", ".factory", "active", "s-one.json"))[0], "refused")

    def test_a_finished_or_revoked_task_is_no_longer_the_sessions(self):
        self.take(self.a)
        BND.deactivate(self.a, "s-one")
        self.assertEqual(self.write(os.path.join(self.clone, "backend", "X.cs"))[0], "allowed")
        self.take(self.a)
        BND.revoke(self.a, "lost")
        self.assertEqual(self.write(os.path.join(self.clone, "backend", "X.cs"))[0], "allowed")

    # -- 31a: the session reads its own task and story itself

    def test_31a_the_session_reads_its_own_task_from_boards_with_no_command_typed(self):
        self.take(self.a)
        for role in (None, "developer"):
            with self.subTest(role=role):
                for line in ("factory show", "factory show 7 100", "python -m factory show 7", "factory inbox --repo . --json",
                             "factory journal"):
                    self.assertEqual(self.shell(line, role=role)[0], "allowed", line)
                self.assertEqual(self.shell("factory show 7", role=role, agent="command-runner")[0], "allowed")
        self.assertEqual(self.shell("factory merge 5", role="developer")[0], "refused")             # the lead's, as before
        self.assertEqual(self.shell("factory verify --base abc")[0], "refused")                    # a worker's, as before

    # -- a session with no task keeps today's rules

    def test_a_session_with_no_task_keeps_todays_rules(self):
        self.take(self.a, "s-other")
        self.assertEqual(self.write(os.path.join(self.clone, "backend", "X.cs"))[0], "allowed")
        self.assertEqual(self.write(os.path.join(self.clone, "stray.txt"))[0], "refused")              # today's top-level rule
        self.assertEqual(self.write(os.path.join(self.clone, "backend", "X.cs"), agent="general-purpose")[0], "refused")
        self.assertEqual(self.shell("echo x > docs/notes.md")[0], "allowed")
        self.assertEqual(self.write(os.path.join(self.dir, "elsewhere", "n.md"))[0], "allowed")
        self.assertEqual(self.write(os.path.join(self.clone, "backend", "X.cs"), session="")[0], "allowed")


class Launcher(unittest.TestCase):
    """The launcher prepares the task and binds nothing to a process: no terminal, no second claude."""

    def setUp(self):
        self.dir = _util.tempdir(self, "factory-task-launch-")
        origin = os.path.join(self.dir, "origin.git")
        self.repo = os.path.join(self.dir, "repo")
        git = lambda cwd, *a: subprocess.run(["git", *a], cwd=cwd, check=True, capture_output=True, text=True)
        git(self.dir, "init", "-q", "--bare", "-b", "main", origin)
        git(self.dir, "clone", "-q", origin, self.repo)
        git(self.repo, "config", "user.email", "t@t"); git(self.repo, "config", "user.name", "t")
        shutil.copy(os.path.join(_util.FIXTURES, "factory.json"), os.path.join(self.repo, "factory.json"))
        git(self.repo, "add", "factory.json"); git(self.repo, "commit", "-qm", "base")
        git(self.repo, "push", "-q", "origin", "HEAD:main"); git(self.repo, "push", "-q", "origin", "HEAD:sprint/01")
        git(self.repo, "fetch", "-q", "origin")
        self.pcs = os.path.join(self.dir, "repo-work")
        bpath = os.path.join(self.dir, "boards.json")
        self.boards = B.FakeBoards(bpath)
        self.spec = "fake:" + bpath
        self.item = self.boards.create("Task", {"System.Title": "Cancel endpoint", "System.State": "Ready",
                                                B.FIELD_PATHS: "src/Orders.Api/Cancel/**"})["id"]
        self.env = mock.patch.dict(os.environ, {BND.SESSION_ENV: "s-one"})
        self.env.start()
        self.addCleanup(self.env.stop)
        os.environ.pop(BND.ENV_VAR, None)

    def start(self):
        """factory start, every process it starts recorded: git alone, never claude, a terminal or a shell."""
        real, started = subprocess.Popen, []

        def popen(args, *a, **k):
            started.append(os.path.basename(str(args[0] if isinstance(args, (list, tuple)) else args).split()[0]).lower())
            return real(args, *a, **k)
        with mock.patch.object(subprocess, "Popen", popen):
            out = cycle.start(self.boards, self.item, "dev1", self.pcs, self.repo, self.spec, base="origin/sprint/01")
        self.assertEqual(sorted(set(started)), ["git"])
        return out

    def test_start_prepares_the_task_and_starts_no_process(self):
        out = self.start()
        for key in ("pid", "command"):
            self.assertNotIn(key, out)
        b = BND.load(out["binding"])
        self.assertEqual(os.path.normcase(b["worktree"]), os.path.normcase(out["worktree"]))
        self.assertRegex(out["base"], r"^[0-9a-f]{40}$")
        self.assertFalse(os.path.exists(os.path.join(b["state_dir"], "pid")))
        self.assertNotIn("factory open", json.dumps(out))

    def test_start_makes_the_task_this_sessions_own(self):
        out = self.start()
        found = BND.active(self.pcs, "s-one")
        self.assertEqual((found["item"], found["_path"]), (self.item, out["binding"]))
        self.assertIsNone(BND.active(self.pcs, "s-two"))

    def test_the_launcher_and_the_cycle_hold_no_way_to_start_a_session(self):
        self.assertFalse(hasattr(cycle, "open_session"))
        for module in (launcher, cycle):
            with open(module.__file__, encoding="utf-8") as f:
                text = f.read()
            with self.subTest(module=module.__name__):
                self.assertNotIn("Popen", text)
                self.assertNotIn("wt.exe", text)
                self.assertNotIn("--settings", text)
                self.assertNotRegex(text, r"run\(\[?\s*claude")
        from factory import __main__ as cli
        with self.assertRaises(SystemExit):
            with mock.patch("sys.stderr"):
                cli.main(["open", str(self.item)])

    def test_resume_finds_the_binding_from_any_session(self):
        out = self.start()
        with mock.patch.dict(os.environ, {BND.SESSION_ENV: "s-two"}):
            got = cycle.resume(out["binding"], confirm=lambda boards, b: None)
            self.assertEqual(os.path.normcase(got["worktree"]), os.path.normcase(out["worktree"]))
            self.assertEqual(got["branch"], out["branch"])
            self.assertEqual(BND.active(self.pcs, "s-two")["item"], self.item)
        self.assertIsNone(BND.active(self.pcs, "s-one"))               # one session works on a task at a time

    def test_resume_refuses_a_lost_claim_or_a_revoked_binding(self):
        out = self.start()
        with self.assertRaises(cycle.Refused):
            cycle.resume(out["binding"], confirm=lambda boards, b: "item %s is now claimed by dev2" % self.item)
        BND.revoke(BND.load(out["binding"]), "lost")
        with self.assertRaises(cycle.Refused):
            cycle.resume(out["binding"], confirm=lambda boards, b: None)

    def test_the_cli_finds_the_sessions_task_with_no_item_given(self):
        out = self.start()
        from factory import __main__ as cli
        a = type("A", (), {"item": None, "pc": None, "pcs": self.pcs})()
        self.assertEqual(cli._binding_of(a)["_path"], out["binding"])
        with mock.patch.dict(os.environ, {BND.SESSION_ENV: "s-two"}):
            self.assertIsNone(cli._binding_of(a))

    def test_31a_factory_show_with_no_id_reads_this_sessions_task_and_its_story(self):
        story = self.boards.create("User Story", {"System.Title": "Cancel an order", "Microsoft.VSTS.Common.AcceptanceCriteria": "AC-1"})["id"]
        task = self.boards.create("Task", {"System.Title": "Cancel endpoint", "System.State": "Ready",
                                           B.FIELD_PATHS: "src/Orders.Api/Cancel/**"}, parent_id=story)["id"]
        self.item = task
        self.start()
        from factory import __main__ as cli
        out = io.StringIO()
        with mock.patch("sys.stdout", out):
            code = cli.main(["--boards", self.spec, "--pcs", self.pcs, "show"])
        self.assertEqual(code or 0, 0)
        shown = json.loads(out.getvalue())
        self.assertEqual([i["id"] for i in shown["items"]], [task, story])
        with mock.patch.dict(os.environ, {BND.SESSION_ENV: "s-two"}), mock.patch("sys.stderr", io.StringIO()):
            self.assertNotEqual(cli.main(["--boards", self.spec, "--pcs", self.pcs, "show"]), 0)   # no task here: name one

    def test_finish_leaves_the_session_free(self):
        out = self.start()
        b = BND.load(out["binding"])
        os.makedirs(os.path.join(b["worktree"], ".verify"))
        with open(os.path.join(b["worktree"], ".verify", "report.md"), "w") as f:
            f.write("RESULT: x\n")
        with mock.patch.object(cycle.gatekeeper, "open_pr", return_value={"pr": 5}):
            cycle.finish(out["binding"], None, self.boards, run_verify=lambda wt, base: {"ok": True},
                         push=lambda bpath: {"head": "a" * 40}, base_now=lambda b: "b" * 40)
        self.assertIsNone(BND.active(self.pcs, "s-one"))


class KitText(unittest.TestCase):
    """The skills and the docs send the developer to no terminal and no second session."""

    TEXTS = [os.path.join(_util.PROJECT, ".claude", "skills", name, "SKILL.md") for name in ("dev-task", "resume", "watch-inbox")] + \
            [os.path.join(_util.ROOT, "docs", "dev-cycle.md"), os.path.join(_util.ROOT, "FACTORY.md"),
             os.path.join(_util.PROJECT, ".claude", "agents", "coder.md")]
    GONE = re.compile(r"terminal tab|wt\.exe|new[- ]tab|second session|bound session|factory open\b|Start-Process|"
                      r"in (?:your|their|its) own terminal|leave the session|leaving the session", re.I)

    def test_no_text_sends_the_work_to_a_terminal_or_a_second_session(self):
        for path in self.TEXTS:
            with open(path, encoding="utf-8") as f:
                found = [line.strip()[:120] for line in f if self.GONE.search(line)]
            with self.subTest(path=os.path.relpath(path, _util.PROJECT)):
                self.assertEqual(found, [])

    def test_dev_task_runs_the_work_in_this_session(self):
        with open(self.TEXTS[0], encoding="utf-8") as f:
            text = f.read()
        for words in ("this session", "factory start", "factory finish", "coder", "-C <worktree>", "its own session in the sidebar"):
            with self.subTest(words=words):
                self.assertIn(words, text)

    def test_resume_takes_the_task_into_any_session(self):
        with open(self.TEXTS[1], encoding="utf-8") as f:
            text = f.read()
        self.assertIn("factory resume <item>", text)
        self.assertIn("كمل التاسك", text)


if __name__ == "__main__":
    unittest.main()
