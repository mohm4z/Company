"""The six hooks, run as Claude Code runs them: a process reading the event on standard input."""
import json
import os
import unittest

import _util


class HookTests(unittest.TestCase):
    def setUp(self):
        self.sb = _util.Sandbox()

    def tearDown(self):
        self.sb.close()

    def pre(self, tool, tin, env=None, **kw):
        return _util.run_hook("PreToolUse", self.sb.event(tool, tin, **kw), env or self.sb.env())

    def decision(self, out):
        return (out or {}).get("hookSpecificOutput", {}).get("permissionDecision")

    # ---- PreToolUse ----
    def test_allowed_write_is_silent_and_logged(self):
        code, out, _ = self.pre("Edit", {"file_path": self.sb.path("src/Orders.Api/Cancel/a.cs")})
        self.assertEqual((code, out), (0, None))
        with open(os.path.join(self.sb.state, "session-log.jsonl"), encoding="utf-8") as f:
            self.assertIn('"decision": "allow"', f.read())

    def test_auto_allow_answers_allow(self):
        self.sb.binding["auto_allow"] = True
        self.sb.write_binding()
        code, out, _ = self.pre("Edit", {"file_path": self.sb.path("src/Orders.Api/Cancel/a.cs")})
        self.assertEqual(self.decision(out), "allow")

    def test_denied_write_answers_deny(self):
        code, out, _ = self.pre("Edit", {"file_path": self.sb.path("src/Other/a.cs")})
        self.assertEqual(code, 0)
        self.assertEqual(self.decision(out), "deny")

    def test_repeat_claim_elsewhere_stops_the_session_at_its_next_write(self):
        with open(self.sb.boards_path, encoding="utf-8") as f:
            data = json.load(f)
        item = data["items"]["101"]
        item["fields"]["Custom.FactoryClaimPC"] = "dev2"
        item["fields"]["Custom.FactoryClaimGeneration"] = 2
        item["rev"] += 1
        with open(self.sb.boards_path, "w", encoding="utf-8") as f:
            json.dump(data, f)
        code, out, _ = self.pre("Edit", {"file_path": self.sb.path("src/Orders.Api/Cancel/a.cs")})
        self.assertEqual(self.decision(out), "deny")
        self.assertIn("dev2", out["hookSpecificOutput"]["permissionDecisionReason"])
        self.assertTrue(os.path.exists(os.path.join(self.sb.state, "REVOKED")))
        code, out, _ = self.pre("Read", {"file_path": self.sb.path("a.cs")})          # sticky: even a read is refused now
        self.assertEqual(self.decision(out), "deny")

    def test_repeat_claim_by_the_same_pc_also_stops_it(self):
        with open(self.sb.boards_path, encoding="utf-8") as f:
            data = json.load(f)
        data["items"]["101"]["fields"]["Custom.FactoryClaimGeneration"] = 2
        with open(self.sb.boards_path, "w", encoding="utf-8") as f:
            json.dump(data, f)
        _, out, _ = self.pre("Bash", {"command": "dotnet build"})
        self.assertEqual(self.decision(out), "deny")
        self.assertIn("generation is 2", out["hookSpecificOutput"]["permissionDecisionReason"])

    def test_unreadable_claim_counts_as_lost(self):
        _, out, _ = self.pre("Edit", {"file_path": self.sb.path("src/Orders.Api/Cancel/a.cs")}, env=self.sb.env(FACTORY_FAKE_UNREADABLE="1"))
        self.assertEqual(self.decision(out), "deny")
        self.assertIn("could not be read", out["hookSpecificOutput"]["permissionDecisionReason"])

    def test_unreadable_binding_fails_closed(self):
        with open(self.sb.binding_path, "w") as f:
            f.write("{not json")
        _, out, _ = self.pre("Read", {"file_path": self.sb.path("a")})
        self.assertEqual(self.decision(out), "deny")

    def test_garbage_input_fails_closed_with_exit_2(self):
        import subprocess, sys
        r = subprocess.run([sys.executable, _util.RUN, "PreToolUse"], input=b"\xff{{not json", env=self.sb.env(), capture_output=True)
        self.assertEqual(r.returncode, 2)

    def test_settings_declare_fail_closed_and_timeouts(self):
        with open(os.path.join(_util.ROOT, "tools", "hooks", "kit-hooks.json"), encoding="utf-8") as f:
            hooks = json.load(f)["hooks"]
        self.assertEqual(set(hooks), {"SessionStart", "UserPromptSubmit", "PreToolUse", "PreSkillShellCommand", "PostToolUse",
                                      "Stop", "SubagentStop"})
        for ev in ("PreToolUse", "PreSkillShellCommand", "UserPromptSubmit"):
            h = hooks[ev][0]["hooks"][0]
            self.assertEqual(h.get("onFailure"), "block", ev)
            self.assertTrue(0 < h.get("timeout", 0) <= 30, ev)
        self.assertEqual(hooks["PreToolUse"][0]["matcher"], "*")
        # Exec form everywhere: no shell, so no profile line can come before the JSON and void the decision.
        for ev, groups in hooks.items():
            self.assertTrue(all(isinstance(h.get("args"), list) for g in groups for h in g["hooks"]), ev)

    def test_rendered_settings_pin_this_interpreter_and_refuse_a_shell_hook(self):
        import sys
        import tempfile
        from factory import launcher
        out = os.path.join(tempfile.mkdtemp(), "settings.json")
        s = launcher.render_settings(out)
        cmds = {h["command"] for groups in s["hooks"].values() for g in groups for h in g["hooks"]}
        self.assertEqual(cmds, {sys.executable})
        s["hooks"]["Stop"][0]["hooks"][0].pop("args")
        self.assertIn("the Stop hook runs through a shell: give it args (exec form)", launcher.check_settings(s))

    # ---- PreSkillShellCommand ----
    def skill_cmd(self, command, env=None):
        ev = {"hook_event_name": "PreSkillShellCommand", "tool_name": "Bash", "tool_input": {"command": command},
              "command_name": "some-plugin:some-skill", "command_source": "plugin", "invoked_by": "claude",
              "cwd": self.sb.binding["worktree"]}
        return _util.run_hook("PreSkillShellCommand", ev, env or self.sb.env())

    def test_a_skill_injected_push_is_refused_like_a_tool_call(self):
        code, out, _ = self.skill_cmd("git push origin HEAD")
        self.assertEqual(code, 0)
        self.assertEqual(out["hookSpecificOutput"]["hookEventName"], "PreSkillShellCommand")
        self.assertEqual(self.decision(out), "deny")

    def test_a_skill_injected_read_passes_silently(self):
        code, out, _ = self.skill_cmd("git status")
        self.assertEqual((code, out), (0, None))

    def test_an_allowed_skill_write_makes_the_evidence_stale(self):
        touched = os.path.join(self.sb.binding["state_dir"], "TOUCHED")
        self.assertFalse(os.path.exists(touched))
        code, out, _ = self.skill_cmd("mkdir src/Orders.Api/Cancel/New")
        self.assertEqual((code, out), (0, None))
        self.assertTrue(os.path.exists(touched))

    def test_settings_whose_gate_runs_another_program_are_refused(self):
        import tempfile
        from factory import launcher
        s = launcher.render_settings(os.path.join(tempfile.mkdtemp(), "settings.json"))
        s["hooks"]["PreToolUse"][0]["hooks"][0]["args"] = ["C:/other/hook.py", "PreToolUse"]
        self.assertIn("the PreToolUse hook does not run the factory's handler (hooks/run.py PreToolUse)", launcher.check_settings(s))
        s = launcher.render_settings(os.path.join(tempfile.mkdtemp(), "settings.json"))
        handler = s["hooks"]["PreToolUse"][0]["hooks"][0]
        s["hooks"]["PreToolUse"] = [{"matcher": "*", "hooks": [dict(handler, args=["C:/other/hook.py", "PreToolUse"])]},
                                    {"matcher": "Bash", "hooks": [handler]}]
        self.assertIn("the PreToolUse hook does not run the factory's handler for every tool (matcher *)", launcher.check_settings(s))
        s = launcher.render_settings(os.path.join(tempfile.mkdtemp(), "settings.json"))
        s["hooks"]["Stop"][0]["hooks"][0]["command"] = "C:/tools/notpython.exe"
        self.assertIn("the Stop hook does not run the factory's handler (hooks/run.py Stop)", launcher.check_settings(s))
        s = launcher.render_settings(os.path.join(tempfile.mkdtemp(), "settings.json"))
        s["hooks"]["PreSkillShellCommand"][0]["hooks"][0]["async"] = True
        self.assertIn("the PreSkillShellCommand hook is async: a gate must answer before the call runs", launcher.check_settings(s))

    def test_skill_hook_fails_closed_on_garbage(self):
        import subprocess, sys
        r = subprocess.run([sys.executable, _util.RUN, "PreSkillShellCommand"], input=bytes([255]) + b"{{", env=self.sb.env(), capture_output=True)
        self.assertEqual(r.returncode, 2)

    # ---- UserPromptSubmit ----
    def test_prompt_with_token_blocked_without_echo(self):
        fake = "abcdefghijklmnopqrstuvwxyz" + "234567abcdefghijklmnopqrst"
        code, out, _ = _util.run_hook("UserPromptSubmit", {"prompt": "use " + fake, "cwd": self.sb.worktree}, self.sb.env())
        self.assertEqual(out["decision"], "block")
        self.assertNotIn(fake, json.dumps(out))
        self.assertTrue(out["hookSpecificOutput"]["suppressOriginalPrompt"])

    def test_clean_prompt_passes(self):
        code, out, _ = _util.run_hook("UserPromptSubmit", {"prompt": "add the cancel endpoint for orders", "cwd": self.sb.worktree}, self.sb.env())
        self.assertEqual((code, out), (0, None))

    # ---- SessionStart ----
    def test_session_start_states_the_binding(self):
        _, out, _ = _util.run_hook("SessionStart", {}, self.sb.env())
        ctx = out["hookSpecificOutput"]["additionalContext"]
        self.assertIn("item 101", ctx)
        self.assertIn("src/Orders.Api/Cancel/**", ctx)

    def test_unbound_session_start_says_read_only(self):
        env = self.sb.env()
        env.pop("FACTORY_BINDING")
        _, out, _ = _util.run_hook("SessionStart", {}, env)
        self.assertIn("reads only", out["hookSpecificOutput"]["additionalContext"])

    # ---- PostToolUse and Stop ----
    def test_stop_asks_once_for_evidence_after_a_write(self):
        _util.run_hook("PostToolUse", {"tool_name": "Edit", "tool_input": {"file_path": "x"}}, self.sb.env())
        _, out, _ = _util.run_hook("Stop", {"last_assistant_message": "done"}, self.sb.env(FACTORY_SKIP_TREE="t1"))
        self.assertEqual(out["decision"], "block")
        code, out, _ = _util.run_hook("Stop", {"last_assistant_message": "done", "stop_hook_active": True}, self.sb.env(FACTORY_SKIP_TREE="t1"))
        self.assertEqual((code, out), (0, None))

    def test_stop_accepts_matching_evidence_or_unverified(self):
        _util.run_hook("PostToolUse", {"tool_name": "Bash", "tool_input": {"command": "x"}}, self.sb.env())
        os.makedirs(self.sb.path(".verify"))
        with open(self.sb.path(".verify/evidence.json"), "w") as f:
            json.dump({"tree": "t1", "ok": False}, f)
        _, red, _ = _util.run_hook("Stop", {"last_assistant_message": "done"}, self.sb.env(FACTORY_SKIP_TREE="t1"))
        self.assertIn("not green", red["reason"])
        with open(self.sb.path(".verify/evidence.json"), "w") as f:
            json.dump({"tree": "t1", "ok": True}, f)
        self.assertEqual(_util.run_hook("Stop", {"last_assistant_message": "done"}, self.sb.env(FACTORY_SKIP_TREE="t1"))[1], None)
        _, out, _ = _util.run_hook("Stop", {"last_assistant_message": "done"}, self.sb.env(FACTORY_SKIP_TREE="t2"))
        self.assertIn("evidence was made on tree t1", out["reason"])
        self.assertEqual(_util.run_hook("Stop", {"last_assistant_message": "UNVERIFIED: the e2e run"}, self.sb.env(FACTORY_SKIP_TREE="t2"))[1], None)

    # 31b: the evidence is asked for only when the session ends a turn with code written and no question left open.
    def git_worktree(self):
        """The sandbox's worktree as a git checkout whose first commit is the task's base."""
        import subprocess
        git = lambda *a: subprocess.run(["git", "-C", self.sb.worktree, *a], check=True, capture_output=True, text=True).stdout.strip()
        git("init", "-q"); git("config", "user.email", "t@t"); git("config", "user.name", "t")
        os.makedirs(self.sb.path("src/Orders.Api/Cancel"))
        with open(self.sb.path("src/Orders.Api/Cancel/Old.cs"), "w") as f:
            f.write("class Old {}\n")
        git("add", "src"); git("commit", "-qm", "base")
        self.sb.binding["base_sha"] = git("rev-parse", "HEAD")
        self.sb.write_binding()
        _util.run_hook("PostToolUse", {"tool_name": "Bash", "tool_input": {"command": "ls"}}, self.sb.env())
        return git

    def test_31b_a_stop_that_asks_the_developer_a_question_asks_for_no_evidence(self):
        git = self.git_worktree()
        with open(self.sb.path("src/Orders.Api/Cancel/New.cs"), "w") as f:
            f.write("class New {}\n")
        for question in ("Which status code should a cancelled order return: 409 or 422?",
                         "هل يرجع الإلغاء 409 أم 422؟", "Two options:\n1. 409\n2. 422\nWhich one?\n"):
            with self.subTest(question=question[:20]):
                self.assertIsNone(_util.run_hook("Stop", {"last_assistant_message": question}, self.sb.env(FACTORY_SKIP_TREE="t1"))[1])
        _, out, _ = _util.run_hook("Stop", {"last_assistant_message": "The endpoint is done."}, self.sb.env(FACTORY_SKIP_TREE="t1"))
        self.assertEqual(out["decision"], "block")

    def test_31b_a_stop_before_the_coder_wrote_anything_asks_for_no_evidence(self):
        git = self.git_worktree()
        os.makedirs(self.sb.path("specs/F1/tasks/101"))
        with open(self.sb.path("specs/F1/tasks/101/SPEC.md"), "w") as f:
            f.write("# spec\n")
        os.makedirs(self.sb.path(".verify"))
        with open(self.sb.path(".verify/argue.log"), "w") as f:
            f.write("x\n")
        self.assertIsNone(_util.run_hook("Stop", {"last_assistant_message": "The spec is written and argued."}, self.sb.env(FACTORY_SKIP_TREE="t1"))[1])
        git("add", "specs"); git("commit", "-qm", "spec")
        self.assertIsNone(_util.run_hook("Stop", {"last_assistant_message": "Spec committed."}, self.sb.env(FACTORY_SKIP_TREE="t1"))[1])
        with open(self.sb.path("src/Orders.Api/Cancel/Old.cs"), "a") as f:          # the coder's first write
            f.write("// changed\n")
        _, out, _ = _util.run_hook("Stop", {"last_assistant_message": "Done."}, self.sb.env(FACTORY_SKIP_TREE="t1"))
        self.assertIn("no evidence was made", out["reason"])
        git("commit", "-qam", "code")                                                  # committed code counts the same
        _, out, _ = _util.run_hook("Stop", {"last_assistant_message": "Done."}, self.sb.env(FACTORY_SKIP_TREE="t1"))
        self.assertEqual(out["decision"], "block")

    def test_stop_without_writes_ends_freely(self):
        self.assertEqual(_util.run_hook("Stop", {"last_assistant_message": "a question"}, self.sb.env())[1], None)

    # ---- SubagentStop ----
    def test_subagent_handoff_missing_sections_is_flagged(self):
        _, out, _ = _util.run_hook("SubagentStop", {"last_assistant_message": "RESULT: ok\nSCOPE: a\nTESTS: 3 passed"}, self.sb.env())
        self.assertIn("REUSE", out["systemMessage"])

    def test_subagent_artifact_checked_against_its_schema(self):
        msg = 'here {"artifact_type": "review-findings", "schema_version": 1, "item": 101, "findings": []}'
        _, out, _ = _util.run_hook("SubagentStop", {"last_assistant_message": msg}, self.sb.env())
        self.assertIn("missing revision", out["systemMessage"])
        ok = '{"artifact_type": "review-findings", "schema_version": 1, "item": 101, "revision": "abc", "findings": []}'
        self.assertEqual(_util.run_hook("SubagentStop", {"last_assistant_message": ok}, self.sb.env())[1], None)


if __name__ == "__main__":
    unittest.main()
