"""factory doctor: is this PC ready for the cycle? One line per check — ok, warn or FAIL — with what was found and the fix.

Run it once on a new PC and again whenever something refuses. It never prints a token: the env file's keys are named, their
values are not. It reaches Azure without changing anything (the pinned project; each of the token's scopes, a write
proved by a request Azure cannot carry out; then the repository's branch policies) and runs the guard's own hook entry
point twice with an unbound event, so a hook that cannot start on this PC shows here and not in the middle of a session.

It also reads tools/dev-pc/dev-pc.manifest.json (the tools, the user settings that save tokens, the plugins that conflict) and
the skills: a personal copy in <home>/.claude/skills shadows the kit's, and every description loads at every session start.
--offline skips what needs the network (Azure, the Claude sign-in, the reviewer's ping).
"""
import glob
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

from . import envfile, launcher

OK, WARN, FAIL = "ok", "warn", "FAIL"
ENV_KEYS = ("AZDO_ORG", "AZDO_PROJECT", "AZDO_PAT")
MIN_PYTHON = (3, 12)
MIN_DOTNET = 10
MIN_NODE = 20


def _version(cmd, run):
    try:
        out = run(cmd, capture_output=True, text=True, timeout=60)
    except (OSError, subprocess.SubprocessError):
        return None
    m = re.search(r"(\d+)\.(\d+)(?:\.(\d+))?", (out.stdout or "") + (out.stderr or ""))
    return tuple(int(x or 0) for x in m.groups()) if m else None


def check_python():
    v = sys.version_info[:3]
    ok = v >= MIN_PYTHON
    return OK if ok else FAIL, "Python %s" % ".".join(map(str, v)), None if ok else "install Python %d.%d or later" % MIN_PYTHON


def check_tool(name, cmd, minimum_major, fix, run=subprocess.run, required=True):
    v = _version(cmd, run)
    if v is None:
        return FAIL if required else WARN, "%s not found" % name, fix
    if v[0] < minimum_major:
        return FAIL if required else WARN, "%s %s" % (name, ".".join(map(str, v))), fix
    return OK, "%s %s" % (name, ".".join(map(str, v))), None


def check_claude(run=subprocess.run, find=None, offline=False):
    try:
        path, v = (find or launcher.find_claude)()
    except launcher.LaunchRefused as e:
        return FAIL, str(e), "install the native Claude Code (irm https://claude.ai/install.ps1 | iex), or set %s" % launcher.CLAUDE_ENV
    if offline:
        return OK, "Claude Code %s at %s (sign-in not checked offline)" % (".".join(map(str, v)), path), None
    try:
        r = run([path, "auth", "status"], capture_output=True, text=True, timeout=60)
        out = r.stdout or "{}"
        signed_in = not getattr(r, "returncode", 0) and bool(json.loads(out[out.find("{"):] or "{}").get("loggedIn"))
    except (OSError, subprocess.SubprocessError, ValueError):
        signed_in = False
    found = "Claude Code %s at %s" % (".".join(map(str, v)), path)
    return (OK, found + ", signed in", None) if signed_in else (FAIL, found + ", not signed in", "run claude once and sign in")


def check_reviewer(run=subprocess.run, which=shutil.which, config=None, offline=False):
    """The second-family reviewer, the same steps as setup.ps1's «reviewer» item (review.reviewer_state): installed at the
    kit's pin, signed in, and answering OK at factory.json's model and effort; offline, no model is asked."""
    from . import review, selection
    if config is None:
        try:
            config = (selection.load_config(launcher.PROJECT_ROOT) or {}).get("reviewer") or {}
        except (OSError, ValueError, selection.ConfigError):
            config = {}
    ready, _, found, fix = review.reviewer_state(config, run=run, which=which, pinged=not offline)
    if ready and offline:
        found += " (not pinged offline)"
    return (OK, found, None) if ready else (FAIL, found, fix)


def check_env_file():
    """The file the Azure client itself reads: FACTORY_ENV, else the one its search finds beside the factory."""
    path = envfile.find()
    if not path:
        return FAIL, "FACTORY_ENV is not set", "set FACTORY_ENV to your token file (docs/dev-cycle.md §1)"
    if not os.path.exists(path):
        return FAIL, "FACTORY_ENV names a missing file", "create it with %s" % ", ".join(ENV_KEYS)
    where = "" if os.environ.get("FACTORY_ENV") else " (FACTORY_ENV is not set: found at %s)" % path
    keys = set()
    with open(path, encoding="utf-8") as f:
        for line in f:
            if "=" in line and not line.lstrip().startswith("#") and line.split("=", 1)[1].strip():
                keys.add(line.split("=", 1)[0].strip())
    missing = [k for k in ENV_KEYS if k not in keys]
    if missing:
        return FAIL, "the token file lacks %s" % ", ".join(missing), "add the missing keys (values are never printed)"
    return OK, "token file has %s%s" % (", ".join(ENV_KEYS), where), None


BLOCKED_WORDS = os.path.join(launcher.PLUGIN_ROOT, "tools", "guards", "blocked-words.txt")
WAITING = "waiting for the lead's project setup"
# The branches that hold the project's list for this clone: the one it pulls from, then origin's default.
PROJECT_REFS = ("@{upstream}", "origin/HEAD")


def prompt_guard():
    """The prompt guard's own module, so a list is read here exactly as the guard reads it."""
    import importlib.util
    spec = importlib.util.spec_from_file_location("factory_prompt_guard",
                                                  os.path.join(launcher.PLUGIN_ROOT, "tools", "hooks", "prompt_guard.py"))
    guard = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(guard)
    return guard


def _git_in(folder, *args):
    try:
        return subprocess.run(["git", "-c", "core.quotepath=off", *args], cwd=folder, capture_output=True, timeout=60)
    except (OSError, subprocess.SubprocessError):
        return None


def _is_tracked(path):
    """True when git tracks the list (the project's), False for a copy it does not track, None when git cannot tell."""
    folder = os.path.dirname(path)
    inside = _git_in(folder, "rev-parse", "--is-inside-work-tree")
    if inside is None or inside.returncode:
        return None
    r = _git_in(folder, "ls-files", "--error-unmatch", "--", os.path.basename(path))
    return None if r is None else r.returncode == 0


def _project_copy(path):
    """The project's list as the branch this clone pulls holds it (fetched, not yet pulled), or None when it has none."""
    for ref in PROJECT_REFS:
        r = _git_in(os.path.dirname(path), "show", "%s:./%s" % (ref, os.path.basename(path)))
        if r is not None and r.returncode == 0:
            return r.stdout.decode("utf-8-sig")
    return None


def _lines(numbers):
    return ("line " if len(numbers) == 1 else "lines ") + ", ".join(str(n) for n in numbers)


def blocked_words_line(path=None):
    """The blocked words on this PC, as (mark, text, fix): ✓ done, - information, ✗ a step. Words are counted, never printed.

    The list is the project's: the lead fills it in the project setup and commits it, so this PC gets it with the clone and
    each pull; it is never this PC's step, and its absence is only «waiting for the lead's project setup».

    An old local copy (one git does not track, from before the list was the project's) stands in the way of the pull that
    brings the project's list: git refuses to overwrite it. The rule, once that pull has fetched the project's list: each
    blocked word of the copy is read as the guard reads it (the guard's normal form: case, marks, letter forms, spaces); when
    every one is a blocked word of the project's list too, the copy is removed (nothing it blocks is lost), and git pull then
    brings the project's list. Otherwise the copy stays, and the developer sends the lead the words on the lines named, so the
    lead adds them in the project setup. Exceptions («!» lines) are the lead's, so they are not compared."""
    path = path or BLOCKED_WORDS
    if not os.path.exists(path):
        return "-", WAITING + ": until the project's list arrives with git pull, messages are not checked", None
    guard = prompt_guard()
    tracked = _is_tracked(path)
    try:
        with open(path, encoding="utf-8-sig") as f:
            mine = guard.parse_word_list(f.read())
    except (ValueError, OSError) as e:
        if tracked is False:
            return "✗", ("this PC's own copy of the list, which git does not track, cannot be read as the guard reads it "
                         "(%s): the prompt guard stops every message" % type(e).__name__), \
                "send the file to the lead, then delete .factory/tools/guards/blocked-words.txt and run git pull"
        return "✗", "the project's list cannot be used (%s): the prompt guard stops every message" % type(e).__name__, \
            "tell the lead: the list is fixed in the project setup, then git pull"
    if tracked is not False:
        if not mine.words:
            return "-", WAITING + ": the project's list holds no word yet, so messages are not checked", None
        return "✓", "from the project (%d)" % len(mine.words), None
    project = _project_copy(path)
    if project is None:
        return "-", ("%s; until then this PC's own copy, which git does not track, checks messages (%d word(s))" % (
            WAITING, len(mine.words))), None
    try:
        theirs = {w.key for w in guard.parse_word_list(project).words}
    except ValueError as e:
        return "✗", "the project's list cannot be used (%s): the prompt guard stops every message" % type(e).__name__, \
            "tell the lead: the list is fixed in the project setup, then git pull"
    extra = [w.line for w in mine.words if w.key not in theirs]
    if extra:
        return "✗", ("an old local copy of the list holds %d word(s) the project's list lacks (%s of "
                     ".factory/tools/guards/blocked-words.txt): git pull is refused while it is there" % (len(extra),
                                                                                                         _lines(extra))), \
            ("send those word(s) to the lead, never in a chat with Claude, so the lead adds them in the project setup; then "
             "delete the local copy and run git pull")
    os.remove(path)
    return "✓", ("an old local copy of the list was removed: each of its %d word(s) is in the project's list (%d); git pull "
                 "brings the project's" % (len(mine.words), len(theirs))), "run git pull"


def check_blocked_words(path=None):
    """blocked_words_line as doctor's verdict: a step (✗) FAILs, anything else is ok, or a warning while git pull is left."""
    mark, text, fix = blocked_words_line(path)
    return (FAIL if mark == "✗" else WARN if fix else OK), text, fix


def check_pcs():
    """Where lanes and sessions go: beside the clone, wherever the clone is; FACTORY_PCS only when someone set it."""
    from . import identity
    root = identity.work_root()
    if os.environ.get(identity.WORK_ENV, "").strip():
        if not os.path.isdir(root):
            return FAIL, "FACTORY_PCS names a missing folder: %s" % root, \
                "create that folder, or remove FACTORY_PCS so lanes go beside the clone"
        return OK, "lanes and sessions go to %s (FACTORY_PCS)" % root, None
    return OK, "lanes and sessions go to %s, beside the clone" % root, None


def check_azure(call=None):
    try:
        if call is None:
            from . import azdo
            call = azdo.call
            project = azdo.PROJECT
        else:
            project = "p"
        status, _ = call("GET", "projects/%s" % project, org_level=True)
    except Exception as e:                 # a refusal names no token: the client never puts one in its messages
        return FAIL, "Azure not reached (%s)" % str(e)[:80], "check the token's scopes and the org/project names"
    if status == 200:
        return OK, "Azure accepts the token for the pinned project", None
    from . import scopes
    said = scopes.refusal(status, "projects")
    return FAIL, "Azure answered HTTP %s for the pinned project" % status, said or \
        "a 203 or 302 is a refused token: make a new one with the scopes «factory scopes --list» names"


def check_scopes(call=None, project=None):
    """Each scope of the developer's list (tools/dev-pc/dev-pc.manifest.json «tokenScopes»), probed live: a missing one is
    a FAIL that names it, never a warning elsewhere. setup.ps1 shows the same lines (factory scopes)."""
    from . import scopes
    if call is None:
        from . import azdo
        call, project = azdo.call, azdo.PROJECT
    result = scopes.probe(call, project or "p")
    if result["token"]["mark"] != scopes.OK:
        return FAIL, "%s %s" % (scopes.NO, result["token"]["text"]), "then run factory scopes"
    if result["done"]:
        left = ["%s %s (optional, not granted)" % (scopes.SKIP, r["scope"]) for r in result["rows"] if r["mark"] != scopes.OK]
        return OK, "%s %s" % (scopes.OK, " · ".join([r["scope"] for r in result["rows"] if r["mark"] == scopes.OK] + left)), None
    bad = [r for r in result["rows"] if r["mark"] != scopes.OK]
    found = "; ".join("%s %s" % (scopes.NO, r["scope"]) for r in bad)
    if result["missing"]:
        fix = scopes.FIX % "», «".join(result["missing"])
    else:
        fix = " ".join(r["text"] for r in bad)[:240]
    return FAIL, found, fix


BRANCH_POLICIES = ("Required reviewers", "Work item linking", "Comment requirements", "Require a merge strategy")
POLICY_FIX = "the lead sets them in Azure Repos (FACTORY.md step 1 «Branches and policies»)"


def repo_from_remote(url):
    """The Azure repository's name from the origin remote, https (…/_git/<name>) or ssh (…:v3/<org>/<project>/<name>)."""
    tail = url.strip().rstrip("/")
    return tail.split("/_git/", 1)[1].split("/")[0] if "/_git/" in tail else tail.rsplit("/", 1)[-1]


def branch_policy_verdict(configs, repo_id, targets):
    """What the cycle needs from Azure's branch policies, read, never set. Main branches (release.targets): the lead's
    review, a linked item, resolved comments and a merge strategy. Integration branches (each prefix with a blocking
    policy): the same, with squash (factory merge completes a task's pull request with a squash) and basic merge (the lead's
    sync from main keeps main's commits as the branch's ancestors), never a rebase. No build, status or build service:
    nothing runs in a pipeline."""
    live = [c for c in configs if c.get("isEnabled") and c.get("isBlocking")]

    def mine(s):
        return s.get("repositoryId") in (None, repo_id)

    def scoped(ref, match):
        return [c for c in live for s in (c.get("settings") or {}).get("scope") or []
                if mine(s) and s.get("refName") == ref and s.get("matchKind", "Exact") == match]

    def lacks(on):
        have = {c["type"].get("displayName") for c in on}
        return [p for p in BRANCH_POLICIES if p not in have]

    fails, warns = [], []
    if not targets:
        warns.append("factory.json names no release.targets (the main branches)")
    for t in targets:
        on = scoped("refs/heads/" + t, "Exact")
        missing = lacks(on)
        if missing:
            warns.append("%s lacks %s" % (t, ", ".join(missing)))
        merge = [c["settings"] for c in on if c["type"].get("displayName") == "Require a merge strategy"]
        if merge and not all(m.get("allowNoFastForward") and not any(m.get(k) for k in ("allowSquash", "allowRebase",
                                                                                          "allowRebaseMerge")) for m in merge):
            warns.append("%s: the merge strategy is not «Basic merge (no fast-forward)» only: a squash into a main branch "
                         "leaves the sprint's commits outside it, and the next release conflicts" % t)
    prefixes = sorted({s["refName"] for c in live for s in (c.get("settings") or {}).get("scope") or []
                       if s.get("matchKind") == "Prefix" and mine(s) and s.get("refName")})
    if not prefixes:
        warns.append("no integration branch prefix has blocking policies")
    for p in prefixes:
        on = scoped(p, "Prefix")
        merge = [c["settings"] for c in on if c["type"].get("displayName") == "Require a merge strategy"]
        if merge and not all(m.get("allowSquash") for m in merge):
            fails.append("%s: the merge strategy refuses squash, and factory merge completes with a squash" % p)
        elif merge and not all(m.get("allowNoFastForward") for m in merge):
            warns.append("%s: the merge strategy allows no «Basic merge (no fast-forward)»: the lead's sync from main, "
                         "squashed, leaves main's commits outside the branch and the next sync conflicts" % p)
        if merge and any(m.get(k) for m in merge for k in ("allowRebase", "allowRebaseMerge")):
            warns.append("%s: the merge strategy allows a rebase" % p)
        missing = lacks(on)
        if missing:
            warns.append("%s lacks %s" % (p, ", ".join(missing)))
    if fails or warns:
        return FAIL if fails else WARN, "; ".join(fails + warns), POLICY_FIX
    return OK, "branch policies set on %s and %s" % (", ".join(targets), ", ".join(p[len("refs/heads/"):] for p in prefixes)), None


def check_branch_policies(call=None, repo=None, targets=None):
    """Reads the repository's policies through the Azure client (GET only) and judges them with branch_policy_verdict."""
    if call is None:
        from . import azdo
        call = azdo.call
    if repo is None:
        url = subprocess.run(["git", "remote", "get-url", "origin"], cwd=launcher.PROJECT_ROOT, capture_output=True,
                             text=True).stdout
        if not url.strip():
            return WARN, "no origin remote: branch policies not read", None
        repo = repo_from_remote(url)
    if targets is None:
        from . import selection
        try:
            targets = (selection.load_config(launcher.PROJECT_ROOT).get("release") or {}).get("targets") or []
        except (OSError, ValueError) as e:
            return WARN, "factory.json not read (%s): branch policies not judged" % str(e)[:80], None
    status, body = call("GET", "git/repositories/%s" % repo)
    if status != 200:
        return WARN, "Azure answered HTTP %s for the repository %s: branch policies not read" % (status, repo), \
            "the token needs Code (Read)"
    status, configs = call("GET", "policy/configurations")
    if status != 200:
        return WARN, "Azure answered HTTP %s for the branch policies" % status, "the token needs Code (Read)"
    return branch_policy_verdict(configs.get("value") or [], body.get("id"), targets)


def check_git_config(run=subprocess.run):
    """The values git itself uses: system, global and this repository's settings together."""
    def get(key):
        try:
            return (run(["git", "config", "--get", key], capture_output=True, text=True, timeout=30).stdout or "").strip()
        except (OSError, subprocess.SubprocessError):
            return ""
    problems, fixes = [], []
    if not get("credential.helper"):
        problems.append("no credential helper (pushes will ask for a password)")
        fixes.append("git config --global credential.helper manager")
    if os.name == "nt" and get("core.longpaths").lower() != "true":
        problems.append("core.longpaths is off (deep worktree paths fail on Windows)")
        fixes.append("git config --global core.longpaths true")
    if problems:
        return WARN, "; ".join(problems), "; ".join(fixes)
    return OK, "git credential helper and long paths set", None


def check_hooks(run=subprocess.run):
    """Renders the hook settings and runs the guard's entry point as Claude Code would, unbound: a write must be refused and
    a prompt carrying a token-shaped string blocked."""
    try:
        launcher.render_settings(os.path.join(tempfile.mkdtemp(prefix="factory-doctor-"), "settings.json"))
    except launcher.LaunchRefused as e:
        return FAIL, "hook settings refused: %s" % e, "reinstall the factory at its released commit"
    run_py = os.path.join(launcher.PLUGIN_ROOT, "tools", "hooks", "run.py")
    env = {k: v for k, v in os.environ.items() if k != "FACTORY_BINDING"}

    def hook(event, payload):
        r = run([sys.executable, run_py, event], input=json.dumps(payload).encode(), env=env, capture_output=True, timeout=60)
        out = (r.stdout or b"").decode("utf-8", "replace").strip()
        return r.returncode, json.loads(out) if out.startswith("{") else None

    code, out = hook("PreToolUse", {"tool_name": "Write", "tool_input": {"file_path": os.path.join(os.getcwd(), "x.txt")}})
    denied = code == 0 and (out or {}).get("hookSpecificOutput", {}).get("permissionDecision") == "deny"
    code2, out2 = hook("UserPromptSubmit", {"prompt": "token ghp_" + "a1B2c3D4e5F6g7H8i9J0k1L2m3N4o5P6q7R8", "cwd": os.getcwd()})
    blocked = code2 == 0 and (out2 or {}).get("decision") == "block"
    if denied and blocked:
        return OK, "the guard runs here: an unbound write is refused, a token in a prompt is blocked", None
    return FAIL, "the guard did not answer as expected (write denied: %s, token blocked: %s)" % (denied, blocked), \
        "run the factory's tests on this PC: cd tests && python -m unittest discover -s ."


MANIFEST = os.path.join(launcher.PLUGIN_ROOT, "tools", "dev-pc", "dev-pc.manifest.json")


def _manifest(path=None):
    with open(path or MANIFEST, encoding="utf-8") as f:
        return json.load(f)


def _home():
    return os.path.join(os.path.expanduser("~"), ".claude")


def check_manifest_tools(manifest=None, which=shutil.which, run=subprocess.run):
    """Each tool, .NET tool and npm global of the manifest: a required one missing fails, an optional one warns."""
    m = manifest or _manifest()
    missing_req, missing_opt = [], []
    for t in m.get("tools", []):
        if not which(t["cmd"]):
            (missing_req if t.get("required") else missing_opt).append("%s (winget install -e --id %s)" % (t["cmd"], t["winget"]))

    def listed(cmd):
        try:
            r = run(cmd, capture_output=True, text=True, timeout=120)
            return (r.stdout or "").lower()
        except (OSError, subprocess.SubprocessError):
            return ""
    if m.get("dotnetTools"):
        have = listed(["dotnet", "tool", "list", "-g"])
        for t in m["dotnetTools"]:
            if t["id"].lower() not in have:
                (missing_req if t.get("required") else missing_opt).append("%s (dotnet tool install -g %s)" % (t["id"], t["id"]))
    if [t for t in m.get("npmGlobals", []) if not t.get("reviewer")]:
        have = listed(["npm.cmd" if os.name == "nt" else "npm", "ls", "-g", "--depth=0"])
        for t in m["npmGlobals"]:
            if t.get("reviewer"):            # its own check, «reviewer»: the pinned version, the sign-in, the ping
                continue
            if t["id"].lower() not in have:
                (missing_req if t.get("required") else missing_opt).append("%s (npm install -g %s)" % (t["id"], t["id"]))
    if missing_req:
        return FAIL, "missing: %s" % "; ".join(missing_req), "install each, then run factory doctor again"
    if missing_opt:
        return WARN, "optional, missing: %s" % "; ".join(missing_opt), "install the ones this PC's work needs"
    return OK, "every tool of the manifest is here", None


def _dotted(obj, key):
    for part in key.split("."):
        if not isinstance(obj, dict) or part not in obj:
            return None
        obj = obj[part]
    return obj


def check_user_settings(manifest=None, home=None):
    """The token-saving keys of <home>/.claude/settings.json; nothing else of the file is read out."""
    m = manifest or _manifest()
    path = os.path.join(home or _home(), "settings.json")
    try:
        with open(path, encoding="utf-8") as f:
            settings = json.load(f)
    except OSError:
        return WARN, "no <home>/.claude/settings.json", "open Claude Code once, then add the keys the manifest names"
    except ValueError:
        return FAIL, "<home>/.claude/settings.json is not valid JSON", "fix it by hand or in the Claude app"
    wrong = []
    for k in m.get("userSettings", []):
        found = _dotted(settings, k["key"])
        if str(found) != str(k["value"]):
            wrong.append("%s=%s (is %s)" % (k["key"], k["value"], "unset" if found is None else found))
    if wrong:
        return WARN, "token-saving settings differ: %s" % "; ".join(wrong), "set them in <home>/.claude/settings.json"
    return OK, "the token-saving settings are set", None


def _kit_skills(kit=None):
    return sorted(os.path.basename(os.path.dirname(p)) for p in
                  glob.glob(os.path.join(kit or launcher.PROJECT_ROOT, ".claude", "skills", "*", "SKILL.md")))


def check_shadowed_skills(home=None, kit=None):
    """A skill of the same name in <home>/.claude/skills wins over the kit's copy, so a fix to the kit never reaches it."""
    personal = os.path.join(home or _home(), "skills")
    shadowed = [s for s in _kit_skills(kit) if os.path.isdir(os.path.join(personal, s))]
    if shadowed:
        return FAIL, "a personal copy shadows %s" % ", ".join(shadowed), "delete those folders from <home>/.claude/skills"
    return OK, "no personal copy shadows the kit's skills", None


def check_plugin_conflicts(manifest=None, home=None, kit=None):
    m = manifest or _manifest()
    kit = kit or launcher.PROJECT_ROOT
    files = [os.path.join(home or _home(), "settings.json"), os.path.join(kit, ".claude", "settings.json"),
             os.path.join(kit, ".claude", "settings.local.json")]
    on = []
    for f in files:
        try:
            with open(f, encoding="utf-8") as h:
                plugins = json.load(h).get("enabledPlugins") or {}
        except (OSError, ValueError):
            continue
        on += [n for n, v in plugins.items() if v is True and n.split("@")[0] in m.get("conflictingPlugins", [])]
    if on:
        return WARN, "enabled beside project-lsp: %s" % ", ".join(sorted(set(on))), "turn them off: one server answers per extension"
    return OK, "no language-server plugin competes with project-lsp", None


def check_skill_descriptions(manifest=None, kit=None):
    """Every skill's description loads at every session and sub-agent start: its size is a cost paid each time."""
    m = manifest or _manifest()
    total = 0
    for name in _kit_skills(kit):
        with open(os.path.join(kit or launcher.PROJECT_ROOT, ".claude", "skills", name, "SKILL.md"), encoding="utf-8") as f:
            head = f.read().replace("\r\n", "\n")
        fm = re.match(r"^---\n(.*?)\n---\n", head, re.S)
        total += len(fm.group(1)) if fm else 0
    tokens = total // 4
    budget = m.get("skillDescriptionTokenBudget", 6000)
    if tokens > budget:
        return WARN, "skill descriptions ≈ %d tokens at every start (budget %d)" % (tokens, budget), \
            "shorten the longest descriptions, or archive the skills the work no longer uses"
    return OK, "skill descriptions ≈ %d tokens at every start" % tokens, None


TEAM_FIX = "the lead adds you to the team: Project settings → Teams → %s → Members"


def check_team(others_failed, call=None, boards=None, pc=None, kit=None, project=None, root=None, today=None):
    """Is this user on the roster, and is this PC's line in the team's PC registry current (the same kit commit)? A missing
    or stale line is written here when no other check FAILs. Never FAIL: the team is what others read, not what this PC
    needs to work."""
    import datetime
    from . import boards as B
    from . import identity
    from . import team as T
    try:
        pc = pc if pc is not None else identity.this_pc()
        old = identity.old_pcs(pc)
        if call is None:
            from . import azdo
            call, project = azdo.call, azdo.PROJECT
        team = T.configured_team(root)
        me = T.whoami(call, project)
        try:
            roster = T.read_roster(call, project, team)
            on, why = T.on_roster(me, roster), None
        except T.Unread as e:
            on, why = False, "the roster not read (%s)" % e
        boards = boards or B.open_boards()
        item = T.registry(boards, create=False)
        mine = T.mine(T.parse_lines(item["fields"].get("System.Description")) if item else [], pc, me["name"], old)
        kit = kit or T.kit_commit()
        if not kit:
            return WARN, "the kit's commit not read (git log on .factory): the registry is not written", \
                "run factory doctor inside the clone, with Git on PATH"
        team_name = team or "the team"
        roster_text = why or ("on %s's roster" % team_name if on else "not on %s's roster" % team_name)
        roster_fix = None if on else ("as the line says, then run factory doctor again" if why else TEAM_FIX % team_name)
        if mine and mine[0]["line"] == T.line_text(mine[0]["pc"], mine[0]["name"], mine[0]["date"], kit) and \
                mine[0]["pc"].casefold() == pc.casefold():                # the new order, this PC's name, this kit
            return (OK if on else WARN), "%s; %s — %s: the line is current (kit %s)" % (roster_text, me["name"], pc, kit), \
                roster_fix
        was = "stale (kit %s, now %s)" % (mine[0]["kit"], kit) if mine else "missing"
        if others_failed:
            return WARN, "%s; %s — %s: the line in «%s» is %s: not written while a check above FAILs" % (
                roster_text, me["name"], pc, T.REGISTRY_TITLE, was), "fix the FAIL lines, then run factory doctor again"
        T.record(boards, pc, me["name"], today or datetime.date.today().isoformat(), kit, old_pcs=old)
        return WARN, "%s; %s — %s: the line in «%s» was %s: written now" % (roster_text, me["name"], pc, T.REGISTRY_TITLE,
                                                                          was), roster_fix
    except Exception as e:                  # the team is never a FAIL: Azure unread is a warning here
        return WARN, "the team not read (%s)" % str(e)[:400], "run factory doctor again once Azure answers"


def run_all(run=subprocess.run, offline=False):
    checks = [
        ("python", check_python),
        ("git", lambda: check_tool("git", ["git", "--version"], 2, "install Git for Windows (it brings Git Bash)", run)),
        ("dotnet", lambda: check_tool(".NET SDK", ["dotnet", "--version"], MIN_DOTNET, "install the .NET %d SDK" % MIN_DOTNET, run)),
        ("node", lambda: check_tool("Node", ["node", "--version"], MIN_NODE, "install Node %d LTS or later" % MIN_NODE, run)),
        ("claude", (lambda: check_claude(run, offline=True)) if offline else (lambda: check_claude(run))),
        ("reviewer", lambda: check_reviewer(run, offline=offline)),
        ("work folder", check_pcs),
        ("token file", check_env_file),
        ("blocked words", check_blocked_words),
        ("git config", lambda: check_git_config(run)),
        ("guard", lambda: check_hooks(run)),
        ("pc tools", lambda: check_manifest_tools(run=run)),
        ("settings", check_user_settings),
        ("skills", check_shadowed_skills),
        ("plugins", check_plugin_conflicts),
        ("skill cost", check_skill_descriptions),
    ]
    if not offline:
        checks.insert(8, ("azure", check_azure))
        checks.insert(9, ("token scopes", check_scopes))
        checks.insert(10, ("branch policies", check_branch_policies))
        # last, so it knows whether any other check FAILed: only a PC with none writes its registry line
        checks.append(("team", lambda: check_team(any(r["status"] == FAIL for r in rows))))
    rows = []
    for name, fn in checks:
        try:
            status, found, fix = fn()
        except Exception as e:
            status, found, fix = FAIL, "the check itself failed: %s" % str(e)[:100], "report this line to the lead"
        rows.append({"check": name, "status": status, "found": found, "fix": fix})
    return rows


def main(offline=False, blocked_words=False):
    if blocked_words:                    # setup.ps1's blocked-words line: one JSON row, ASCII whatever the console's code page
        mark, text, fix = blocked_words_line()
        print(json.dumps({"mark": mark, "text": text, "fix": fix}))
        return 0
    rows = run_all(offline=offline)
    for r in rows:
        print("%-5s %-12s %s%s" % (r["status"], r["check"], r["found"], ("  →  " + r["fix"]) if r["fix"] else ""))
    failed = [r for r in rows if r["status"] == FAIL]
    print("%d checks, %d failed, %d warnings" % (len(rows), len(failed), sum(r["status"] == WARN for r in rows)))
    return 1 if failed else 0
