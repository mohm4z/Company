"""TSK-33 check of command_guard.py: python -I tests/hooks/command-guard.check.py tools/hooks.

Each case feeds the hook one tool call as Claude Code sends it (the probe of 2026-10-16: a worker's call carries agent_id and
agent_type, the main session's carries neither) and reads its answer: refused (a deny decision), allowed (nothing printed) or warned (a
systemMessage alone). a work item (lane 344): the token's state is the stand-in KIT_TOKEN_STATE, «ok» unless a case names another, so no
request leaves the PC and no credential is read; KIT_WORK is a scratch folder of this check's own, for what the hook remembers.
One line per case, PASS or FAIL; exit 1 when any fails.
"""
import json, os, shutil, subprocess, sys, tempfile

P = sys.argv[1]
GUARD = os.path.join(P, "command_guard.py")
SCRATCH = tempfile.mkdtemp(prefix="session-guard-check-")
failed = 0


def run_guard(call, state="ok", guard=GUARD):
    env = dict(os.environ, KIT_TOKEN_STATE=state, KIT_WORK=os.path.join(SCRATCH, "work-root"))
    return subprocess.run([sys.executable, "-I", guard], input=call if isinstance(call, str) else json.dumps(call),
                          capture_output=True, text=True, encoding="utf-8", timeout=30, env=env)


def run_guard_as_hook(raw, state="ok", guard=GUARD):
    # The hook's own start: no -I, so a PC's code page reaches the guard; UTF-8 mode off and a cp1252 standard input
    # stand in for a PC whose Windows locale is not Arabic. run_guard's -I ignores both variables and cannot show the defect.
    env = {key: value for key, value in os.environ.items() if key not in ("PYTHONUTF8", "PYTHONIOENCODING")}
    env.update(PYTHONIOENCODING="cp1252", KIT_TOKEN_STATE=state, KIT_WORK=os.path.join(SCRATCH, "work-root"))
    run = subprocess.run([sys.executable, "-X", "utf8=0", guard], input=raw, capture_output=True, timeout=30, env=env)
    return subprocess.CompletedProcess(run.args, run.returncode, run.stdout.decode("utf-8", errors="replace"),
                                       run.stderr.decode("utf-8", errors="replace"))


def read_answer(run):
    if run.returncode != 0: return f"exit {run.returncode}: {run.stderr.strip()[:200]}"
    if not run.stdout.strip(): return "allowed"
    said = json.loads(run.stdout)
    if said.get("hookSpecificOutput", {}).get("permissionDecision") == "deny": return "refused"
    if said.get("hookSpecificOutput", {}).get("permissionDecision") == "ask": return "asked"
    return "warned" if set(said) == {"systemMessage"} else run.stdout.strip()


def answer(call, state="ok", guard=GUARD):
    return read_answer(run_guard(call, state, guard))


def shell(command, tool="Bash", worker=False):
    call = {"hook_event_name": "PreToolUse", "tool_name": tool, "tool_input": {"command": command}}
    if worker: call.update(agent_id="a0", agent_type="general-purpose")
    return call


def case(name, call, expected, state="ok", guard=GUARD):
    global failed
    got = answer(call, state, guard)
    if got == expected: print(f"PASS {name}")
    else: print(f"FAIL {name} — expected {expected}, got {got}"); failed = 1


HEREDOC = "python - <<'EOF'\nimport subprocess\nprint('dotnet test tests/Project.Tests')\nEOF"
case("G1 the main session's test suite behind a cd is refused", shell("cd G:/x && dotnet test tests/Project.Tests --filter A"), "refused")
case("G2 a grep for the words «dotnet test» is allowed", shell('grep -n "dotnet test" CLAUDE.md'), "allowed")
case("G3 git status and git diff are allowed", shell("git status --porcelain && git diff --stat"), "allowed")
case("G4 a factory verify run is refused", shell("python -m factory verify --base abc --worktree X:/wt/9"), "refused")
case("G5 the factory's own steps (journal, argue, resolved) are allowed",
     shell("python -m factory journal 9 --pc dev1; python -m factory argue 9 --pc dev1; python -m factory resolved --worktree X:/wt/9 --map m.txt"), "allowed")
case("G6 reading a kit script with sed or cat is allowed", shell("sed -n 1,20p G:/r/tools/factory/verify.py; cat tools/factory/review.py"), "allowed")
case("G7 a port check of the running app is refused", shell("curl -s -o /dev/null -w '%{http_code}' http://localhost:5310/health"), "refused")
case("G8 a push is refused", shell("git push -u origin CRs/change-9"), "refused")
case("G9 a heredoc's body is data, not a command", shell(HEREDOC), "allowed")
case("G10 PowerShell's dotnet test after Set-Location is refused", shell("Set-Location G:/x; dotnet test tests/Project.Tests", "PowerShell"), "refused")
case("G11 the browser pane is refused to the main session", {"tool_name": "mcp__Claude_Browser__navigate", "tool_input": {"url": "http://localhost:5173"}}, "refused")
case("G12 Claude in Chrome is refused to the main session", {"tool_name": "mcp__claude-in-chrome__computer", "tool_input": {}}, "refused")
case("G13 a worker's test suite is allowed", shell("dotnet test tests/Project.Tests", worker=True), "allowed")
case("G14 a worker's browser call is allowed", {"tool_name": "mcp__Claude_Browser__navigate", "tool_input": {}, "agent_id": "a1", "agent_type": "general-purpose"}, "allowed")
case("G15 an Agent call with no model is refused", {"tool_name": "Agent", "tool_input": {"description": "search", "prompt": "x"}}, "refused")
case("G16 an Agent call on sonnet or haiku is allowed", {"tool_name": "Agent", "tool_input": {"description": "search", "model": "sonnet"}}, "allowed")
case("G17 a lane's Opus coder is allowed", {"tool_name": "Agent", "tool_input": {"description": "Lane 9 Opus codes TSK-1", "model": "opus"}}, "allowed")
case("G18 any other Opus worker is refused", {"tool_name": "Agent", "tool_input": {"description": "deep search", "model": "opus"}}, "refused")
case("G19 a worker's Agent call with no model is refused too", {"tool_name": "Agent", "tool_input": {"description": "x"}, "agent_id": "a2"}, "refused")
case("G20 Write, Edit and Read are the main session's", {"tool_name": "Write", "tool_input": {"file_path": "docs/x", "content": "y"}}, "allowed")
case("G21 a task's journal and its run result are read by the main session",
     shell('python -m factory journal 9 --pc dev1 && python -m factory result 9 --pc dev1'), "allowed")
case("G22 the release to the main branches (CHECK whole) is refused to the main session", shell("python -m factory release-prs --worktree X:/int --repo-name r"), "refused")
case("G22b the integration branch's sync is the main session's own", shell("python -m factory sync --worktree X:/int"), "allowed")
for tool_name in ("Bash", "PowerShell"):   # setup mode: Claude runs the PC's setup itself (the pc-setup skill)
    case(f"G22s the setup script, its -Check, winget and factory doctor run for the setup ({tool_name})",
         shell('powershell -NoProfile -ExecutionPolicy Bypass -File "C:\\w\\dev1\\p\\.factory\\tools\\dev-pc\\setup.ps1" -Install codex; '
               'powershell -NoProfile -ExecutionPolicy Bypass -File .factory\\tools\\dev-pc\\setup.ps1 -Check; '
               'winget install --exact --id Python.Python.3.13 --accept-source-agreements; factory doctor', tool_name), "allowed")
case("G22c the retention prune and the offline doctor are refused to the main session",
     shell("python -m factory prune --pc dev1 --apply; python -m factory doctor --offline"), "refused")
case("G28 the register's own commands are allowed", shell("python -m factory show 1733 && python -m factory note 1093 --file note.txt"), "allowed")
case("G29 the register's setup (it changes the tracker's process) stays a worker's", shell("python -m factory setup"), "refused")
case("G23 starting a server with Start-Process is refused", shell("Start-Process dotnet -ArgumentList Project.Api.dll", "PowerShell"), "refused")
case("G23b starting a server through WMI stays a worker's", shell("Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = 'cmd.exe /c dotnet Project.Api.dll' }", "PowerShell"), "refused")
case("G24 an unreadable call is refused", "not json", "refused")
case("G25 the client's build and suites are refused", shell("cd frontend/project-web && npx tsc --noEmit && npx vitest run"), "refused")
case("G26 writing the migration through its tool is allowed (it is code)", shell(".\\tools\\Add-Migration.ps1 -Context Project", "PowerShell"), "allowed")
case("G27 recording a merge resolved by hand is the main session's", shell("python -m factory resolved --worktree X:/wt/9 --map merge-map.txt"), "allowed")

# ---- a work item (lane 344), T3: a token Azure refuses stops everything but reading (R7, A1)
WRITE = {"tool_name": "Write", "tool_input": {"file_path": "docs/x", "content": "y"}}   # under docs/: a new file at the top would meet the top_level rule
EDIT = {"tool_name": "Edit", "tool_input": {"file_path": "docs/x", "old_string": "a", "new_string": "b"}}
SONNET = {"tool_name": "Agent", "tool_input": {"description": "search", "model": "sonnet"}}
for name, call in (("Write", WRITE), ("Edit", EDIT), ("NotebookEdit", {"tool_name": "NotebookEdit", "tool_input": {}}), ("Agent, even on sonnet", SONNET),
                   ("the browser pane", {"tool_name": "mcp__Claude_Browser__navigate", "tool_input": {}}), ("Claude in Chrome", {"tool_name": "mcp__claude-in-chrome__computer", "tool_input": {}})):
    case(f"T3 refused: {name} is denied", call, "refused", "refused")
for command in ("git push", "git push -u origin CRs/change-9", "dotnet build backend/Host/Project.Api", "rm x", "git branch -D other-branch", "git remote set-url origin https://example.com/repo",
                "git status > x", "git status && rm x", "rm x && git status", "git status; rm x", "git status || rm x", "git status | rm x", "git status\nrm x", "git status\n",
                "git log --all", "git diff HEAD", "git show HEAD", "ls -la", "ls && ", "&& ls", "git status && && ls", "$(rm x)", "git status $(rm x)", "`rm x`", "'git status'", "git  status",
                "cd x && git status", "A=1 git status", "python .factory/tools/hooks/token_probe.py --x", "python .factory/tools/hooks/other.py", "python tools\\pipeline\\token_probe.py", "git status <<EOF\nx\nEOF", ""):
    case(f"T3 refused: {command[:60]!r} is denied", shell(command), "refused", "refused")
for command in ("git status", "git log", "git diff", "git show", "git branch", "git remote", "ls", "python .factory/tools/hooks/token_probe.py", "git status && git diff", "  git status  &&\tls  "):
    case(f"T3 refused: {command!r} is allowed", shell(command), "allowed", "refused")
case("T3 refused: PowerShell's git status is allowed", shell("git status", "PowerShell"), "allowed", "refused")
case("T3 refused: a worker is held the same: its test suite is denied", shell("dotnet test tests/Project.Tests", worker=True), "refused", "refused")
case("T3 refused: a worker's Write is denied", dict(WRITE, agent_id="a0"), "refused", "refused")
case("T3 refused: a worker's git status is allowed", shell("git status", worker=True), "allowed", "refused")
case("T3 refused: the unreadable call stays refused", "not json", "refused", "refused")
said = json.loads(run_guard(WRITE, "refused").stdout)["hookSpecificOutput"]["permissionDecisionReason"]
for name, words in (("the scope", "Work Items: Read & write"), ("docs/dev-cycle.md", "docs/dev-cycle.md"), ("the command that asks again", "python .factory/tools/hooks/token_probe.py"), ("Azure's refusal, in Arabic", "رفض Azure")):
    if words in said: print(f"PASS T3 the refusal names {name}")
    else: print(f"FAIL T3 the refusal names {name} — {said[:300]}"); failed = 1

# ---- T4: silent warns once per session and allows; ok and not-azure print nothing; the existing rules still refuse
case("T4 silent: a session's first call is warned and allowed", dict(WRITE, session_id="s-1"), "warned", "silent")
case("T4 silent: its second call is allowed with no word", dict(WRITE, session_id="s-1"), "allowed", "silent")
case("T4 silent: a worker of that session has no second warning", dict(shell("dotnet test x", worker=True), session_id="s-1"), "allowed", "silent")
case("T4 silent: another session's first call is warned", dict(shell("git status"), session_id="s-2"), "warned", "silent")
said = json.loads(run_guard(dict(shell("git status"), session_id="s-3"), "silent").stdout)["systemMessage"]
if "token" in said and "تعذّر" in said: print("PASS T4 the warning says in Arabic that the token could not be checked")
else: print(f"FAIL T4 the warning — {said[:300]}"); failed = 1
both = json.loads(run_guard(dict(shell("git push"), session_id="s-4"), "silent").stdout)
if both["hookSpecificOutput"]["permissionDecision"] == "deny" and both["systemMessage"]: print("PASS T4 silent: an existing rule still refuses, the warning beside it in one answer")
else: print(f"FAIL T4 silent with an existing rule — {both}"); failed = 1
case("T4 silent: that session's warning is spent too", dict(shell("git status"), session_id="s-4"), "allowed", "silent")
for state in ("ok", "not-azure"):
    case(f"T4 {state}: Write is allowed with nothing printed", WRITE, "allowed", state)
    case(f"T4 {state}: git status is allowed with nothing printed", shell("git status"), "allowed", state)
    case(f"T4 {state}: the existing rules still refuse a push", shell("git push"), "refused", state)
    case(f"T4 {state}: the existing rules still refuse an Agent with no model", {"tool_name": "Agent", "tool_input": {"description": "x"}}, "refused", state)
case("T4 asking again is the main session's own (a fallback of the kit-script rule)", shell("python .factory/tools/hooks/token_probe.py"), "allowed")


KIT = os.path.dirname(os.path.dirname(os.path.abspath(P)))   # P is <kit>/tools/hooks
# The three values each product writes for itself (.factory/FACTORY.md, step 4) are pinned here to the kit's examples, so the cases that
# read them test the hook's own reading, never one product's list; the product's real file is checked apart, in K1, for what the kit needs.
PINNED = {"top_level": {"allowed": [".claude", ".factory", ".git", "AGENTS.md", "CLAUDE.md", "README.md", "backend", "docs", "tools"]},
          "worker_writes": {"allowed_inside": [".claude/worktrees"]},
          "secret_files": {"names": r"""(?i)(appsettings[\w.*?-]*\.json|[\w.-]+\.lic|postman\.settings\.json|(^|[\\/\s"'])\.env(\.[\w-]+)?(?=$|[\s"';|&]))"""}}


def real_rules():
    return json.load(open(os.path.join(KIT, "tools", "guards", "command-rules.json"), encoding="utf-8"))


def pinned_rules():
    """The product's rules with PINNED in place of its own three values; every other rule stays the product's."""
    rules = real_rules()
    for key, values in PINNED.items(): rules[key] = dict(rules.get(key) or {}, **values)
    return rules


# K1: the product's own file still allows what the kit itself needs — its entries at the top, and the workers' worktrees folder
REAL = real_rules()
have = {name.lower() for name in REAL.get("top_level", {}).get("allowed", [])}
missing = [name for name in (".claude", ".factory", "CLAUDE.md", "AGENTS.md") if name.lower() not in have]
if ".claude/worktrees" not in REAL.get("worker_writes", {}).get("allowed_inside", []): missing.append("worker_writes .claude/worktrees")
if missing: print(f"FAIL K1 the product's command-rules.json drops what the kit needs: {', '.join(missing)}"); failed = 1
else: print("PASS K1 the product's command-rules.json allows the kit's own entries at the top and the workers' worktrees folder")


def kit_copy(root, probe=None, rules=None):
    """The hook in the kit's own layout under root: .factory/tools/hooks/command_guard.py with git_pointer.py and token_probe.py beside it
    (or the probe text given), and tools/guards/command-rules.json (or the rules given). Returns the copied hook's path."""
    hooks, guards = (os.path.join(root, ".factory", "tools", part) for part in ("hooks", "guards"))
    for folder in (hooks, guards): os.makedirs(folder, exist_ok=True)
    shutil.copy(os.path.join(P, "command_guard.py"), hooks)
    if rules is None: shutil.copy(os.path.join(KIT, "tools", "guards", "command-rules.json"), guards)
    else: json.dump(rules, open(os.path.join(guards, "command-rules.json"), "w", encoding="utf-8"), ensure_ascii=False)
    shutil.copy(os.path.join(P, "git_pointer.py"), hooks)
    if probe is None: shutil.copy(os.path.join(P, "token_probe.py"), hooks)
    else: open(os.path.join(hooks, "token_probe.py"), "w", encoding="utf-8").write(probe)
    return os.path.join(hooks, "command_guard.py")


def guard_with_probe(text):
    """A copy of the hook in the kit's layout, with this token_probe.py."""
    return kit_copy(tempfile.mkdtemp(dir=SCRATCH), probe=text)


# ---- T5, R8: a failure inside the probe's own code never blocks. A value that names no state is no stand-in, so the copy's token_probe.py answers.
NO_STAND_IN = "no-stand-in"
FALLS = 'def answer(fresh=False): raise RuntimeError("defect")\ndef first_warning(session): return True'
case("T5 a token_probe.py that fails on import never blocks: warned and allowed", WRITE, "warned", NO_STAND_IN, guard_with_probe('raise RuntimeError("defect")'))
case("T5 a token_probe.py that does not compile never blocks", WRITE, "warned", NO_STAND_IN, guard_with_probe("def ("))
case("T5 an answer() that raises never blocks", WRITE, "warned", NO_STAND_IN, guard_with_probe(FALLS))
case("T5 an answer that is no pair never blocks", WRITE, "warned", NO_STAND_IN, guard_with_probe('def answer(fresh=False): return None\ndef first_warning(session): return True'))
case("T5 a first_warning() that raises never blocks: warned and allowed", WRITE, "warned", NO_STAND_IN,
     guard_with_probe('def answer(fresh=False): return "silent", "x"\ndef first_warning(session): raise PermissionError("denied")'))
case("T5 the existing rules still run: a push stays refused", shell("git push"), "refused", NO_STAND_IN, guard_with_probe('raise RuntimeError("defect")'))
if "__pycache__" not in os.listdir(P): print("PASS R8 the hook leaves no __pycache__ in the kit")
else: print("FAIL R8 the hook left a __pycache__ in the kit"); failed = 1

# ---- R6: the matcher
hook = json.load(open(os.path.join(P, "..", "..", "..", ".claude", "settings.json"), encoding="utf-8"))["hooks"]["PreToolUse"][0]
tools = hook["matcher"].split("|")
wanted = {"Write", "Edit", "NotebookEdit", "Agent", "Bash", "PowerShell", "Read", "Grep", "WebFetch", "WebSearch", "Artifact", "ArtifactData"}
if wanted <= set(tools) and "Glob" not in tools and hook["hooks"][0]["timeout"] == 15:
    print("PASS R6 the matcher holds the shells, the writers, Agent, Read and Grep (for the secret files), the web tools and Artifact; Glob stays out; the timeout stays 15 s")
else: print(f"FAIL R6 the matcher — {hook}"); failed = 1

# ---- the lead, 2026-11-13: the four protections (everyone's rules, the workers', the secret files, the wrappers) and the cloud
ROOT = os.path.abspath(os.path.join(P, "..", ".."))
def tool(name, worker=False, **given):
    call = {"hook_event_name": "PreToolUse", "tool_name": name, "tool_input": given}
    if worker: call.update(agent_id="a0", agent_type="general-purpose")
    return call
SECRET = "backend/Host/Project.Api/appsettings.Local.json"
SECRETS_GUARD = kit_copy(tempfile.mkdtemp(dir=SCRATCH), rules=pinned_rules())   # the N7 cases read the pinned secret names
for name, call, expected in (
    ("N1 a worker's force-push is refused", shell("git push --force origin CRs/change-9", worker=True), "refused"),
    ("N1 a worker's force-push through git -C is refused", shell("git -C . push -f origin CRs/change-9", worker=True), "refused"),
    ("N1 a worker's plain push is allowed", shell("git push -u origin CRs/change-9", worker=True), "allowed"),
    ("N2 git add -A is refused to the main session", shell("git add -A"), "refused"),
    ("N2 git add . is refused", shell("git add ."), "refused"),
    ("N2 git add of named files is allowed", shell("git add CLAUDE.md .factory/rules-details/data.md .claude/skills/dev-task/SKILL.md"), "allowed"),
    ("N3 a commit that skips the hooks is refused", shell('git commit --no-verify -m "x"'), "refused"),
    ("N3 a plain commit is the main session's", shell('git commit -m "x"'), "allowed"),
    ("N4 a hard reset is refused", shell("git reset --hard HEAD"), "refused"),
    ("N4 a clean is refused", shell("git clean -fd"), "refused"),
    ("N5 a worker's taskkill by image name is refused", shell("taskkill /IM Project.Api.exe /F", worker=True), "refused"),
    ("N5 a worker's taskkill by id is allowed", shell("taskkill /PID 4242 /F", worker=True), "allowed"),
    ("N5 a worker's Stop-Process by name is refused", shell("Stop-Process -Name dotnet -Force", "PowerShell", worker=True), "refused"),
    ("N5 a worker's Stop-Process by id is allowed", shell("Stop-Process -Id 4242 -Force", "PowerShell", worker=True), "allowed"),
    ("N6 an Artifact is refused to the main session", tool("Artifact", action="publish"), "refused"),
    ("N6 an Artifact is refused to a worker", tool("Artifact", worker=True, action="publish"), "refused"),
    ("N6 the documents connector's write is refused", tool("mcp__1a59c906-04da-521d-bda7-7f71b9f9e01c__batch"), "refused"),
    ("N7 cat of a settings file is refused", shell(f"cat {SECRET}"), "refused"),
    ("N7 a worker's Get-Content of a settings file is refused", shell(f"Get-Content {SECRET}", "PowerShell", worker=True), "refused"),
    ("N7 git diff of a settings file is refused", shell(f"git diff {SECRET}"), "refused"),
    ("N7 git diff --stat of a settings file is allowed", shell(f"git diff --stat {SECRET}"), "allowed"),
    ("N7 git add of a settings file is allowed", shell(f"git add {SECRET}"), "allowed"),
    ("N7 listing the settings files is allowed", shell("ls backend/Host/Project.Api/appsettings*.json"), "allowed"),
    ("N7 Read of a settings file is refused", tool("Read", file_path=SECRET), "refused"),
    ("N7 a worker's Read of a licence file is refused", tool("Read", worker=True, file_path="backend/Project.Logic/Ocr/Vendor.lic"), "refused"),
    ("N7 a worker's Read of a .env file is refused", tool("Read", worker=True, file_path="frontend/web/.env.local"), "refused"),
    ("N7 Grep in a settings file is refused", tool("Grep", pattern="Password", path=SECRET), "refused"),
    ("N7 Grep by a settings glob is refused", tool("Grep", pattern="Password", glob="appsettings*.json"), "refused"),
    ("N7 Edit of a settings file is refused", tool("Edit", file_path=SECRET, old_string="a", new_string="b"), "refused"),
    ("N7 Read of an ordinary file is allowed", tool("Read", file_path="CLAUDE.md"), "allowed"),
    ("N7 Grep of an ordinary folder is allowed", tool("Grep", pattern="x", path="backend"), "allowed"),
    ("N8 bash -c around a test suite is refused", shell('bash -c "dotnet test tests/Project.Tests"'), "refused"),
    ("N8 powershell -Command around a build is refused", shell('powershell -NoProfile -ExecutionPolicy Bypass -Command "dotnet build backend/Host/Project.Api"'), "refused"),
    ("N8 cmd /c start of a built app is refused", shell("cmd /c start dotnet G:/b/Project.Api.dll"), "refused"),
    ("N8 git -C around a push is refused", shell("git -C . push origin CRs/change-9"), "refused"),
    ("N8 docker is Haiku's", shell('docker exec project-sql sqlcmd -Q "SELECT 1"'), "refused"),
    ("N8 a worker's docker is allowed", shell("docker ps", worker=True), "allowed"),
    ("N8 bash -c of a factory read is allowed", shell("bash -c 'python -m factory journal 9 --pc dev1'"), "allowed"),
    ("N8 pwsh -c of git status is allowed", shell('pwsh -c "git status"'), "allowed"),
    ("N9 a worker's commit is refused", shell('git commit -m "x"', worker=True), "refused"),
    ("N9 a worker's checkout is refused", shell("git checkout -- x", worker=True), "refused"),
    ("N9 a worker's git merge-file is allowed", shell("git merge-file a b c", worker=True), "allowed"),
    ("N9 a worker's git status, diff and worktree list are allowed", shell("git status && git diff --stat && git worktree list", worker=True), "allowed"),
    ("N9 a worker's merge into the gate through the factory is allowed", shell("python -m factory gate-merge g1 --pc lead1 --ref origin/feature/497-a-task", worker=True), "allowed"),
    ("N13 a search whose pattern names Stop-Process and taskkill is a search", shell('grep -l "abc\\|Stop-Process\\|taskkill" */agent-*.jsonl'), "allowed"),
    ("N13 a separator inside quotes does not cut the command", shell("grep -n 'a && dotnet test' notes.md; echo \"x | taskkill /IM y\""), "allowed"),
    ("N13 a real taskkill after a quoted pipe is still refused", shell('grep -c "a|b" f.txt | taskkill /IM Project.Api.exe', worker=True), "refused"),
    ("N13 bash -c with two commands in quotes checks both", shell('bash -c "git status && dotnet test tests/Project.Tests"'), "refused"),
    ("N11 the main session's WebFetch is Sonnet's", tool("WebFetch", url="https://example.com", prompt="x"), "refused"),
    ("N11 a worker's WebSearch is allowed", tool("WebSearch", worker=True, query="x"), "allowed"),
    # the lead, 2026-11-27: a restore never clears a cache — it waits for his approval of the prompt
    ("N14 a worker's dotnet nuget locals --clear asks", shell("dotnet nuget locals all --clear", worker=True), "asked"),
    ("N14 the main session's dotnet nuget locals -c asks", shell("dotnet nuget locals global-packages -c", "PowerShell"), "asked"),
    ("N14 listing the NuGet folders is allowed", shell("dotnet nuget locals all --list", worker=True), "allowed"),
    ("N14 a worker's restore --force asks", shell("dotnet restore Project.slnx --force", worker=True), "asked"),
    ("N14 a worker's restore behind a cd and a timeout with --force asks", shell("cd F:/x && timeout 300 dotnet restore Project.slnx --force", worker=True), "asked"),
    ("N14 a worker's plain restore is allowed", shell("dotnet restore Project.slnx", worker=True), "allowed"),
    ("N14 a worker's build with RestoreForce asks", shell("dotnet build Project.slnx -p:RestoreForce=true", worker=True), "asked"),
    ("N14 a worker's deletion of the NuGet packages folder asks", shell("Remove-Item -Recurse -Force C:\\Users\\u\\.nuget\\packages", "PowerShell", worker=True), "asked"),
    ("N14 a worker's rm -rf of ~/.nuget asks", shell("rm -rf ~/.nuget/packages/microsoft.extensions.options", worker=True), "asked"),
    ("N14 cmd /c around nuget locals --clear asks", shell('cmd /c "dotnet nuget locals all --clear"', worker=True), "asked"),
    ("N14 a worker's deletion of bin and obj is allowed", shell("Get-ChildItem backend,tests,tools -Directory -Recurse -Include bin,obj | Remove-Item -Recurse -Force", "PowerShell", worker=True), "allowed"),
    ("N14 a grep for the words «nuget locals --clear» is a search", shell('grep -n "dotnet nuget locals all --clear" CLAUDE.md'), "allowed"),
    ("N14 a forced restore that another rule refuses stays refused", shell("git reset --hard HEAD && dotnet restore --force", worker=True), "refused"),
):
    case(name, call, expected, guard=SECRETS_GUARD if name.startswith("N7") else GUARD)
case("N7 a refused token still lets an ordinary Read through", tool("Read", file_path="CLAUDE.md"), "allowed", "refused", SECRETS_GUARD)
case("N7 a refused token still refuses a secret file's Read", tool("Read", file_path=SECRET), "refused", "refused", SECRETS_GUARD)

# ---- Lane 954 (2026-11-29): nothing new at the top of the primary checkout or of a lane's worktree, for everyone. The hook is run from copies
# in a fixture — <fix>/main with a .git folder (the primary), <fix>/lanes/L496 with a .git file naming it (a lane's worktree) — so the answers
# do not depend on the tree this check is run from, which is itself a lane's worktree in a lane's run.
FIX = tempfile.mkdtemp(prefix="top-level-", dir=SCRATCH)
MAIN = os.path.join(FIX, "main")
LANE = os.path.join(FIX, "lanes", "L496")
OUTSIDE = os.path.join(FIX, "elsewhere")
for folder in (os.path.join(MAIN, ".git"), os.path.join(MAIN, "docs"), os.path.join(MAIN, "backend"), LANE, OUTSIDE): os.makedirs(folder)
with open(os.path.join(OUTSIDE, "notes.md"), "w", encoding="utf-8") as source: source.write("a note\n")   # A10's source, a real file outside the checkout
OTHER_LANE = os.path.join(FIX, "lanes", "L497")
for lane in (LANE, OTHER_LANE):
    os.makedirs(lane, exist_ok=True)
    with open(os.path.join(lane, ".git"), "w", encoding="utf-8") as pointer:
        pointer.write("gitdir: " + MAIN.replace(os.sep, "/") + "/.git/worktrees/" + os.path.basename(lane) + "\n")


def hook_in(checkout):
    """The hook, its rules (PINNED's values in place of the product's), its probe and git_pointer.py, copied into <checkout> in the kit's own layout."""
    return kit_copy(checkout, rules=pinned_rules())


MAIN_GUARD, LANE_GUARD = hook_in(MAIN), hook_in(LANE)


def at(call, cwd):
    call["cwd"] = cwd
    return call


def reason_in(run):
    try:
        return json.loads(run.stdout).get("hookSpecificOutput", {}).get("permissionDecisionReason", "") if run.stdout.strip() else ""
    except ValueError:
        return ""


BY = {"top": "would be a new entry at the top of a checkout", "worker": "refused — a worker writing"}   # each rule's own words in its refusal


def top(name, call, expected, guard=MAIN_GUARD, by="top", quoted=None):
    """The hook's answer to the call; a refusal counts only when it is the named rule's (its words in the reason), quoting `quoted` when given."""
    global failed
    run = run_guard(call, guard=guard)
    got, reason = read_answer(run), reason_in(run)
    good = got == expected and (expected != "refused" or (BY[by] in reason and (quoted is None or f"«{quoted}»" in reason)))
    if good: print(f"PASS {name}")
    else: print(f"FAIL {name} — expected {expected} by {by}, got {got}: {reason[:160]}"); failed = 1


def write_to(path, worker=False, name="Write"):
    return tool(name, worker=worker, file_path=path, content="x")


top("T1 the main session's new file at the top of the primary checkout is refused", write_to(os.path.join(MAIN, "x.txt")), "refused")
top("T2 a worker's new folder's file at the top of the primary checkout is refused", write_to(os.path.join(MAIN, "change-9", "a.md"), worker=True), "refused")
top("T3 a new file at the top of a lane's worktree is refused as the primary's is", write_to(os.path.join(MAIN, "..", "lanes", "L496", "x.txt")), "refused")
for entry in (("backend", "X.cs"), ("CLAUDE.md",), (".claude", "x.md"), ("docs", "a", "b.md"), ("tools", "pipeline", "x.sh")):
    top(f"T4 a write to {'/'.join(entry)} is allowed", write_to(os.path.join(MAIN, *entry)), "allowed")
top("T4 an Edit of README.md is allowed", tool("Edit", file_path=os.path.join(MAIN, "README.md"), old_string="a", new_string="b"), "allowed")
FORMS = ("mkdir change-9", "echo a > notes.md", "New-Item -ItemType Directory -Path change-9", "cp a.txt change-9/", "Out-File -FilePath x.log", "touch y.txt", "echo a | tee z.log",
         "echo a >>notes.md", "bash -c 'mkdir change-9'")
for form in FORMS:
    top(f"T5 «{form}» at the primary checkout's top is refused", at(shell(form, "PowerShell" if form.startswith(("New-Item", "Out-File")) else "Bash"), MAIN), "refused")
for form in ("git status 2>&1", "echo x > /dev/null", "echo x >$null", "echo x > NUL", "mkdir -p ../work/change-9", "mkdir -p docs/new", 'echo "a > b"', "echo a > $LANE/x.log",
             "git log 2>/dev/null"):
    top(f"T6 «{form}» is not a new entry at the top: allowed", at(shell(form), MAIN), "allowed")
top("T6 «dotnet build 2>&1» by a worker is not a new entry at the top: allowed", at(shell("dotnet build 2>&1", worker=True), MAIN), "allowed")
top("T7 a cd to the checkout first: mkdir lands at its top and is refused", at(shell(f'cd "{MAIN}" && mkdir change-9'), OUTSIDE), "refused")
top("T8 a write to the work root beside the primary is allowed", write_to(os.path.join(FIX, "work", "change-9", "a.md")), "allowed")
long_path = os.path.join(MAIN, "a" * (300 - len(MAIN) - 1))   # the whole path 300 characters, the checkout's own included
if len(long_path) != 300: print(f"FAIL T9 the fixture's path is {len(long_path)} characters, not 300"); failed = 1
top("T9 a 300-character path is refused with its first 120 characters quoted, and no more", write_to(long_path), "refused", quoted=long_path[:120])
top("T10 from a lane's copy of the hook, the primary's top is refused to the main session", at(write_to(os.path.join(MAIN, "x.txt")), LANE), "refused", LANE_GUARD)
top("T10 from a lane's copy of the hook, another lane's top (L497, a worktree of the primary too) is refused to a worker", at(write_to(os.path.join(OTHER_LANE, "x.txt"), worker=True), LANE), "refused", LANE_GUARD)
top("T10 from a lane's copy of the hook, the work root is allowed", at(write_to(os.path.join(FIX, "work", "change-9", "a.md")), LANE), "allowed", LANE_GUARD)
top("T11 two cds in a row: the second is relative to the first's folder", at(shell(f'cd "{FIX}" && cd main && mkdir change-9'), OUTSIDE), "refused")
top("T12 from a lane's copy of the hook, a worker's write in the primary is still refused", write_to(os.path.join(MAIN, "backend", "X.cs"), worker=True), "refused", LANE_GUARD, by="worker")
top("T12 from a lane's copy of the hook, a worker's write in its own lane is allowed", write_to(os.path.join(LANE, "backend", "X.cs"), worker=True), "allowed", LANE_GUARD)
top("T12 from a lane's copy of the hook, the main session's write in the primary is allowed", write_to(os.path.join(MAIN, "backend", "X.cs")), "allowed", LANE_GUARD)
NOTES = os.path.join(OUTSIDE, "notes.md")
if not os.path.isfile(NOTES): print(f"FAIL T13 the fixture's source {NOTES} is not a file"); failed = 1
for verb, shell_name in (("cp", "Bash"), ("mv", "Bash"), ("Copy-Item", "PowerShell"), ("Move-Item", "PowerShell")):
    source = f'"{NOTES}"'   # quoted: Bash keeps a native path's backslashes only inside quotes, so the source is the fixture's own file
    top(f"T13 {verb} into «.» at the primary's top is refused, the source's own name checked", at(shell(f"{verb} {source} .", shell_name), MAIN), "refused",
        quoted="./notes.md")
    top(f"T14 {verb} into the existing folder docs/ is allowed", at(shell(f"{verb} {source} docs/", shell_name), MAIN), "allowed")
top("T15 cd, pushd, popd: the folder pushd left is the one popd comes back to", at(shell(f'cd "{MAIN}" && pushd "{OUTSIDE}" && popd && mkdir change-9'), OUTSIDE), "refused")
top("T16 cd - goes back to the folder before the last cd", at(shell(f'cd "{MAIN}" && cd "{OUTSIDE}" && cd - && mkdir change-9'), OUTSIDE), "refused")
top("T18 New-Item with -Path and -Name: the path joined with the name is the target, refused at the top", at(shell("New-Item -ItemType File -Path . -Name notes.md", "PowerShell"), MAIN), "refused")
top("T18 New-Item -Path docs -Name notes.md is allowed", at(shell("New-Item -ItemType File -Path docs -Name notes.md", "PowerShell"), MAIN), "allowed")
# ---- fix 1 of Lane 954: the forms the verifier and the hunt found unseen, each refused at the top and allowed one level down
top("T19 mkdir -- -notes: an operand after -- is a folder, refused at the top", at(shell("mkdir -- -notes"), MAIN), "refused")
top("T19 mkdir -- docs/-notes is allowed", at(shell("mkdir -- docs/-notes"), MAIN), "allowed")
top("T20 Bash: a redirection to «docs\\ notes.log» is the new top-level file «docs notes.log», refused", at(shell("echo a > docs\\ notes.log"), MAIN), "refused")
top("T20 Bash: a redirection to «docs/notes\\ x.log» is inside docs, allowed", at(shell("echo a > docs/notes\\ x.log"), MAIN), "allowed")
for form in ("Set-Content -FilePath x.txt -Value a", "Add-Content -FilePath:y.txt -Value a", "Set-Content -Path:z.txt -Value a"):
    top(f"T21 «{form}» at the top is refused", at(shell(form, "PowerShell"), MAIN), "refused")
top("T21 Set-Content -FilePath docs/x.txt is allowed", at(shell("Set-Content -FilePath docs/x.txt -Value a", "PowerShell"), MAIN), "allowed")
top("T22 Set-Content to a list, docs/a.txt,notes.txt: each element is a target, notes.txt refused", at(shell("Set-Content -Path docs/a.txt,notes.txt -Value a", "PowerShell"), MAIN), "refused")
top("T22 Set-Content to a list inside docs is allowed", at(shell("Set-Content -Path docs/a.txt, docs/b.txt -Value a", "PowerShell"), MAIN), "allowed")
top("T22 Copy-Item of a list into «.»: each source by its own name, notes.md refused though the last is docs",
    at(shell(f"Copy-Item {os.path.join(OUTSIDE, 'notes.md')},{os.path.join(OUTSIDE, 'docs')} -Destination .", "PowerShell"), MAIN), "refused")
top("T22 Copy-Item of a list into docs is allowed", at(shell(f"Copy-Item {os.path.join(OUTSIDE, 'a.md')},{os.path.join(OUTSIDE, 'b.md')} docs", "PowerShell"), MAIN), "allowed")
top("T22 Bash: a comma is part of a file's name, «cp a.md,b.md docs/» copies one file into docs: allowed", at(shell(f"cp {os.path.join(OUTSIDE, 'a.md,b.md')} docs/"), MAIN), "allowed")
top("T23 cd docs>notes.md: the redirection is the cd's, made before it moves, at the top: refused", at(shell("cd docs>notes.md"), MAIN), "refused")
top("T23 cd docs && echo a>notes.md lands in docs: allowed", at(shell("cd docs && echo a>notes.md"), MAIN), "allowed")
top("T24 a worker's Write in .claude/worktrees-not-allowed is not inside .claude/worktrees: refused", write_to(os.path.join(MAIN, ".claude", "worktrees-not-allowed", "x.txt"), worker=True), "refused", by="worker")
# T25: a hook whose checkout's .git is neither a folder nor a worktree's pointer — unreadable text, or another line — has its own checkout
# as its one root (A1): its top refused, a lanes folder beside it no root, and the hook never fails on it
for label, content in (("not UTF-8", b"\xff\xfegitdir: x\n"), ("another line", b"not a pointer\n")):
    odd = os.path.join(FIX, "odd-" + label.replace(" ", "-"))
    os.makedirs(os.path.join(odd, "repo"))
    with open(os.path.join(odd, "repo", ".git"), "wb") as pointer: pointer.write(content)
    odd_lane = os.path.join(odd, "lanes", "L496"); os.makedirs(odd_lane)
    odd_guard = hook_in(os.path.join(odd, "repo"))
    top(f"T25 .git {label}: the hook's own top is refused", write_to(os.path.join(odd, "repo", "x.txt")), "refused", odd_guard)
    top(f"T25 .git {label}: a lanes folder beside it is no root, its top allowed", write_to(os.path.join(odd_lane, "x.txt")), "allowed", odd_guard)
    run = run_guard(write_to(os.path.join(odd, "repo", "docs", "a.md")), guard=odd_guard)
    good = run.returncode == 0 and not run.stdout.strip()
    print(f"PASS T25 .git {label}: a write one level down is allowed, silently — no failure, no warning" if good else f"FAIL T25 .git {label}: exit {run.returncode} out {run.stdout.strip()[:160]} err {run.stderr.strip()[:160]}")
    failed |= 0 if good else 1

# ---- fix 2 of Lane 954: the forms the verifier and the hunt of round 1 found unseen
# T26: a linked checkout nested inside the primary (.claude/worktrees/W1): from its own copy of the hook its top is its own, never the
# primary's .claude entry — the deepest root that holds a path is its checkout
NESTED = os.path.join(MAIN, ".claude", "worktrees", "W1")
os.makedirs(NESTED)
with open(os.path.join(NESTED, ".git"), "w", encoding="utf-8") as pointer:
    pointer.write("gitdir: " + MAIN.replace(os.sep, "/") + "/.git/worktrees/W1\n")
NESTED_GUARD = hook_in(NESTED)
top("T26 a linked checkout nested in the primary: from its own hook, a new file at its top is refused", write_to(os.path.join(NESTED, "x.txt")), "refused", NESTED_GUARD)
top("T26 a linked checkout nested in the primary: from its own hook, its docs/a.md is allowed", write_to(os.path.join(NESTED, "docs", "a.md")), "allowed", NESTED_GUARD)
top("T26 a linked checkout nested in the primary: from its own hook, the primary's top is still refused", write_to(os.path.join(MAIN, "x.txt")), "refused", NESTED_GUARD)
# T27: a lane-shaped name under lanes is a root only when it is a folder: lanes/L999 does not exist, so nothing in it is a checkout's top
top("T27 lanes/L999 does not exist: a write under it is no checkout's top, allowed", write_to(os.path.join(FIX, "lanes", "L999", "x.txt")), "allowed")
top("T27 lanes/L999 does not exist: from a lane's hook too, allowed", write_to(os.path.join(FIX, "lanes", "L999", "x.txt")), "allowed", LANE_GUARD)
# T28: a cd's operand is read as its shell reads it — `--` ends its options, a Bash backslash escapes a space
DOCS = os.path.join(MAIN, "docs")
top("T28 cd -- .. from docs moves to the primary's top: mkdir change-9 refused", at(shell("cd -- .. && mkdir change-9"), DOCS), "refused")
top("T28 cd -- docs from the primary: mkdir change-9 lands in docs, allowed", at(shell("cd -- docs && mkdir change-9"), MAIN), "allowed")
top("T28 Bash: cd a\\ b/../.. from docs is the folder «a b/../..», the primary's top: mkdir change-9 refused", at(shell("cd a\\ b/../.. && mkdir change-9"), DOCS), "refused")
top("T28 Bash: cd \"a b\"/.. from docs stays in docs: mkdir change-9 allowed", at(shell('cd "a b"/.. && mkdir change-9'), DOCS), "allowed")
top("T28 Set-Location -Path .. from docs moves to the top: New-Item change-9 refused", at(shell("Set-Location -Path .. ; New-Item -ItemType Directory -Path change-9", "PowerShell"), DOCS), "refused")
# T29: two redirections with nothing between them are two files: the second, at the top, is refused
for shell_name in ("Bash", "PowerShell"):
    top(f"T29 {shell_name}: echo a >docs/out.log>notes.log opens notes.log at the top: refused", at(shell("echo a >docs/out.log>notes.log", shell_name), MAIN), "refused")
    top(f"T29 {shell_name}: echo a >docs/out.log>docs/notes.log stays in docs: allowed", at(shell("echo a >docs/out.log>docs/notes.log", shell_name), MAIN), "allowed")
top("T29 Bash: echo a 2>docs/e.log>>notes.log appends to notes.log at the top: refused", at(shell("echo a 2>docs/e.log>>notes.log"), MAIN), "refused")
# ---- fix 3 of Lane 954: each shell's own escape. In PowerShell a backslash is a folder separator and never escapes a quote, so a quoted
# folder ending in one closes its quote, and the separator after it starts the next command; PowerShell's escape is the backtick, Bash's the backslash
top("T30 PowerShell: Set-Location \"<primary>\\\"; New-Item change-9 — the quote closes at the folder's last backslash: refused",
    at(shell(f'Set-Location "{MAIN}{os.sep}"; New-Item -ItemType Directory -Path change-9', "PowerShell"), OUTSIDE), "refused")
top("T30 PowerShell: cd \"<primary>\\\"; echo a > notes.md: refused", at(shell(f'cd "{MAIN}{os.sep}"; echo a > notes.md', "PowerShell"), OUTSIDE), "refused")
top("T30 PowerShell: Set-Location \"<primary>\\docs\\\"; New-Item change-9 lands in docs: allowed",
    at(shell(f'Set-Location "{DOCS}{os.sep}"; New-Item -ItemType Directory -Path change-9', "PowerShell"), OUTSIDE), "allowed")
top("T30 PowerShell: echo \"a`\" > notes.md\" — the backtick escapes the quote, no redirection: allowed", at(shell('echo "a`" > notes.md"', "PowerShell"), MAIN), "allowed")
top("T30 Bash: echo \"a\\\" > notes.md\" — the backslash escapes the quote, no redirection: allowed", at(shell('echo "a\\" > notes.md"'), MAIN), "allowed")
# ---- fix 4 of Lane 954: what the verifier and the hunt of round 3 found unseen
# T31: Bash's single & ends a command as ; does (it runs the one before it in the background); `&>` and `>&` are redirections, not separators
top("T31 Bash: echo ready & mkdir change-9 — the mkdir after & is a command of its own, at the top: refused", at(shell("echo ready & mkdir change-9"), MAIN), "refused")
top("T31 Bash: echo ready & mkdir docs/x lands in docs: allowed", at(shell("echo ready & mkdir docs/x"), MAIN), "allowed")
top("T31 Bash: echo a &> notes.log opens notes.log at the top: refused", at(shell("echo a &> notes.log"), MAIN), "refused")
top("T31 Bash: a worker's dotnet build >docs/b.log 2>&1 & wait is no new entry: allowed", at(shell("dotnet build >docs/b.log 2>&1 & wait", worker=True), MAIN), "allowed")
# T32: a heredoc's marker inside quotes is text, so the lines after it are still commands; a real heredoc's body stays data
top("T32 Bash: echo 'syntax: <<EOF' then mkdir change-9 on the next line — no heredoc: refused", at(shell("echo 'syntax: <<EOF'\nmkdir change-9"), MAIN), "refused")
top("T32 Bash: a real heredoc's body line «mkdir change-9» is data: allowed", at(shell("cat <<EOF > docs/a.md\nmkdir change-9\nEOF"), MAIN), "allowed")
# T33: PowerShell's backtick escapes a space outside quotes too, so «notes` file.md» is the one name «notes file.md»
top("T33 PowerShell: New-Item -Path notes` file.md is the top-level file «notes file.md»: refused",
    at(shell("New-Item -ItemType File -Path notes` file.md", "PowerShell"), MAIN), "refused", quoted="notes file.md")
top("T33 PowerShell: echo a > notes` file.md opens «notes file.md» at the top: refused",
    at(shell("echo a > notes` file.md", "PowerShell"), MAIN), "refused", quoted="notes file.md")
top("T33 PowerShell: New-Item -Path docs/notes` file.md is inside docs: allowed", at(shell("New-Item -ItemType File -Path docs/notes` file.md", "PowerShell"), MAIN), "allowed")
# T34: cp's -s (a symbolic link) is a switch and its -S (a suffix) takes a value: a short option is read with its own case
top("T34 cp -s <notes> . makes ./notes.md at the top: refused, the source's own name checked", at(shell(f'cp -s "{NOTES}" .'), MAIN), "refused", quoted="./notes.md")
top("T34 cp -S .bak <notes> . — .bak is -S's value, not a source: refused for ./notes.md", at(shell(f'cp -S .bak "{NOTES}" .'), MAIN), "refused", quoted="./notes.md")
# T35: popd leaves a folder as cd does, so a cd - after it goes back to the folder popd left
top("T35 from docs: pushd .. && popd && cd - && touch notes.md lands at the top: refused", at(shell("pushd .. && popd && cd - && touch notes.md"), DOCS), "refused")
top("T35 from docs: pushd .. && popd && touch notes.md lands in docs: allowed", at(shell("pushd .. && popd && touch notes.md"), DOCS), "allowed")
# ---- fix 5 of Lane 954: what the verifier and the hunt of round 4 found unseen
# T36: Bash's here-string <<< is a word given on stdin, never a heredoc: the line after it is still a command
top("T36 Bash: cat <<< ready then mkdir change-9 on the next line — no heredoc: refused", at(shell("cat <<< ready\nmkdir change-9"), MAIN), "refused")
top("T36 Bash: cat <<< ready then mkdir docs/x on the next line lands in docs: allowed", at(shell("cat <<< ready\nmkdir docs/x"), MAIN), "allowed")
# T37: Bash's |& is one pipe (stderr with stdout), so the command after it starts at its own word
top("T37 Bash: printf x |& tee notes.log opens notes.log at the top: refused", at(shell("printf x |& tee notes.log"), MAIN), "refused", quoted="notes.log")
top("T37 Bash: printf x |& tee docs/notes.log stays in docs: allowed", at(shell("printf x |& tee docs/notes.log"), MAIN), "allowed")
# T38: outside quotes Bash's backslash takes the next character as itself — an escaped & or > is text, an escaped backslash is not an escape
top("T38 Bash: echo ready \\& mkdir change-9 is one echo, no second command: allowed", at(shell("echo ready \\& mkdir change-9"), MAIN), "allowed")
top("T38 Bash: echo x \\> notes.log is one echo, no redirection: allowed", at(shell("echo x \\> notes.log"), MAIN), "allowed")
top("T38 Bash: echo x \\\\> notes.log — an escaped backslash, then a real redirection at the top: refused", at(shell("echo x \\\\> notes.log"), MAIN), "refused")
top("T38 Bash: echo x \\\\& mkdir change-9 — an escaped backslash, then a real &: refused", at(shell("echo x \\\\& mkdir change-9"), MAIN), "refused")
top("T38 PowerShell: a backslash is no escape there, so echo x \\> notes.log opens notes.log: refused", at(shell("echo x \\> notes.log", "PowerShell"), MAIN), "refused")
# T39: a list Bash or PowerShell runs in the background with & runs in a subshell, so its cd never moves the folder of what follows; cmd's & runs in order
top("T39 Bash: cd docs & mkdir change-9 — the cd runs in the background, the mkdir at the top: refused", at(shell("cd docs & mkdir change-9"), MAIN), "refused")
top("T39 Bash: cd docs && touch a.md & touch notes.md — the whole list before & is the background's: refused", at(shell("cd docs && touch a.md & touch notes.md"), MAIN), "refused", quoted="notes.md")
top("T39 Bash: cd docs && mkdir change-9 & — the mkdir in the background list lands in docs: allowed", at(shell("cd docs && mkdir change-9 &"), MAIN), "allowed")
top("T39 Bash: cd docs; mkdir x & mkdir change-9 — the cd before ; is the foreground's: allowed", at(shell("cd docs; mkdir x & mkdir change-9"), MAIN), "allowed")
top("T39 cmd: cd docs & mkdir change-9 — cmd's & runs one after the other, in docs: allowed", at(shell('cmd /c "cd docs & mkdir change-9"'), MAIN), "allowed")
# T40: a .git file whose gitdir line holds a NUL names no primary (A1, as WorkRoot.cs answers): the hook's own checkout is its one root
NUL_REPO = os.path.join(FIX, "nul-pointer", "lanes", "L496")
os.makedirs(NUL_REPO); os.makedirs(os.path.join(FIX, "nul-pointer", "lanes", "L497"))
with open(os.path.join(NUL_REPO, ".git"), "w", encoding="utf-8") as pointer:
    pointer.write("gitdir: " + os.path.join(FIX, "nul-pointer").replace(os.sep, "/") + "/p\0x/.git/worktrees/L496\n")
NUL_GUARD = hook_in(NUL_REPO)
top("T40 .git naming a primary with a NUL: the hook's own top is refused", write_to(os.path.join(NUL_REPO, "x.txt")), "refused", NUL_GUARD)
top("T40 .git naming a primary with a NUL: a lanes folder beside it is no root, a sibling's top allowed", write_to(os.path.join(FIX, "nul-pointer", "lanes", "L497", "x.txt")), "allowed", NUL_GUARD)
run = run_guard(write_to(os.path.join(NUL_REPO, "docs", "a.md")), guard=NUL_GUARD)
good = run.returncode == 0 and not run.stdout.strip()
print(f"PASS T40 .git naming a primary with a NUL: a write one level down is allowed, silently" if good else f"FAIL T40 .git with a NUL: exit {run.returncode} out {run.stdout.strip()[:160]} err {run.stderr.strip()[:160]}")
failed |= 0 if good else 1

top("N10 a worker's Write inside the primary checkout is refused", write_to(os.path.join(MAIN, "backend", "X.cs"), worker=True), "refused", by="worker")
top("N10 a worker's Edit inside the primary checkout is refused", tool("Edit", worker=True, file_path=os.path.join(MAIN, "CLAUDE.md"), old_string="a", new_string="b"), "refused", by="worker")
top("N10 a lane coder's Write in its own worktree is allowed", write_to(os.path.join(MAIN, "..", "lanes", "L496", "backend", "X.cs"), worker=True), "allowed")
top("N10 a worker's Write under .claude/worktrees is allowed", write_to(os.path.join(MAIN, ".claude", "worktrees", "w", "x.txt"), worker=True), "allowed")
top("N10 a worker's report in a scratch folder is allowed", write_to(os.path.join(SCRATCH, "report.md"), worker=True), "allowed")
top("N10 the main session's Write inside the checkout is allowed", write_to(os.path.join(MAIN, "backend", "X.cs")), "allowed")

# N12: the incident of 2026-11-13 — a rules file without the new keys keeps the old rules and never crashes the hook
OLD = tempfile.mkdtemp(prefix="session-guard-old-rules-")
kept = json.load(open(os.path.join(KIT, "tools", "guards", "command-rules.json"), encoding="utf-8"))
for key in ("everyone_tool_rules", "everyone_command_rules", "everyone_ask_rules", "worker_command_rules", "worker_writes", "secret_files", "top_level"): kept.pop(key, None)
OLD_GUARD = kit_copy(OLD, rules=kept)
case("N12 without the new keys: git status runs, no crash", shell("git status"), "allowed", guard=OLD_GUARD)
case("N12 without the new keys: the old push rule still refuses", shell("git push"), "refused", guard=OLD_GUARD)
case("N12 without top_level: a new file at the top of the hook's own checkout is no refusal", tool("Write", file_path=os.path.join(OLD, "x.txt"), content="x"), "allowed", guard=OLD_GUARD)
case("N12 without the new keys: a worker's Write runs", tool("Write", worker=True, file_path=os.path.join(ROOT, "x.txt"), content="x"), "allowed", guard=OLD_GUARD)
shutil.rmtree(OLD, ignore_errors=True)

# T: a work item (R15, A1, A10) — KIT_ROLE=developer: a direct git push is allowed only for their own task branch, in an explicit form;
# the lead's steps are refused; with the variable unset or `lead` nothing changes. The calls run in a scratch repository whose config names
# the task of each branch (task/9999-test-run → 9999; task/12-x-y → 9999, a branch whose recorded task is not the id in its name); each
# is a real local branch, since a name that is none is refused (T14).
TEAM = os.path.join(SCRATCH, "team-repo")
os.makedirs(TEAM)
for step in (["init", "-q"], ["-c", "user.name=kit", "-c", "user.email=kit@localhost", "commit", "-q", "--allow-empty", "-m", "start"],
             ["branch", "task/9999-test-run"], ["branch", "task/12-x-y"], ["branch", "task/77-padded-id"],
             ["config", "branch.task/9999-test-run.kitTask", "9999"], ["config", "branch.task/12-x-y.kitTask", "9999"]):
    subprocess.run(["git", "-C", TEAM, *step], check=True, capture_output=True)


def team_answers(command, role="developer", where=None, hook_in=None):
    """The answers to the same call as the main session's and as a worker's, {"main": …, "worker": …}, KIT_ROLE set to <role> — removed
    from the environment when None, whatever the environment this check runs in holds: the call's own cwd is <where> (the scratch
    repository when None) and the hook process runs in <hook_in> (the same folder when None)."""
    env = {k: v for k, v in os.environ.items() if k != "KIT_ROLE"}
    env.update(KIT_TOKEN_STATE="ok", KIT_WORK=os.path.join(SCRATCH, "work-root"))
    if role is not None: env["KIT_ROLE"] = role
    got = {}
    for caller, worker in (("main", False), ("worker", True)):
        call = at(shell(command, worker=worker), where or TEAM)
        run = subprocess.run([sys.executable, "-I", os.path.abspath(GUARD)], input=json.dumps(call), capture_output=True, text=True, encoding="utf-8", timeout=30, env=env, cwd=hook_in or where or TEAM)
        got[caller] = read_answer(run)
    return got


def expect(name, holds, detail):
    global failed
    if holds: print(f"PASS {name}")
    else: print(f"FAIL {name} — {detail}"); failed = 1


def team(name, command, expected, role="developer", where=None, hook_in=None):
    """team_answers, each caller expected to get <expected>: one line per caller."""
    got = team_answers(command, role, where, hook_in)
    for caller, label in (("main", "the main session"), ("worker", "a worker")):
        expect(f"{name} ({label})", got[caller] == expected, f"expected {expected}, got {got[caller]}")


got = team_answers("git push origin sprint/01")
expect("T1 developer push of sprint refused: the main session's and a worker's", got == {"main": "refused", "worker": "refused"}, got)
got = team_answers("git push -u origin task/9999-test-run")
expect("T2 own task branch allowed: the main session's and a worker's", got == {"main": "allowed", "worker": "allowed"}, got)
# T3: KIT_ROLE removed from the environment (and `lead`): a worker's push of the CR branch is allowed and the main session's refused, as today
for role in (None, "lead"):
    got = team_answers("git push -u origin CRs/change-9", role=role)
    expect(f"T3 CR branch unchanged with KIT_ROLE {role or 'unset'}: a worker's push allowed, the main session's refused (every push is Haiku's)",
           got == {"main": "refused", "worker": "allowed"}, got)
team("T4 unowned task branch refused: task/12-x-y whose recorded task is 9999", "git push origin task/12-x-y", "refused")
team("T5 effective developer push refs: the explicit form refs/heads/b:refs/heads/b is allowed", "git push origin refs/heads/task/9999-test-run:refs/heads/task/9999-test-run", "allowed")
team("T5b the upstream option and porcelain are allowed", "git push --porcelain --set-upstream origin task/9999-test-run", "allowed")
for command in ("git push", "git push origin HEAD", "git push origin task/9999-test-run sprint/01", "git push origin task/9999-test-run:sprint/01", "git push --follow-tags origin task/9999-test-run",
                "git push origin --delete task/9999-test-run", "git push origin :task/9999-test-run", "git push --all origin", "git push --mirror origin", "git push --tags origin",
                "git push --force origin task/9999-test-run", "git push origin task/9999-test-run v1", "git push upstream task/9999-test-run",
                "git -c push.followTags=true push origin task/9999-test-run"):
    team(f"T6 effective developer push refs: «{command}» refused", command, "refused")
subprocess.run(["git", "-C", TEAM, "config", "push.followTags", "true"], check=True, capture_output=True)
team("T7 the allowed form with push.followTags set is refused", "git push -u origin task/9999-test-run", "refused")
subprocess.run(["git", "-C", TEAM, "config", "--unset", "push.followTags"], check=True, capture_output=True)
team("T8 the lead's step refused on a developer's PC: factory merge", "python -m factory merge 41", "refused")
team("T8b factory release-prs refused", "python -m factory release-prs --worktree X:/int --repo-name r", "refused")
team("T8b2 a developer releases their own claim", "python -m factory release 9 --pc dev1", "allowed")
team("T8c factory sync refused", "python -m factory sync", "refused")
team("T8d factory request refused", "python -m factory request mail.txt", "refused")
team("T8d2 factory init refused", "python -m factory init --apply", "refused")
team("T8d3 factory sprint-start refused", "python -m factory sprint-start 02", "refused")
team("T8d4 factory sync-pr refused", "python -m factory sync-pr 02", "refused")
team("T8d5 factory setup refused", "python -m factory setup --apply", "refused")
team("T8d6 factory review-pr refused", "python -m factory review-pr 41 --pc dev3 --apply", "refused")
team("T8e factory finish is the developer's own", "python -m factory finish 9999 --pc dev1", "allowed")
team("T8e2 factory inbox is everyone's, read only", "python -m factory inbox --pc dev1 --json --new", "allowed")
team("T8f factory request refused", "python -m factory request notes.txt", "refused")
# T7b: push.followTags is read as git reads a boolean — yes, on and 1 are true as well
for value in ("yes", "on", "1", "TRUE"):
    subprocess.run(["git", "-C", TEAM, "config", "push.followTags", value], check=True, capture_output=True)
    team(f"T7b the allowed form with push.followTags={value} is refused", "git push -u origin task/9999-test-run", "refused")
subprocess.run(["git", "-C", TEAM, "config", "--unset", "push.followTags"], check=True, capture_output=True)
# T7c: a valueless «followTags» line under [push] is true as git reads a boolean, though git config --get prints nothing for it
with open(os.path.join(TEAM, ".git", "config"), "a", encoding="utf-8", newline="\n") as config_file: config_file.write("[push]\n\tfollowTags\n")
team("T7c the allowed form with a valueless push.followTags entry is refused", "git push -u origin task/9999-test-run", "refused")
subprocess.run(["git", "-C", TEAM, "config", "--unset", "push.followTags"], check=True, capture_output=True)
team("T7d the allowed form once that entry is removed is allowed again", "git push -u origin task/9999-test-run", "allowed")
# T9: the checkout a push acts on is the call's own folder, never the hook process's: OTHER records no task for task/9999-test-run
OTHER = os.path.join(SCRATCH, "other-repo")
os.makedirs(OTHER)
subprocess.run(["git", "-C", OTHER, "init", "-q"], check=True, capture_output=True)
OTHER_POSIX = OTHER.replace("\\", "/")
team("T9 the call's own checkout records the task: allowed while the hook process runs elsewhere", "git push -u origin task/9999-test-run", "allowed", hook_in=OTHER)
team("T9b the call's own checkout records no task: refused while the hook process runs in one that does", "git push -u origin task/9999-test-run", "refused", where=OTHER, hook_in=TEAM)
team("T9c a push into another checkout (git -C) is refused", f"git -C {OTHER_POSIX} push origin task/9999-test-run", "refused")
team("T9d a push after a folder change is refused", f"cd {OTHER_POSIX} && git push origin task/9999-test-run", "refused")
team("T9e a push with --git-dir is refused", f"git --git-dir={OTHER_POSIX}/.git push origin task/9999-test-run", "refused")
# T10 (verify r3): a global option before «push», with or without its own value, is no explicit form — the push is still read as one and refused
for command in ("git -c user.name=kit push origin sprint/01", "git --namespace kit push origin sprint/01", "git --no-pager push origin sprint/01",
                "git -c user.name=kit push -u origin task/9999-test-run"):
    team(f"T10 a global option before push: «{command}» refused", command, "refused")
# T11 (verify r3): the recorded work item is compared as git prints it — a value padded with spaces is not the id in the branch's name
subprocess.run(["git", "-C", TEAM, "config", "branch.task/77-padded-id.kitTask", " 77 "], check=True, capture_output=True)
team("T11 a padded kitTask is not the branch's id: refused", "git push -u origin task/77-padded-id", "refused")
# T12 (verify r4): the shorthand is a local branch and nothing else — a tag of the same name, its task recorded, would be what is sent
subprocess.run(["git", "-C", TEAM, "config", "branch.task/88-tagged-name.kitTask", "88"], check=True, capture_output=True)
subprocess.run(["git", "-C", TEAM, "tag", "task/88-tagged-name"], check=True, capture_output=True)
team("T12 a tag named as a task branch, no branch of that name: refused", "git push -u origin task/88-tagged-name", "refused")
subprocess.run(["git", "-C", TEAM, "branch", "task/88-tagged-name"], check=True, capture_output=True)
team("T12b a task branch a tag shares its name with: refused", "git push -u origin task/88-tagged-name", "refused")
subprocess.run(["git", "-C", TEAM, "tag", "-d", "task/88-tagged-name"], check=True, capture_output=True)
team("T12c the same branch once the tag is gone: allowed", "git push -u origin task/88-tagged-name", "allowed")
# T13 (verify r4): git as Windows spells it is the same git — git.exe, and either by its full path
for command in ("git.exe push origin sprint/01", "C:/Git/cmd/git.exe push origin sprint/01", "GIT.EXE push origin HEAD"):
    team(f"T13 «{command}» refused", command, "refused")
team("T13b «git.exe push -u origin task/9999-test-run» allowed", "git.exe push -u origin task/9999-test-run", "allowed")
# T15 (verify r4): a slug of one word is no task branch — the approved rule's two to five words
subprocess.run(["git", "-C", TEAM, "branch", "task/55-one"], check=True, capture_output=True)
subprocess.run(["git", "-C", TEAM, "config", "branch.task/55-one.kitTask", "55"], check=True, capture_output=True)
team("T15 a one-word slug: refused", "git push -u origin task/55-one", "refused")
# T13c (verify r5): git by a quoted path with spaces, PowerShell's call operator before it, is a push all the same: refused
for command in ('& "C:/Program Files/Git/cmd/git.exe" push origin sprint/01', '& "C:/Program Files/Git/cmd/git.exe" push -u origin task/9999-test-run'):
    team(f"T13c «{command}» refused", command, "refused")
# T16 (verify r5): git cannot be asked about the branch (the call's folder is gone) — no decision, so the push is refused, never let through
team("T16 a push whose checkout git cannot read: refused", "git push -u origin task/9999-test-run", "refused",
     where=os.path.join(SCRATCH, "no-such-folder"), hook_in=TEAM)
# T14 (verify r4): a task branch whose task is recorded but which is no local branch is refused
subprocess.run(["git", "-C", TEAM, "config", "branch.task/66-gone-branch.kitTask", "66"], check=True, capture_output=True)
team("T14 a recorded task with no local branch: refused", "git push -u origin task/66-gone-branch", "refused")
# T17 (verify r6): PowerShell's folder verbs in any case are a folder change all the same — the push would run in another checkout
for command in (f"set-location {OTHER_POSIX}; git push -u origin task/9999-test-run", f"SET-LOCATION {OTHER_POSIX}; git push -u origin task/9999-test-run",
                f"push-location {OTHER_POSIX}; git push -u origin task/9999-test-run", f"CD {OTHER_POSIX}; git push -u origin task/9999-test-run"):
    team(f"T17 «{command.replace(OTHER_POSIX, '<other>')}» refused", command, "refused")
# T17b (verify r7): a folder change on a line of its own before the push, in a command of several lines, is a folder change all the same
for command in (f"git status\nset-location {OTHER_POSIX}\ngit push -u origin task/9999-test-run", f"git status\r\ncd {OTHER_POSIX}\r\ngit push -u origin task/9999-test-run"):
    team(f"T17b «{command.replace(OTHER_POSIX, '<other>')!r}» refused", command, "refused")
# T18: PowerShell's Pop-Location is a folder change, and git spelled in capitals is the same git push
for command in ("Pop-Location; git push -u origin task/9999-test-run", "pop-location\ngit push -u origin task/9999-test-run",
                f"cd {OTHER_POSIX}; GIT push -u origin task/9999-test-run", f"cd {OTHER_POSIX}; Git.exe push -u origin task/9999-test-run",
                "cd; git push -u origin task/9999-test-run", "popd&& git push -u origin task/9999-test-run"):
    team(f"T18 «{command.replace(OTHER_POSIX, '<other>')!r}» refused", command, "refused")
# T18b: a folder verb named with its module, as PowerShell allows, is a folder change all the same
QUALIFIED = "Microsoft.PowerShell.Management\\"
for command in (f"{QUALIFIED}Pop-Location; git push -u origin task/9999-test-run", f"{QUALIFIED}Set-Location {OTHER_POSIX}; git push -u origin task/9999-test-run",
                f"{QUALIFIED}Push-Location {OTHER_POSIX}; git push -u origin task/9999-test-run", f"git status\n{QUALIFIED}set-location {OTHER_POSIX}\ngit push -u origin task/9999-test-run"):
    team(f"T18b «{command.replace(OTHER_POSIX, '<other>')!r}» refused", command, "refused")
team("T18b the push alone, with no folder verb before it, stays allowed", "git push -u origin task/9999-test-run", "allowed")
# T19: every branch kind the launcher names (launcher.BRANCH_KINDS, and docs for a design session) is a task branch; the old
# feature/ and bugfix/ shapes are not
for kind, number in (("bug", 101), ("story", 102), ("enhancement", 103), ("docs", 104)):
    name = "%s/%d-two-words" % (kind, number)
    subprocess.run(["git", "-C", TEAM, "branch", name], check=True, capture_output=True)
    subprocess.run(["git", "-C", TEAM, "config", "branch.%s.kitTask" % name, str(number)], check=True, capture_output=True)
    team(f"T19 the {kind} kind: «git push -u origin {name}» allowed", "git push -u origin " + name, "allowed")
for name, number in (("feature/105-two-words", 105), ("bugfix/106-two-words", 106)):
    subprocess.run(["git", "-C", TEAM, "branch", name], check=True, capture_output=True)
    subprocess.run(["git", "-C", TEAM, "config", "branch.%s.kitTask" % name, str(number)], check=True, capture_output=True)
    team(f"T19b no kind the launcher names: «git push -u origin {name}» refused", "git push -u origin " + name, "refused")


def guard_pattern(name):
    """T18c: one of command_guard.py's module-level patterns, compiled from the tree's own text (the module runs as a hook when imported)."""
    import ast, re
    tree = ast.parse(open(GUARD, encoding="utf-8").read())
    node = next(n.value for n in tree.body if isinstance(n, ast.Assign) and any(getattr(t, "id", None) == name for t in n.targets))
    return eval(compile(ast.Expression(node), GUARD, "eval"), {"re": re})


# T18c: LEAD and CHANGE_FOLDER read the verb with its module as they read it bare, and the folder tracker follows it
LEAD_PATTERN, CHANGE_PATTERN = guard_pattern("LEAD"), guard_pattern("CHANGE_FOLDER")
lead_bad = [f"{p}{v}" for v in ("cd", "Set-Location", "pushd") for p in ("", QUALIFIED) if LEAD_PATTERN.sub("", f"{p}{v} x git status", count=1).strip() != "git status"]
change_bad = [f"{p}{v}" for v in ("cd", "chdir", "Set-Location", "pushd", "popd") for p in ("", QUALIFIED)
              if not (m := CHANGE_PATTERN.match(f"{p}{v} x")) or m.group(1).lower() != v.lower()]
if lead_bad or change_bad:
    print(f"FAIL T18c — LEAD missed {lead_bad}, CHANGE_FOLDER missed {change_bad}"); failed = 1
else:
    print("PASS T18c LEAD strips «<verb> x » before «git status», and CHANGE_FOLDER reads the bare verb, each bare and with its module")
top("T18c the folder tracker follows a qualified Set-Location -Path .. from docs: New-Item change-9 at the top refused",
    at(shell(f"{QUALIFIED}Set-Location -Path .. ; New-Item -ItemType Directory -Path change-9", "PowerShell"), DOCS), "refused")

# U1–U7: the hook's input is read as UTF-8 whatever the PC's code page, and anything that is not UTF-8 JSON is refused
def hook_mismatch(raw, expected, reason_has=None, reason_lacks=None):
    """None when the hook's answer to raw is expected and its deny reason holds every reason_has and lacks reason_lacks."""
    run = run_guard_as_hook(raw)
    got = read_answer(run)
    reason = json.loads(run.stdout).get("hookSpecificOutput", {}).get("permissionDecisionReason", "") if got == "refused" else ""
    wanted = () if reason_has is None else (reason_has,) if isinstance(reason_has, str) else tuple(reason_has)
    if got == expected and all(text in reason for text in wanted) and not (reason_lacks is not None and reason_lacks in reason):
        return None
    return f"expected {expected} holding {list(wanted)} and lacking {reason_lacks!r}, got {got}: {reason[:200]}"


def hook_case(name, raw, expected, reason_has=None, reason_lacks=None):
    global failed
    mismatch = hook_mismatch(raw, expected, reason_has, reason_lacks)
    if mismatch is None: print(f"PASS {name}")
    else: print(f"FAIL {name} — {mismatch}"); failed = 1


def utf8(call):
    return json.dumps(call, ensure_ascii=False).encode("utf-8")


UNREAD = "could not be read"
ARABIC_EDIT = {"hook_event_name": "PreToolUse", "tool_name": "Edit",
               "tool_input": {"file_path": "docs/x", "old_string": "a", "new_string": "فسح الحاجز"}}
hook_case("U1 an Arabic Edit read under a cp1252 standard input is allowed", utf8(ARABIC_EDIT), "allowed")
hook_case("U2 an Arabic grep read under a cp1252 standard input is allowed", utf8(shell('grep -n "فسح" docs/x.md')), "allowed")
# U3 names the main session's push rule, so KIT_ROLE is removed for it alone, as in team_answers: on a developer's PC the guard
# would judge the push by the developer's rule instead.
ROLE = os.environ.pop("KIT_ROLE", None)
try:
    hook_case("U3 a push to an Arabic branch is refused by the push rule, its name intact",
              utf8(shell('git push -u origin "فسح"')), "refused", ("every push is Haiku's", "فسح"), UNREAD)
finally:
    if ROLE is not None: os.environ["KIT_ROLE"] = ROLE
OPENING = b'"new_string": "'
hook_case("U4 one byte that is not UTF-8 inside valid JSON is refused as unread",
          utf8(ARABIC_EDIT).replace(OPENING, OPENING + b"\x81", 1), "refused", UNREAD)
hook_case("U5 an empty input is refused as unread", b"", "refused", UNREAD)
hook_case("U6 an input of blanks is refused as unread", b"  \n", "refused", UNREAD)
U7_MISMATCHES = [f"{form}: {mismatch}" for form, raw in (("UTF-16", json.dumps(ARABIC_EDIT, ensure_ascii=False).encode("utf-16")),
                                                         ("UTF-8 byte-order mark", b"\xef\xbb\xbf" + utf8(ARABIC_EDIT)))
                 if (mismatch := hook_mismatch(raw, "refused", UNREAD)) is not None]
if U7_MISMATCHES: print(f"FAIL U7 — {'; '.join(U7_MISMATCHES)}"); failed = 1
else: print("PASS U7 the Arabic Edit in UTF-16, and behind a UTF-8 byte-order mark, is refused as unread")

shutil.rmtree(SCRATCH, ignore_errors=True)
sys.exit(failed)
