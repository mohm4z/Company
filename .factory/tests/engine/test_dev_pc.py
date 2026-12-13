"""A new PC: the clone's own hooks say so when Python is missing (and still block), and one PowerShell script, which needs no
Python, sets the PC up from the manifest."""
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

import _util

KIT = os.path.dirname(_util.ROOT)
SETTINGS = os.path.join(KIT, ".claude", "settings.json")
SETUP = os.path.join(_util.ROOT, "tools", "dev-pc", "setup.ps1")
MANIFEST = os.path.join(_util.ROOT, "tools", "dev-pc", "dev-pc.manifest.json")
NO_PYTHON = "Python غير مثبّت أو غير موجود في PATH"
MADE_UP_TOKEN = "madeup0token0for0the0setup0test0never0real00000000000"


def hook_commands():
    with open(SETTINGS, encoding="utf-8") as f:
        s = json.load(f)
    return [h["command"] for groups in s["hooks"].values() for g in groups for h in g["hooks"] if h.get("type") == "command"]


def git_bash():
    """The shell Claude Code runs a hook command in on Windows: Git's bash, never the WSL one in System32."""
    found = os.environ.get("CLAUDE_CODE_GIT_BASH_PATH")
    if found and os.path.exists(found):
        return found
    git = shutil.which("git")
    if git:
        for rel in (("..", "bin", "bash.exe"), ("..", "..", "bin", "bash.exe"), ("..", "usr", "bin", "bash.exe")):
            p = os.path.normpath(os.path.join(os.path.dirname(git), *rel))
            if os.path.exists(p):
                return p
    bash = shutil.which("bash")
    if bash and "system32" not in bash.lower():
        return bash
    return None


class NoPythonHooks(unittest.TestCase):
    """Every hook of the clone's settings checks that Python answers before it runs a guard. Without it the PC is in setup
    mode (the lead's ruling: Claude runs the setup): a prompt goes through with a notice on screen and Claude is told to start
    the pc-setup skill; a tool call runs only when it is the setup script itself. If the kit's no-python.sh is gone, it stops."""

    def test_every_hook_has_its_no_python_path(self):
        cmds = hook_commands()
        self.assertTrue(cmds)
        for cmd in cmds:
            with self.subTest(cmd=cmd[:60]):
                for needed in ("exec python", "no-python.sh", NO_PYTHON, "exit 2"):
                    self.assertIn(needed, cmd)

    def run_hook(self, cmd, path, guard_exit=0, payload=b"{}", with_script=True):
        bash = git_bash()
        if not bash:
            self.skipTest("no Git bash on this PC")
        root = self.root = tempfile.mkdtemp(prefix="factory-hook-")
        self.addCleanup(shutil.rmtree, root, True)
        hooks = os.path.join(root, ".factory", "tools", "hooks")
        os.makedirs(hooks)
        for name in ("prompt_guard.py", "command_guard.py"):
            with open(os.path.join(hooks, name), "w", encoding="utf-8") as f:
                f.write("import sys\nsys.stdout.write('guard ran:' + sys.stdin.read())\nsys.exit(%d)\n" % guard_exit)
        if with_script:
            shutil.copy(os.path.join(_util.ROOT, "tools", "hooks", "no-python.sh"), hooks)
        env = {"PATH": path, "CLAUDE_PROJECT_DIR": root.replace("\\", "/"), "SYSTEMROOT": os.environ.get("SYSTEMROOT", "")}
        if callable(payload):                  # a call that names this clone's own setup command
            payload = payload(self.setup_command())
        r = subprocess.run([bash, "-c", cmd], input=payload, env=env, capture_output=True, timeout=60)
        return r.returncode, r.stdout.decode("utf-8", "replace"), r.stderr.decode("utf-8", "replace")

    def setup_command(self):
        return 'powershell -ExecutionPolicy Bypass -File "%s\\.factory\\tools\\dev-pc\\setup.ps1"' % self.root

    def no_python(self):
        empty = tempfile.mkdtemp(prefix="factory-nopy-")
        self.addCleanup(shutil.rmtree, empty, True)
        return empty

    def hook(self, event):
        with open(SETTINGS, encoding="utf-8") as f:
            return json.load(f)["hooks"][event][0]["hooks"][0]["command"]

    def test_without_python_a_prompt_goes_through_with_the_notice_and_the_setup_starts(self):
        code, out, err = self.run_hook(self.hook("UserPromptSubmit"), self.no_python())
        self.assertEqual(code, 0, err)
        answer = json.loads(out)
        self.assertIn("لم يُجهَّز", answer["systemMessage"])
        self.assertIn("not checked for blocked words", answer["systemMessage"])
        for said in ("until the setup installs Python", "قائد الفريق", "تجهيز المشروع", "the lead", "project setup"):
            self.assertIn(said, answer["systemMessage"])         # item 29: the words are the project's, never this PC's
        self.assertNotIn("until the setup ends", answer["systemMessage"])
        context = answer["hookSpecificOutput"]["additionalContext"]
        self.assertIn("pc-setup", context)
        self.assertIn(self.setup_command(), context)               # the exact call the tool hook lets through
        self.assertIn("never create, open or fill it on this PC", context)

    def tool_call(self, command, tool="Bash"):
        return json.dumps({"tool_name": tool, "tool_input": {"command": command}}).encode("utf-8")

    def test_without_python_only_the_setup_script_runs(self):
        cmd, empty = self.hook("PreToolUse"), self.no_python()
        for tail, tool, expected in (("", "Bash", 0), (" -Check", "PowerShell", 0), (" && echo x", "Bash", 2),
                                     ("; rm -rf .", "Bash", 2), (None, "Bash", 2), ("", "Write", 2),
                                     (" -Check -Install codex", "Bash", 0), (" -Install codex,gh", "PowerShell", 0),
                                     (" -Install codex; rm -rf .", "Bash", 2), (" -Install ../x", "Bash", 2),
                                     (" -Install $(whoami)", "Bash", 2), (" -WorkFolder C:\\", "Bash", 2),
                                     (" -PcName dev1", "Bash", 2)):     # never a free path or a name: -PcName is gone
            with self.subTest(tail=tail, tool=tool):
                call = (lambda setup, tail=tail, tool=tool: self.tool_call(
                    setup + tail if tail is not None else "winget install --exact --id Python.Python.3.13", tool))
                code, out, err = self.run_hook(cmd, empty, payload=call)
                self.assertEqual(code, expected, err)
                self.assertNotIn("guard ran", out)
                if expected == 2:
                    self.assertIn(NO_PYTHON, err)
                    self.assertIn(self.setup_command(), err)

    def test_the_store_alias_that_answers_nothing_counts_as_missing(self):
        fake = tempfile.mkdtemp(prefix="factory-alias-")
        self.addCleanup(shutil.rmtree, fake, True)
        with open(os.path.join(fake, "python"), "w", newline="\n") as f:
            f.write("#!/bin/sh\nexit 49\n")                  # the Windows Store alias exits 9009 (49 as a byte) and prints nothing
        os.chmod(os.path.join(fake, "python"), 0o755)
        code, out, _ = self.run_hook(self.hook("UserPromptSubmit"), fake)
        self.assertEqual(code, 0)
        self.assertIn("systemMessage", out)
        code, _, err = self.run_hook(self.hook("PreToolUse"), fake, payload=self.tool_call("ls"))
        self.assertEqual(code, 2)
        self.assertIn(NO_PYTHON, err)

    def test_a_missing_no_python_script_still_stops(self):
        for event in ("UserPromptSubmit", "PreToolUse"):
            with self.subTest(event=event):
                code, _, err = self.run_hook(self.hook(event), self.no_python(), with_script=False)
                self.assertEqual(code, 2)
                self.assertIn("no-python.sh", err)

    def test_with_python_the_guard_runs_and_its_own_exit_stands(self):
        here = os.path.dirname(sys.executable)
        for guard_exit in (0, 2):
            for cmd in hook_commands():
                with self.subTest(cmd=cmd[:60], guard_exit=guard_exit):
                    code, out, err = self.run_hook(cmd, here, guard_exit)
                    self.assertEqual(code, guard_exit)
                    self.assertIn("guard ran:{}", out)           # the hook's input reaches the guard
                    self.assertNotIn(NO_PYTHON, err)


class PcSetupSkill(unittest.TestCase):
    """Claude leads a new PC's setup: a skill that answers «start the setup» in both languages, and the rules file names it."""

    def skill(self):
        with open(os.path.join(KIT, ".claude", "skills", "pc-setup", "SKILL.md"), encoding="utf-8") as f:
            return f.read()

    def test_it_answers_the_words_a_developer_uses(self):
        head = self.skill().split("---", 2)[1]
        for phrase in ("start the setup", "set up this PC", "ابدأ التجهيز", "جهّز الجهاز", "factory doctor"):
            with self.subTest(phrase=phrase):
                self.assertIn(phrase, head)

    def test_it_walks_the_checklist_and_never_reads_a_secret(self):
        body = self.skill().split("---", 2)[2]
        for needed in ("setup.ps1 -Check", "-ExecutionPolicy Bypass", "Notepad", "claude auth status", "factory doctor",
                       "new terminal", "never read", "blocked-words.txt", "factory.env"):
            with self.subTest(needed=needed):
                self.assertIn(needed, body)

    def test_the_rules_route_a_new_pc_to_it(self):
        with open(os.path.join(KIT, "CLAUDE.md"), encoding="utf-8") as f:
            rules = f.read()
        section = rules.split("## Running locally", 1)[1].split("\n## ", 1)[0]
        self.assertIn("pc-setup", section)
        self.assertIn("project-setup", section)

    def test_claude_runs_the_setup_and_the_person_does_only_what_a_person_can(self):
        # the lead's ruling: never a script for the developer to press and answer y/N
        body = self.skill().split("---", 2)[2]
        for needed in ("-Install", "asked:", "setup mode", "UAC", "الجهاز جاهز", "600000", "You run"):
            with self.subTest(needed=needed):
                self.assertIn(needed, body)
        self.assertNotIn("copy it into PowerShell", body)

    def test_the_blocked_words_are_the_projects_never_a_developer_step(self):
        # item 29: the lead fills the list in the project setup; this PC gets it with the clone and every pull
        text = self.skill()
        for needed in ("from the project", "waiting for the lead's project setup", "never a developer's step",
                       "send the lead", "never printed"):
            with self.subTest(needed=needed):
                self.assertIn(needed, text)
        for gone in ("type the blocked words", "asks the lead for the project's", "The script opens `blocked-words.txt`",
                     "messages are now checked"):
            with self.subTest(gone=gone):
                self.assertNotIn(gone, text)
        for line in text.splitlines():
            if "blocked" in line.lower():
                with self.subTest(line=line[:60]):
                    self.assertNotRegex(line, r"(?i)notepad|\bcopy\b|\btype\b|\bfill")

    def test_nothing_is_asked_about_the_pc_or_a_folder(self):
        # the lead's ruling: the person is the token's Azure identity, the PC the computer's own name, the clone stays put
        body = self.skill().split("---", 2)[2]
        for gone in ("ما اسم هذا الجهاز؟", "-PcName", "-WorkFolder", "سأنقل المشروع من", "work folder", "<pc>"):
            with self.subTest(gone=gone):
                self.assertNotIn(gone, body)
        for needed in ("this PC:", "COMPUTERNAME", "never asked", "token"):
            with self.subTest(needed=needed):
                self.assertIn(needed, body)


class TheReviewerAtSetup(unittest.TestCase):
    """Item 32: the second-family reviewer is one of the PC's tools in every place that lists them — the pc-setup and
    project-setup skills, dev-cycle §1, and the argue's own docs — with the person's one step, the sign-in; the pin lives in
    the manifest alone, so no document repeats the version."""

    def read(self, *parts):
        with open(os.path.join(KIT, *parts), encoding="utf-8") as f:
            return f.read()

    def pin(self):
        with open(MANIFEST, encoding="utf-8") as f:
            return [e for e in json.load(f)["npmGlobals"] if e.get("reviewer")][0]["version"]

    def test_the_pc_setup_installs_it_and_the_person_signs_in_once(self):
        body = self.read(".claude", "skills", "pc-setup", "SKILL.md")
        for needed in ("[reviewer]", "@openai/codex", "codex login", "dev-pc.manifest.json", "not ready"):
            with self.subTest(needed=needed):
                self.assertIn(needed, body)
        self.assertNotIn("only if installed", body)

    def test_the_leads_setup_checks_the_same(self):
        body = self.read(".claude", "skills", "project-setup", "SKILL.md")
        for needed in ("[reviewer]", "codex login", "«reviewer»", "model-check"):
            with self.subTest(needed=needed):
                self.assertIn(needed, body)

    def test_dev_cycle_lists_the_reviewer_among_the_pcs_tools(self):
        section = self.read(".factory", "docs", "dev-cycle.md").split("## 1.", 1)[1].split("\n## ", 1)[0]
        for needed in ("@openai/codex", "codex login", "codex --version", "dev-pc.manifest.json"):
            with self.subTest(needed=needed):
                self.assertIn(needed, section)

    def test_the_argue_says_where_the_reviewer_comes_from(self):
        for parts in ((".claude", "skills", "argue-plan", "codex.md"), (".claude", "skills", "argue-plan", "SKILL.md"),
                      (".claude", "skills", "dev-task", "SKILL.md"), (".claude", "skills", "model-check", "SKILL.md")):
            text = self.read(*parts)
            with self.subTest(doc="/".join(parts)):
                self.assertNotIn("LOCALAPPDATA", text)              # the desktop app's copy is no longer where it is
                self.assertNotIn("$CODEX", text)
        for parts in ((".claude", "skills", "argue-plan", "SKILL.md"), (".claude", "skills", "dev-task", "SKILL.md")):
            text = self.read(*parts)
            with self.subTest(doc="/".join(parts)):
                self.assertIn("«reviewer»", text)                   # the setup step the stop line names
                self.assertIn("never", text)

    def test_no_document_repeats_the_pin(self):
        pin = self.pin()
        for parts in ((".claude", "skills", "pc-setup", "SKILL.md"), (".claude", "skills", "project-setup", "SKILL.md"),
                      (".factory", "docs", "dev-cycle.md"), (".claude", "skills", "argue-plan", "codex.md"),
                      (".claude", "skills", "model-check", "SKILL.md"), (".factory", "FACTORY.md")):
            with self.subTest(doc="/".join(parts)):
                self.assertNotIn(pin, self.read(*parts))


class ProjectSetupSkill(unittest.TestCase):
    """The lead's project setup is Claude's too: it sets the lead's PC up first, runs factory init itself and walks him through
    each ✗, one question at a time; he does only what only he can."""

    def skill(self):
        with open(os.path.join(KIT, ".claude", "skills", "project-setup", "SKILL.md"), encoding="utf-8") as f:
            return f.read()

    def test_it_answers_the_leads_words(self):
        head = self.skill().split("---", 2)[1]
        for phrase in ("جهّز المشروع", "ابدأ تجهيز المشروع", "set up the project", "factory init"):
            with self.subTest(phrase=phrase):
                self.assertIn(phrase, head)

    def test_it_runs_init_itself_and_asks_one_question_at_a_time(self):
        body = self.skill().split("---", 2)[2]
        for needed in ("pc-setup", "factory init", "--apply", "factory sprint-start", "Project values", "«!»", "Work Items",
                       "Process", "recommended", "المشروع جاهز", "never read", "factory doctor", "--team-ok"):
            with self.subTest(needed=needed):
                self.assertIn(needed, body)

    def test_the_lead_fills_the_projects_blocked_words_here_and_commits_them(self):
        # item 29: the list is the project's, a project-setup step with its check, committed so every PC gets it
        body = self.skill().split("---", 2)[2]
        for needed in ("blocked-words.example.txt", "Notepad", "✓ blocked words: N listed", "commit", "next pull",
                       "never read"):
            with self.subTest(needed=needed):
                self.assertIn(needed, body)


class TheProjectsBlockedWords(unittest.TestCase):
    """Item 29: the list is committed with the project, so every PC gets it with the clone and each pull."""

    def test_git_never_ignores_the_list_and_the_example_stays_for_a_new_project(self):
        import fnmatch
        listed = os.path.join(_util.ROOT, "tools", "guards", "blocked-words.txt")
        product = os.path.dirname(os.path.normpath(_util.ROOT))      # the product's own .gitignore files, never a parent's

        def ignores(pattern, rel):
            # git's reading: a pattern with no inner "/" matches a name at any depth; one with a "/" is anchored to its
            # .gitignore's folder (.vscode/* is that folder's content, never a bare *); a leading **/ matches any depth
            pattern = pattern.lstrip("/").rstrip("/") if "/" in pattern.strip("/") else pattern.strip("/")
            if "/" not in pattern:
                return any(fnmatch.fnmatch(part, pattern) for part in rel.split("/"))
            return fnmatch.fnmatch(rel, pattern) or fnmatch.fnmatch(rel, pattern + "/*") or (pattern.startswith("**/") and (
                fnmatch.fnmatch(rel, pattern[3:]) or any(fnmatch.fnmatch("/".join(rel.split("/")[i:]), pattern[3:])
                                                         for i in range(len(rel.split("/"))))))

        for folder, _, files in os.walk(product):
            if ".gitignore" not in files or not os.path.normcase(listed).startswith(os.path.normcase(folder) + os.sep):
                continue
            rel = os.path.relpath(listed, folder).replace(os.sep, "/")
            with open(os.path.join(folder, ".gitignore"), encoding="utf-8") as f:
                patterns = [l.strip() for l in f if l.strip() and not l.lstrip().startswith(("#", "!"))]
            with self.subTest(gitignore=os.path.relpath(os.path.join(folder, ".gitignore"), product)):
                self.assertFalse([p for p in patterns if ignores(p, rel)])
        self.assertTrue(os.path.exists(os.path.join(_util.ROOT, "tools", "guards", "blocked-words.example.txt")))

    def test_a_pattern_scoped_to_another_folder_is_not_a_bare_star(self):
        # the TT port failed on backend/.gitignore's .vscode/* and **/[Pp]packages/*, read as * by the first version
        product = tempfile.mkdtemp(prefix="factory-ignore-")
        self.addCleanup(shutil.rmtree, product, True)
        guards = os.path.join(product, ".factory", "tools", "guards")
        os.makedirs(guards)
        open(os.path.join(guards, "blocked-words.example.txt"), "w").close()
        for name, lines, bad in (("scoped", ".vscode/*\n**/[Pp]ackages/*\n.axoCover/*\n", False),
                                 ("by name", "blocked-words.txt\n", True), ("by glob", "*.txt\n", True),
                                 ("by folder", "tools/guards/\n", True)):
            with open(os.path.join(product, ".factory", ".gitignore"), "w", encoding="utf-8") as f:
                f.write(lines)
            with self.subTest(name), mock.patch.object(_util, "ROOT", os.path.join(product, ".factory")):
                result = unittest.TestResult()
                TheProjectsBlockedWords("test_git_never_ignores_the_list_and_the_example_stays_for_a_new_project").run(result)
                self.assertEqual(bool(result.failures), bad, lines)


class TempCleanup(unittest.TestCase):
    """Item 29a: a test's temp folder still held for a moment on a loaded PC never fails the test."""

    def test_a_held_folder_is_retried_then_left(self):
        d = tempfile.mkdtemp(prefix="factory-held-")
        calls = []

        def held(path, **kw):
            calls.append(path)
            if len(calls) < 3:
                raise OSError(145, "The directory is not empty")
            os.rmdir(path)

        with mock.patch.object(_util.shutil, "rmtree", held), mock.patch.object(_util.time, "sleep"):
            _util._remove(d, {})
        self.assertEqual((len(calls), os.path.exists(d)), (3, False))
        d = tempfile.mkdtemp(prefix="factory-held-")
        self.addCleanup(shutil.rmtree, d, True)

        def never(path, ignore_errors=False, **kw):
            if not ignore_errors:
                raise OSError(145, "The directory is not empty")

        with mock.patch.object(_util.shutil, "rmtree", never), mock.patch.object(_util.time, "sleep"):
            _util._remove(d, {})                                     # no error: the folder is left for the temp cleanup


class SetupScript(unittest.TestCase):
    """setup.ps1 needs no Python: it reads the manifest itself, installs what is missing with winget, and sets the PC's
    variables without setx."""

    def script(self):
        with open(SETUP, "rb") as f:
            return f.read()

    def test_it_is_utf8_with_a_bom_for_windows_powershell(self):
        self.assertTrue(self.script().startswith(b"\xef\xbb\xbf"))

    def test_it_reads_the_manifest_and_sets_the_pc_up(self):
        text = self.script().decode("utf-8-sig")
        for needed in ("dev-pc.manifest.json", "winget install", "https://claude.ai/install.ps1",
                       "FACTORY_PCS", "FACTORY_ENV", "SetEnvironmentVariable", "factory doctor", "notepad", "core.longpaths",
                       "9009", "-Check"):
            with self.subTest(needed=needed):
                self.assertIn(needed, text)
        self.assertNotIn("setx", text.lower())
        self.assertNotIn("AZDO_PAT=$", text)                    # the token is typed by the developer, never by the script

    def test_it_handles_every_section_of_the_manifest_and_every_step_the_kit_needs(self):
        text = self.script().decode("utf-8-sig")
        for needed in ("dotnetTools", "npmGlobals", "userSettings", "claude auth status", "ls-remote", "dotnet restore",
                       "npm ci", "credential.helper", "tokenScopes", "factory scopes --json"):
            with self.subTest(needed=needed):
                self.assertIn(needed, text)

    def test_every_doctor_check_has_its_place_in_the_script(self):
        # one list: each of doctor's checks is either done by the script or named there as doctor's alone
        import re
        with open(os.path.join(_util.ROOT, "tools", "factory", "doctor.py"), encoding="utf-8") as f:
            src = f.read()
        body = src.split("def run_all", 1)[1].split("\ndef ", 1)[0]
        names = re.findall(r'\("([a-z ]+)", ', body)
        self.assertIn("blocked words", names)
        text = self.script().decode("utf-8-sig")
        for name in names:
            with self.subTest(check=name):
                self.assertRegex(text, r"# doctor: %s(\s|$| —)" % re.escape(name))

    def test_every_manifest_tool_can_be_installed(self):
        with open(MANIFEST, encoding="utf-8") as f:
            tools = json.load(f)["tools"]
        for t in tools:
            with self.subTest(tool=t["cmd"]):
                self.assertTrue(t.get("winget"))

    def powershell(self):
        ps = shutil.which("powershell") or shutil.which("pwsh")
        if not ps:
            self.skipTest("no PowerShell on this PC")
        return ps

    def run_functions(self, body):
        """The script's own functions, taken from its syntax tree, then <body>; a stand-in winget answers instead of the real one."""
        ps = self.powershell()
        script = ("$e=$null; $ast=[System.Management.Automation.Language.Parser]::ParseFile('%s',[ref]$null,[ref]$e); "
                  "$ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false) | "
                  "ForEach-Object { . ([scriptblock]::Create($_.Extent.Text)) }; "
                  "function Update-SessionPath { }; "
                  "function winget { $global:asked = $args; Write-Output 'stand-in winget progress'; $global:LASTEXITCODE = 7 }; "
                  % SETUP.replace("'", "''")) + body
        return subprocess.run([ps, "-NoProfile", "-NonInteractive", "-Command", script], capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=120)

    def test_winget_never_waits_on_a_hidden_prompt(self):
        # dev1: winget's first-run «accept the source agreements?» went into a captured stream, and winget waited for ever
        r = self.run_functions("(Get-WingetArgs 'Python.Python.3.13' $null) -join ' '")
        self.assertEqual(r.stdout.strip(), "install --exact --id Python.Python.3.13 --accept-source-agreements "
                                           "--accept-package-agreements --disable-interactivity --silent", r.stderr)

    def test_the_install_is_never_captured_and_a_failure_names_its_exit_code(self):
        r = self.run_functions("$got = Install-Winget 'Python.Python.3.13' $null 'python'; "
                               "Write-Output ('captured=' + @($got).Count + ' code=' + $script:wingetCode); "
                               "Write-Output ('asked=' + ($global:asked -join ' ')); Get-WingetFailure 'Python.Python.3.13' 'python'")
        out = r.stdout
        self.assertIn("captured=0 code=7", out, r.stderr)           # nothing of winget's stream lands in a variable
        self.assertIn("stand-in winget progress", out)               # it reaches the developer's screen instead
        self.assertIn("--accept-source-agreements", out)
        self.assertIn("UAC", out)                                    # said before the long step
        self.assertIn("winget exit 7", out)
        self.assertIn("winget install --exact --id Python.Python.3.13 --accept-source-agreements", out)
        text = self.script().decode("utf-8-sig")
        self.assertNotRegex(text, r"=\s*\(?\s*Install-Winget")      # no caller captures it

    def test_this_pc_is_the_computers_name_and_factory_pc_overrides(self):
        r = self.run_functions("$env:FACTORY_PC = ''; $env:COMPUTERNAME = 'DESKTOP-S6UB0I5'; Get-ThisPc; "
                               "$env:FACTORY_PC = 'lead-laptop'; Get-ThisPc")
        self.assertEqual(r.stdout.split(), ["DESKTOP-S6UB0I5", "lead-laptop"], r.stderr)

    def test_the_work_folder_is_beside_the_clone_unless_overridden(self):
        r = self.run_functions(r"Get-WorkFolder 'E:\Work\Shop' ''; Get-WorkFolder 'E:\Shop\' ''; "
                               r"Get-WorkFolder 'E:\Shop' 'D:\lanes\'")
        self.assertEqual(r.stdout.split(), [r"E:\Work\Shop-work", r"E:\Shop-work", r"D:\lanes"], r.stderr)

    def test_the_pc_line_names_the_pc_and_the_person_or_how_to_get_the_person(self):
        r = self.run_functions("Get-PcLine 'DESKTOP-S6UB0I5' 'Dev One'")
        self.assertEqual(r.stdout.strip(), "this PC: DESKTOP-S6UB0I5; you: Dev One", r.stderr)
        r = self.run_functions("Get-PcLine 'DESKTOP-S6UB0I5' ''")
        self.assertIn("this PC: DESKTOP-S6UB0I5; you: ", r.stdout)
        self.assertIn("token file", r.stdout)

    def test_it_never_opens_asks_for_or_creates_the_blocked_words(self):
        # item 29: the list is the project's (the lead's project setup); the script only shows where it stands
        text = self.script().decode("utf-8-sig")
        self.assertNotIn("blocked-words.example.txt", text)
        self.assertNotIn("ask the lead", text)
        self.assertNotIn("add the project's words", text)
        for line in text.splitlines():
            if "words" in line.lower() and not line.lstrip().startswith("#"):
                with self.subTest(line=line.strip()[:70]):
                    self.assertNotRegex(line, r"(?i)notepad|Start-Process|Copy-Item|New-Item|Set-Content|Out-File|"
                                              r"WriteAll|Add-Content|Read-Host|\bAsk\b")

    UTF8 = "[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false; "

    def manifest_scopes(self, role):
        with open(MANIFEST, encoding="utf-8") as f:
            return json.load(f)["tokenScopes"][role]

    def test_the_token_step_shows_every_scope_of_the_one_list(self):
        # item 30: the person ticks each scope when making the token, one line per scope, from the manifest
        r = self.run_functions(self.UTF8 + "$m = Get-Content -Raw -Encoding UTF8 '%s' | ConvertFrom-Json; Get-ScopeLines $m 'developer'"
                               % MANIFEST.replace("'", "''"))
        want = ["%s — %s" % (e["scope"], e["for"]) for e in self.manifest_scopes("developer")]
        self.assertEqual(r.stdout.splitlines(), want, r.stderr)
        r = self.run_functions(self.UTF8 + "$m = Get-Content -Raw -Encoding UTF8 '%s' | ConvertFrom-Json; Get-TokenTemplate 'o' 'p' $m"
                               % MANIFEST.replace("'", "''"))
        lines = r.stdout.splitlines()
        self.assertEqual(lines[-3:], ["AZDO_ORG=o", "AZDO_PROJECT=p", "AZDO_PAT="], r.stderr)
        for role in ("developer", "lead"):
            for e in self.manifest_scopes(role):
                with self.subTest(role=role, scope=e["scope"]):
                    self.assertTrue(any(e["scope"] in l for l in lines if l.startswith("#")))
        self.assertTrue(all(l.startswith("#") for l in lines[:-3]))

    def scope_stand_ins(self, answers):
        """A token file of made-up values and a stand-in python that answers `factory scopes --json` from <answers>, in turn,
        recording what it was given; Start-Process and notepad record a call instead of opening anything."""
        folder = _util.tempdir(self, "factory-scopes-")
        env = os.path.join(folder, "made-up.env")
        with open(env, "w", encoding="utf-8") as f:
            f.write("AZDO_ORG=o\nAZDO_PROJECT=p\nAZDO_PAT=%s\n" % MADE_UP_TOKEN)
        for i, a in enumerate(answers):
            with open(os.path.join(folder, "answer%d.json" % i), "w", encoding="ascii") as f:
                json.dump(a, f)
        stand_in = ("$global:runs = 0; $global:opened = 0; "
                    "function Start-Process { $global:opened++ }; function notepad { $global:opened++ }; "
                    "function python { $global:runs++; $global:pyargs = $args -join ' '; $global:pyenv = $env:FACTORY_ENV; "
                    "Get-Content -Raw (Join-Path '%s' ('answer' + ($global:runs - 1) + '.json')); $global:LASTEXITCODE = 1 }; "
                    % folder.replace("'", "''"))
        return env, stand_in

    @staticmethod
    def probe_answer(missing=()):
        rows = [{"scope": n, "mark": "✗" if n in missing else "✓",
                 "text": ("refused (HTTP 401): Edit the token in Azure, tick «%s», Save; the token itself does not change" % n)
                 if n in missing else "read and write answered"} for n in
                ("Code: Read & write", "Work Items: Read & write", "Project and Team: Read", "Identity: Read")]
        return {"token": {"mark": "✓", "text": "Azure accepts the token"}, "rows": rows, "done": not missing}

    def test_the_probe_runs_through_factory_and_a_missing_scope_leaves_setup_not_done(self):
        env, stand_in = self.scope_stand_ins([self.probe_answer(missing=("Work Items: Read & write",))])
        r = self.run_functions(self.UTF8 + stand_in + "$script:open = 0; Show-ScopeProbe (Get-ScopeResult '%s' '%s' { $false }); "
                               "Write-Output ('open=' + $script:open); Write-Output ('args=' + $global:pyargs); "
                               "Write-Output ('env=' + $global:pyenv)" % (_util.ROOT.replace("'", "''"), env.replace("'", "''")))
        out = r.stdout
        self.assertRegex(out, r"✓ \[token\] Azure accepts the token", r.stderr)
        self.assertRegex(out, r"✗ \[Work Items: Read & write\] refused \(HTTP 401\): Edit the token in Azure, tick «Work Items: Read & write»")
        self.assertRegex(out, r"✓ \[Code: Read & write\]")
        self.assertIn("open=1", out, "a ✗ scope is an item left: setup does not say it is done")
        self.assertIn("args=-B -m factory scopes --json", out)          # through the factory's own command
        self.assertIn("env=" + env, out)                                 # the file's path, never its content
        self.assertNotIn(MADE_UP_TOKEN, out + r.stderr)

    def test_after_the_fix_it_probes_again_without_asking_for_the_token(self):
        env, stand_in = self.scope_stand_ins([self.probe_answer(missing=("Identity: Read",)), self.probe_answer()])
        r = self.run_functions(self.UTF8 + stand_in + "$script:open = 0; $p = Get-ScopeResult '%s' '%s' { param($x) $true }; "
                               "Show-ScopeProbe $p; Write-Output ('open=' + $script:open + ' runs=' + $global:runs + "
                               "' opened=' + $global:opened)" % (_util.ROOT.replace("'", "''"), env.replace("'", "''")))
        self.assertIn("open=0 runs=2 opened=0", r.stdout, r.stderr)
        self.assertRegex(r.stdout, r"✓ \[Identity: Read\]")

    def test_an_unreadable_probe_is_never_a_tick(self):
        r = self.run_functions(self.UTF8 + "$script:open = 0; Show-ScopeProbe $null; Write-Output ('open=' + $script:open)")
        self.assertIn("open=1", r.stdout, r.stderr)
        self.assertIn("factory scopes", r.stdout)

    # ---- item 32: the second-family reviewer, installed, signed in and pinged at setup, never found missing mid-task.
    # The reviewer is a stand-in command of a made-up name: the real Codex is never called, and nothing reaches the internet.

    STAND_IN = "stand-in-reviewer-32"

    def reviewer_entry(self):
        with open(MANIFEST, encoding="utf-8") as f:
            return [e for e in json.load(f)["npmGlobals"] if e.get("reviewer")][0]

    def reviewer(self, body, version=None, signed_in=False, ping="OK", installed=True, model="m1", effort="high"):
        """Runs <body> after a stand-in reviewer: the manifest's entry with the stand-in's name, factory.json's «reviewer»
        as $reviewer, and a stand-in that answers --version, login status, login (the person's sign-in) and exec (the ping),
        recording every call in $global:calls and what the ping was given on stdin in $global:stdin."""
        entry = dict(self.reviewer_entry(), cmd=self.STAND_IN if installed else "no-such-reviewer-32")
        stand_in = ("$global:calls = @(); $global:signedIn = $%s; $global:stdin = ''; "
                    "function %s { $global:calls += ,($args -join ' '); "
                    "  if ($args[0] -eq '--version') { Write-Output 'codex-cli %s'; $global:LASTEXITCODE = 0; return }; "
                    "  if ($args[0] -eq 'login' -and $args[1] -eq 'status') { "
                    "    if ($global:signedIn) { Write-Output 'Logged in using ChatGPT'; $global:LASTEXITCODE = 0 } "
                    "    else { Write-Output 'Not logged in'; $global:LASTEXITCODE = 1 }; return }; "
                    "  if ($args[0] -eq 'login') { $global:signedIn = $true; $global:LASTEXITCODE = 0; return }; "
                    "  if ($args[0] -eq 'exec') { $global:stdin = (@($input) -join ''); "
                    "    $o = $args[[array]::IndexOf($args, '-o') + 1]; Set-Content -Path $o -Value '%s'; $global:LASTEXITCODE = 0 } }; "
                    "$entry = '%s' | ConvertFrom-Json; $reviewer = '%s' | ConvertFrom-Json; $script:open = 0; "
                    % ("true" if signed_in else "false", self.STAND_IN, version or entry["version"], ping,
                       json.dumps(entry).replace("'", "''"), json.dumps({"model": model, "effort": effort} if model else {})))
        return self.run_functions(self.UTF8 + stand_in + body +
                                  "; Write-Output ('open=' + $script:open); Write-Output ('calls=' + ($global:calls -join ' | ')); "
                                  "Write-Output ('stdin=' + $global:stdin)")

    SHOW = "Show-Reviewer (Get-ReviewerResult $entry $reviewer { param($s) $false })"

    def test_the_manifest_pins_the_reviewer_as_a_required_npm_global(self):
        e = self.reviewer_entry()
        self.assertEqual((e["id"], e["cmd"], e["required"]), ("@openai/codex", "codex", True))
        self.assertRegex(e["version"], r"^\d+\.\d+\.\d+$", "one exact version: no range, no tag")
        with open(MANIFEST, encoding="utf-8") as f:
            m = json.load(f)
        self.assertEqual(len([x for x in m["npmGlobals"] if x.get("reviewer")]), 1)
        self.assertNotIn("codex", [t["cmd"] for t in m["tools"]], "one way to install it, never two")

    def test_a_missing_reviewer_is_a_cross_with_its_install_and_the_pc_is_not_ready(self):
        r = self.reviewer(self.SHOW, installed=False)
        pin = self.reviewer_entry()["version"]
        self.assertRegex(r.stdout, r"✗ \[reviewer\] not installed: npm install -g @openai/codex@%s" % re.escape(pin), r.stderr)
        self.assertIn("open=1", r.stdout)

    def test_a_reviewer_not_signed_in_is_a_cross_naming_the_persons_one_step(self):
        r = self.reviewer(self.SHOW, signed_in=False)
        self.assertRegex(r.stdout, r"✗ \[reviewer\] installed, not signed in: open a new terminal, run «codex login»", r.stderr)
        self.assertIn("open=1", r.stdout)
        self.assertNotIn("exec", r.stdout.split("calls=")[1].split("\n")[0], "no model is asked before the sign-in")

    def test_a_reviewer_that_answers_is_a_tick_pinged_the_model_check_way(self):
        r = self.reviewer(self.SHOW, signed_in=True, model="gpt-made-up", effort="xhigh")
        self.assertRegex(r.stdout, r"✓ \[reviewer\] Codex %s, signed in; gpt-made-up at effort xhigh answered OK"
                         % re.escape(self.reviewer_entry()["version"]), r.stderr)
        self.assertIn("open=0", r.stdout)
        ping = [c for c in r.stdout.split("calls=")[1].split("\n")[0].split(" | ") if c.startswith("exec")]
        self.assertEqual(len(ping), 1, r.stdout)
        for flag in ("-s read-only", "-m gpt-made-up", "model_reasoning_effort", "xhigh", "--skip-git-repo-check", " -o "):
            with self.subTest(flag=flag):
                self.assertIn(flag, ping[0])                      # the effort on the command line, never a default
        self.assertTrue(ping[0].endswith(" -"), "the prompt goes on stdin")
        self.assertIn("stdin=Reply with exactly: OK", r.stdout)

    def test_the_sign_in_is_asked_once_then_checked_again(self):
        r = self.reviewer("Show-Reviewer (Get-ReviewerResult $entry $reviewer { param($s) "
                          "if ($s.step -eq 'signin') { & '%s' login; return $true }; $false })" % self.STAND_IN)
        self.assertRegex(r.stdout, r"✓ \[reviewer\] Codex .* answered OK", r.stderr)
        calls = r.stdout.split("calls=")[1].split("\n")[0].split(" | ")
        self.assertEqual(calls.count("login"), 1)
        self.assertEqual([c for c in calls if c == "login status"], ["login status", "login status"])

    def test_another_version_no_model_or_no_answer_is_a_cross_with_the_reason(self):
        pin = self.reviewer_entry()["version"]
        r = self.reviewer(self.SHOW, version="0.1.0", signed_in=True)
        self.assertRegex(r.stdout, r"✗ \[reviewer\] codex-cli 0\.1\.0 here; the kit pins %s: npm install -g @openai/codex@%s"
                         % (re.escape(pin), re.escape(pin)), r.stderr)
        r = self.reviewer(self.SHOW, signed_in=True, model=None)
        self.assertRegex(r.stdout, r"✗ \[reviewer\] .*factory\.json names no reviewer model and effort", r.stderr)
        r = self.reviewer(self.SHOW, signed_in=True, ping="I cannot help with that")
        self.assertRegex(r.stdout, r"✗ \[reviewer\] .*did not answer OK", r.stderr)
        self.assertIn("model-check", r.stdout)

    def test_the_reviewers_credential_is_never_read_or_printed(self):
        text = self.script().decode("utf-8-sig")
        for never in ("auth.json", ".codex", "CODEX_HOME", "OPENAI_API_KEY", "api-key"):
            with self.subTest(never=never):
                self.assertNotIn(never, text)
        self.assertIn("# doctor: reviewer", text)

    def blocked_words_item(self, kit):
        r = self.run_functions("[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false; "
                               "$r = Get-BlockedWords '%s'; Write-Output ('mark=' + $r[0]); Write-Output ('text=' + $r[1])"
                               % kit.replace("'", "''"))
        out = dict(l.split("=", 1) for l in r.stdout.splitlines() if "=" in l)
        self.assertIn("mark", out, r.stdout + r.stderr)
        return out["mark"], out["text"]

    def test_the_pc_check_shows_the_projects_list_as_information_only(self):
        # item 29: «✓ blocked words: from the project (N)», or «— waiting for the lead's project setup»; never ✗
        kit, _ = _util.words_clone(self, kit_code=True, words="# made-up words\nzebrafish\nquokka\n!quokka tail\n")
        mark, text = self.blocked_words_item(kit)
        self.assertEqual((mark, text), ("✓", "from the project (2)"))
        kit, _ = _util.words_clone(self, kit_code=True)
        mark, text = self.blocked_words_item(kit)
        self.assertEqual(mark, "-")
        self.assertIn("waiting for the lead's project setup", text)
        for word in ("zebrafish", "quokka"):
            self.assertNotIn(word, text)

    def test_an_old_local_copy_the_project_covers_is_removed_and_one_with_more_words_is_named(self):
        # item 29: the pull that brings the project's list is refused while an untracked copy is there
        kit, listed = _util.words_clone(self, kit_code=True, words="ZEBRAFISH\n# a note\nquokka\n!quokka tail\nقُنفذ\n", commit=False,
                                    project_words="zebrafish\nquokka\nقنفذ\naxolotl\n")   # the same words as the guard reads them
        mark, text = self.blocked_words_item(kit)
        self.assertEqual(mark, "✓")
        self.assertIn("removed", text)
        self.assertFalse(os.path.exists(listed))
        kit, listed = _util.words_clone(self, kit_code=True, words="zebrafish\nnarwhal\n", commit=False, project_words="zebrafish\n")
        mark, text = self.blocked_words_item(kit)
        self.assertEqual(mark, "✗")
        self.assertIn("1 word", text)
        self.assertIn("send", text)
        self.assertIn("line 2", text)
        self.assertNotIn("narwhal", text)
        self.assertNotIn("zebrafish", text)
        self.assertTrue(os.path.exists(listed))

    def test_no_layout_is_left(self):
        text = self.script().decode("utf-8-sig")
        for gone in ("Get-PcLayout", "Test-PcName", "PcName", "<work folder>\\<pc>"):
            with self.subTest(gone=gone):
                self.assertNotIn(gone, text)

    def test_it_parses_without_errors(self):
        ps = self.powershell()
        r = subprocess.run([ps, "-NoProfile", "-NonInteractive", "-Command",
                            "$e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile('%s',[ref]$null,[ref]$e); "
                            "$e | ForEach-Object { $_.Message }; exit $e.Count" % SETUP.replace("'", "''")],
                           capture_output=True, text=True, timeout=120)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)

    def test_check_reports_every_manifest_tool_and_changes_nothing(self):
        ps = self.powershell()
        with open(MANIFEST, encoding="utf-8") as f:
            tools = [t["cmd"] for t in json.load(f)["tools"]]
        home = tempfile.mkdtemp(prefix="factory-setup-")
        self.addCleanup(shutil.rmtree, home, True)
        # no Azure call, and no reviewer call: an empty CODEX_HOME is Codex's own «not signed in», so nothing is pinged
        env = dict(os.environ, FACTORY_PCS="", FACTORY_PC="", FACTORY_ENV=os.path.join(home, "no-token.env"),
                   CODEX_HOME=home)
        r = subprocess.run([ps, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", SETUP, "-Check"],
                           capture_output=True, timeout=300, env=env, stdin=subprocess.DEVNULL)
        out = r.stdout.decode("utf-8", "replace") + r.stderr.decode("utf-8", "replace")
        self.assertEqual(r.returncode, 0, out[-2000:])
        for cmd in tools + ["claude"]:
            with self.subTest(tool=cmd):
                self.assertIn("[%s]" % cmd, out)
        self.assertRegex(out, r"[✓✗] \[reviewer\] ")                 # item 32: the reviewer is a line of every check
        self.assertIn("check only", out)
        self.assertRegex(out, r"(?m)^\s*1\. [✓✗]")               # a numbered checklist
        self.assertRegex(out, r"✓ \[pc name\] this PC: %s; you: " % os.environ.get("COMPUTERNAME", ""))   # this clone, anywhere


def _user_env(name):
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Environment") as k:
            return winreg.QueryValueEx(k, name)[0]
    except OSError:
        return None


@unittest.skipUnless(sys.platform == "win32", "setup.ps1 is for Windows PCs")
@unittest.skipIf(_user_env("FACTORY_ENV") or _user_env("FACTORY_PCS"), "this PC sets FACTORY_ENV or FACTORY_PCS for the user")
class SetupInAClone(unittest.TestCase):
    """-Check in a made-up clone anywhere: the script finds what dotnet and doctor find, and asks no layout."""

    def clone(self, pin, build="backend/Shop.sln"):
        top = tempfile.mkdtemp(prefix="factory-pc-")
        self.addCleanup(shutil.rmtree, top, True)
        repo = os.path.join(top, "anywhere", "repo")
        devpc = os.path.join(repo, ".factory", "tools", "dev-pc")
        os.makedirs(devpc)
        os.makedirs(os.path.join(repo, ".factory", "tools", "factory"))
        shutil.copy(SETUP, devpc)
        with open(os.path.join(devpc, "dev-pc.manifest.json"), "w", encoding="utf-8") as f:
            json.dump({"tools": [{"cmd": "dotnet", "winget": "Microsoft.DotNet.SDK.10", "required": True, "for": "the API"}],
                       "dotnetTools": [], "npmGlobals": [], "userSettings": []}, f)
        with open(os.path.join(repo, "factory.json"), "w", encoding="utf-8") as f:
            json.dump({"verify": {"build": ["dotnet", "build", build]}}, f)
        os.makedirs(os.path.join(repo, "backend"))
        with open(os.path.join(repo, "backend", "global.json"), "w", encoding="utf-8") as f:
            json.dump({"sdk": {"version": pin}}, f)
        return top, os.path.join(devpc, "setup.ps1")

    def check(self, script, **env):
        ps = shutil.which("powershell") or shutil.which("pwsh")
        full = dict(os.environ, FACTORY_PCS="", FACTORY_PC="", FACTORY_ENV="")
        full.update(env)
        r = subprocess.run([ps, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Check"],
                           capture_output=True, timeout=300, env=full, stdin=subprocess.DEVNULL)
        out = r.stdout.decode("utf-8", "replace") + r.stderr.decode("utf-8", "replace")
        self.assertEqual(r.returncode, 0, out[-2000:])
        return out

    def line(self, out, name):
        for row in out.splitlines():
            if "[%s]" % name in row:
                return row
        self.fail("no [%s] item in:\n%s" % (name, out[-2000:]))

    def fake_dotnet(self, top, busy=0, said=None):
        """A dotnet.cmd first on PATH (item 33a: the real one made this test fail under a loaded suite). «--version» answers
        10.0.405 only in a folder with a global.json, so a ✓ proves setup asks dotnet in the solution's folder, the way
        dotnet itself resolves the pin and its later patches; the first «busy» calls fail; «said» makes every call fail
        with that text on stderr. The other dotnet commands setup runs in -Check («tool list -g») answer nothing."""
        bin_ = os.path.join(top, "fake-dotnet")
        os.makedirs(bin_)
        lines = ["@echo off", 'if not "%~1"=="--version" exit /b 0']
        for i in range(busy):
            lines.append('if not exist "%%~dp0call%d" (type nul > "%%~dp0call%d" & echo dotnet is busy 1>&2 & exit /b 1)' % (i, i))
        if said:
            lines += ["echo %s 1>&2" % said, "exit /b 145"]
        else:
            lines += ["if exist global.json (echo 10.0.405& exit /b 0)",
                      "echo A compatible .NET SDK was not found. 1>&2", "exit /b 145"]
        with open(os.path.join(bin_, "dotnet.cmd"), "w") as f:
            f.write("\n".join(lines) + "\n")                # text mode: CRLF on Windows, as cmd wants
        return bin_

    def test_a_dotnet_that_fails_at_first_is_asked_again_before_the_sdk_is_called_missing(self):
        top, script = self.clone("10.0.404")
        out = self.check(script, PATH=self.fake_dotnet(top, busy=2) + os.pathsep + os.environ["PATH"])
        dotnet = self.line(out, "dotnet")
        self.assertIn("✓", dotnet, out[-3000:])
        self.assertIn("SDK 10.0.405 in " + os.path.join(top, "anywhere", "repo", "backend"), dotnet, out[-3000:])

    def test_an_sdk_dotnet_cannot_resolve_shows_what_dotnet_said(self):
        top, script = self.clone("10.0.404")
        out = self.check(script, PATH=self.fake_dotnet(top, said="the-words-dotnet-printed") + os.pathsep + os.environ["PATH"])
        dotnet = self.line(out, "dotnet")
        self.assertIn("✗", dotnet, out[-3000:])
        self.assertIn("10.0.404 (or a later patch)", dotnet, out[-3000:])
        self.assertIn("dotnet --version said: the-words-dotnet-printed", dotnet, out[-3000:])

    def test_a_later_patch_satisfies_the_pin_like_dotnet_itself(self):
        top, script = self.clone("10.0.404")                 # the fake answers 10.0.405 in the solution's folder
        npm = os.path.join(top, "npm")
        os.makedirs(npm)
        with open(os.path.join(npm, "claude.cmd"), "w") as f:                               # a broken npm install of claude
            f.write("@echo off\r\necho Error: Cannot find module 'cli.js' 1>&2\r\nexit /b 1\r\n")
        os.makedirs(os.path.join(top, "anywhere", ".secrets"))
        with open(os.path.join(top, "anywhere", ".secrets", "pilot.env"), "w", encoding="utf-8") as f:
            f.write("AZDO_ORG=o\n")
        path = self.fake_dotnet(top) + os.pathsep + npm + os.pathsep + os.environ["PATH"]
        out = self.check(script, PATH=path)                   # item 29a: each check below shows the run
        self.assertIn("✓", self.line(out, "dotnet"), out[-3000:])
        claude = self.line(out, "claude")
        self.assertIn("✗", claude, out[-3000:])
        self.assertIn("npm uninstall -g @anthropic-ai/claude-code", claude, out[-3000:])
        self.assertNotIn("not signed in", claude, out[-3000:])
        token = self.line(out, "token file")                       # the file doctor finds without FACTORY_ENV
        self.assertIn("✓", token, out[-3000:])
        self.assertIn("pilot.env", token, out[-3000:])
        pc = self.line(out, "pc name")
        self.assertIn("✓", pc, out[-3000:])
        self.assertIn("this PC: %s; you: " % os.environ.get("COMPUTERNAME", ""), pc, out[-3000:])
        self.assertIn("✓", self.line(out, "work folder"), out[-3000:])
        self.assertIn(os.path.join(top, "anywhere", "repo-work"), self.line(out, "work folder"), out[-3000:])

    def test_a_missing_pin_names_the_sdk_and_a_clone_anywhere_is_never_a_layout_failure(self):
        _, script = self.clone("99.0.100")
        out = self.check(script)
        dotnet = self.line(out, "dotnet")
        self.assertIn("✗", dotnet)
        self.assertIn("99.0.100 (or a later patch)", dotnet)
        pc = self.line(out, "pc name")
        self.assertIn("✓", pc)                                       # never ✗ for a layout
        self.assertIn("token file", pc)                              # the person: how to get it
        token = self.line(out, "token file")
        self.assertIn("✗", token)
        self.assertIn("FACTORY_ENV", token)


if __name__ == "__main__":
    unittest.main()
