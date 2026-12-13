"""The trusted launcher: binds a claimed item to its worktree, and the person's push with its frozen publication record.

launch: reads the claim record and the item fresh from Boards, refuses unless this PC holds the claim at that generation,
makes the item's worktree on its own branch and writes the binding outside the worktree. It starts no process: the task runs in
the developer's own session (item 31), and the guard judges every write in the worktree by this binding. stop: marks the binding
revoked, so nothing more is written in its worktree. push: the person's command; it confirms the claim, refuses evidence made on
another tree, freezes the publication record and pushes the branch.
"""
import hashlib
import json
import os
import shutil
import re
import subprocess
import sys

from . import RELEASE
from . import binding as BND
from . import boards as B
from . import claims, gitutil, verify

PLUGIN_ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
FACTORY_ROOT = PLUGIN_ROOT  # the kit: <product>/.factory
PROJECT_ROOT = os.path.dirname(PLUGIN_ROOT)  # the product's root, which holds .claude/ (agents, skills, settings)
REQUIRED_HOOKS = {"SessionStart", "UserPromptSubmit", "PreToolUse", "PreSkillShellCommand", "PostToolUse", "Stop", "SubagentStop"}
FAIL_CLOSED = {"PreToolUse", "PreSkillShellCommand", "UserPromptSubmit"}
# The oldest Claude Code the guard trusts: onFailure needs 2.1.295, the PreSkillShellCommand event 2.1.332 (an older one
# runs a skill's injected commands without asking any hook).
MIN_CLAUDE = (2, 1, 332)
CLAUDE_ENV = "FACTORY_CLAUDE"


class LaunchRefused(Exception):
    pass


def pc_dir(pcs_root, pc):
    """This PC's files under the work folder (identity.work_root): <work>/<pc>/.factory; its worktrees are <work>/<pc>/wt."""
    return os.path.join(pcs_root, pc, ".factory")


DESIGN_PROFILES = {"solution-architect"}

def find_claude(which=shutil.which, run=subprocess.run, explicit=None):
    """The Claude Code binary to start: `explicit` when the caller names one, else FACTORY_CLAUDE when set, else the first claude
    on PATH; refused when it is missing, exits non-zero, prints no version, or is older than MIN_CLAUDE. Returns (path, version).
    Every real launch passes through here, a named binary included."""
    named = explicit or os.environ.get(CLAUDE_ENV)
    path = (which(named) or named) if named else which("claude")
    if not path or (named and not os.path.exists(path)):
        raise LaunchRefused("no claude command found: install Claude Code (or set %s to its path) and sign in" % CLAUDE_ENV)
    try:
        r = run([path, "--version"], capture_output=True, text=True, timeout=60)
    except (OSError, subprocess.SubprocessError) as e:
        raise LaunchRefused("%s does not run (%s): repair the install or set %s" % (path, str(e)[:80], CLAUDE_ENV))
    out = r.stdout or ""
    if getattr(r, "returncode", 0):
        said = ((getattr(r, "stderr", "") or out).strip().splitlines() or [""])[0][:300]
        raise LaunchRefused("%s --version exited %s%s: repair the install or set %s"
                            % (path, r.returncode, " (%s)" % said if said else "", CLAUDE_ENV))
    m = re.search(r"(\d+)\.(\d+)\.(\d+)", out)
    if not m:
        raise LaunchRefused("%s printed no version (%r): repair the install or set %s" % (path, out.strip()[:80], CLAUDE_ENV))
    version = tuple(int(x) for x in m.groups())
    if version < MIN_CLAUDE:
        raise LaunchRefused("Claude Code %s is older than %s, the oldest the guard trusts: run claude update"
                            % (".".join(map(str, version)), ".".join(map(str, MIN_CLAUDE))))
    return path, version


def slug(title):
    """Two to five plain words: the developer's push rule reads a task branch as <kind>/<id>-<word>(-<word>){1,4}."""
    words = re.findall(r"[a-z0-9]+", title.lower())[:5] or ["work"]
    return "-".join(words if len(words) > 1 else words + ["task"])


RESERVED = {"con", "prn", "aux", "nul"} | {"com%d" % i for i in range(1, 10)} | {"lpt%d" % i for i in range(1, 10)}


def check_folder_name(name, what="name"):
    """A PC or folder name is one plain folder name on every system: no separator, no trailing dot or space, no reserved name."""
    s = str(name or "")
    if (not s or s in (".", "..") or s != s.rstrip(". ") or re.search(r'[<>:"/\\|?*\x00-\x1f]', s)
            or s.split(".")[0].lower() in RESERVED):
        raise LaunchRefused("the %s %r is not one plain folder name (no separator, no trailing dot or space, no reserved name)"
                            % (what, s))
    return s


# «Project values: Task branch pattern»: <kind>/<id>-<short-name>, the kind from the item's type; factory.json
# branches.kinds renames a kind. A design session works on docs/<id>-<short-name>.
BRANCH_KINDS = {"Task": "task", "Bug": "bug", "User Story": "story", "Enhancement": "enhancement"}
SPRINT_NUMBER = re.compile(r"(\d+)\s*$")


def _config(repo):
    """The product's factory.json at the clone's root; none is an empty one (the defaults), an unreadable one refuses."""
    from . import selection
    if not os.path.exists(os.path.join(repo, "factory.json")):
        return {}
    try:
        return selection.load_config(repo)
    except (OSError, ValueError) as e:
        raise LaunchRefused("factory.json: %s" % e)


def task_base(repo, profile, boards, base=None):
    """origin/<branch> a task starts from and its PR merges into. By default the integration branch factory.json names
    (branches.integration; "{sprint}" is the number ending the current iteration's name: «Sprint 07» → sprint/07). A main
    branch (release.targets) is never a task's: it takes only the lead's release pull requests."""
    config = _config(repo)
    if base is None:
        pattern = (config.get("branches") or {}).get("integration")
        if not pattern:
            raise LaunchRefused("factory.json names no branches.integration, the branch tasks merge into (for example "
                                "\"sprint/{sprint}\"): FACTORY.md step 6")
        if "{sprint}" in pattern:
            current = boards.current_iteration()
            number = SPRINT_NUMBER.search(str(current or "").rsplit("\\", 1)[-1])
            if not number:
                raise LaunchRefused("the current sprint %r ends in no number, and branches.integration is %r: the lead names the "
                                    "iteration «Sprint NN»" % (current, pattern))
            pattern = pattern.replace("{sprint}", number.group(1))
        base = "origin/" + pattern.split("refs/heads/", 1)[-1]
    if not base.startswith("origin/") or len(base) <= len("origin/"):
        raise LaunchRefused("the base %r is not a remote branch origin/<branch>: the PR's target is taken from it" % base)
    if profile not in DESIGN_PROFILES and base[len("origin/"):] in ((config.get("release") or {}).get("targets") or []):
        raise LaunchRefused("%s is a main branch (release.targets): it takes only the lead's release pull requests; a task "
                            "starts from and merges into the integration branch" % base[len("origin/"):])
    return base


def branch_name(repo, profile, item_type, item_id, title):
    if profile in DESIGN_PROFILES:
        kind = "docs"
    else:
        kind = dict(BRANCH_KINDS, **((_config(repo).get("branches") or {}).get("kinds") or {})).get(item_type)
        if not kind:
            raise LaunchRefused("no branch kind for the item type %r: add it to factory.json branches.kinds" % item_type)
    return "%s/%d-%s" % (kind, int(item_id), slug(title))


def other_branches(repo, item_id, branch):
    """Every local or origin branch of this item, of any kind, that is not `branch`: one branch per work item."""
    refs = gitutil.git(["for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes/origin"], repo).split()
    pat = re.compile(r"^refs/(?:heads|remotes/origin)/[A-Za-z][\w.-]*/%d-" % int(item_id))
    return sorted({r.split("/", 2)[-1].split("/", 1)[-1] if r.startswith("refs/remotes/") else r[len("refs/heads/"):]
                   for r in refs if pat.match(r)} - {branch})


def reserve_branch(repo, branch, commit, remote="origin"):
    """The new task branch is pushed at once, empty (its launch commit), after the remote shows the name free; a name already
    taken by another commit is never reused. Verified: the remote tip equals the commit."""
    found = gitutil.git(["ls-remote", remote, "refs/heads/" + branch], repo).split()
    if found and found[0] != commit:
        raise LaunchRefused("the branch name %s is taken on %s (at %s): a taken name is never reused" % (branch, remote, found[0][:12]))
    if not found:
        gitutil.git(["push", remote, "%s:refs/heads/%s" % (commit, branch)], repo)
        found = gitutil.git(["ls-remote", remote, "refs/heads/" + branch], repo).split()
        if not found or found[0] != commit:
            raise LaunchRefused("the new branch %s did not reach %s at %s" % (branch, remote, commit[:12]))


def _runs_handler(h, ev):
    """This hook entry runs the factory's own handler for `ev`: a command (exec form) whose program is a Python interpreter and
    whose arguments are hooks/run.py and the event's name."""
    args = h.get("args")
    prog = os.path.basename(str(h.get("command", ""))).lower()
    return (h.get("type") == "command" and isinstance(args, list) and len(args) >= 2
            and re.match(r"^(python[0-9.]*|py)(\.exe)?$", prog) is not None
            and str(args[0]).replace("\\", "/").endswith("hooks/run.py") and args[1] == ev)


def check_settings(settings):
    """Problems with the hook settings: a missing hook, a fail-open gate, or a gate without a timeout."""
    hooks = settings.get("hooks", {})
    problems = ["the %s hook is missing" % h for h in sorted(REQUIRED_HOOKS - set(hooks))]
    for ev in FAIL_CLOSED & set(hooks):
        for group in hooks[ev]:
            for h in group.get("hooks", []):
                if h.get("onFailure") != "block":
                    problems.append("the %s hook does not fail closed (onFailure: block)" % ev)
                if not h.get("timeout"):
                    problems.append("the %s hook has no timeout" % ev)
    for ev, groups in hooks.items():
        for group in groups:
            for h in group.get("hooks", []):
                if h.get("type") == "command" and not isinstance(h.get("args"), list):
                    problems.append("the %s hook runs through a shell: give it args (exec form)" % ev)
    if "PreToolUse" in hooks and not any(g.get("matcher") == "*" and any(_runs_handler(h, "PreToolUse") for h in g.get("hooks", []))
                                         for g in hooks["PreToolUse"]):
        problems.append("the PreToolUse hook does not run the factory's handler for every tool (matcher *)")
    for ev in sorted(REQUIRED_HOOKS & set(hooks)):
        if not any(_runs_handler(h, ev) for g in hooks[ev] for h in g.get("hooks", [])):
            problems.append("the %s hook does not run the factory's handler (hooks/run.py %s)" % (ev, ev))
        if ev in FAIL_CLOSED and any(h.get("async") for g in hooks[ev] for h in g.get("hooks", [])):
            problems.append("the %s hook is async: a gate must answer before the call runs" % ev)
    return problems


def render_settings(path_out, hooks_file=None):
    hooks_file = hooks_file or os.path.join(PLUGIN_ROOT, "tools", "hooks", "kit-hooks.json")
    with open(hooks_file, encoding="utf-8") as f:
        text = f.read().replace("${CLAUDE_PLUGIN_ROOT}", PLUGIN_ROOT.replace("\\", "/"))
    settings = json.loads(text)
    for groups in settings.get("hooks", {}).values():
        for group in groups:
            for h in group.get("hooks", []):
                if h.get("command") == "python":
                    h["command"] = sys.executable      # the interpreter running the factory, not whatever PATH finds first
    problems = check_settings(settings)
    if problems:
        raise LaunchRefused("; ".join(problems))
    settings["disableAllHooks"] = False
    with open(path_out, "w", encoding="utf-8") as f:
        json.dump(settings, f, indent=1)
    return settings


def repo_name(repo):
    """The repository's name on the server: the last part of origin's URL."""
    url = gitutil.git(["remote", "get-url", "origin"], repo).strip().rstrip("/\\")
    name = re.split(r"[/\\]", url)[-1]
    return name[:-4] if name.endswith(".git") else name


def launch(item_id, pc, profile, pcs_root, repo, boards_spec, base=None, feature="F", identifiers=(), base_commit=None,
           stage_models=None, cls=None, reserve=True):
    """Prepares the claimed item's worktree and binding; starts nothing (item 31: the developer's own session does the work)."""
    from .policy import PROFILES
    if profile not in PROFILES or profile == "unbound":
        raise LaunchRefused("unknown profile %s" % profile)
    check_folder_name(pc, "PC name")
    rec_path = os.path.join(pc_dir(pcs_root, pc), "claims", "%d.json" % int(item_id))
    if not os.path.exists(rec_path):
        raise LaunchRefused("this PC holds no claim record for item %s: run factory claim first" % item_id)
    with open(rec_path, encoding="utf-8") as f:
        rec = json.load(f)
    boards = B.open_boards(boards_spec)
    held = rec.get("claim") or rec["pc"]                 # a record from before the person was recorded holds the bare PC
    lost = claims.confirm(boards, {"item": int(item_id), "pc": pc, "claim": held, "generation": rec["generation"]})
    if lost:
        raise LaunchRefused(lost)
    item = boards.get(item_id)
    title = item["fields"].get("System.Title", "work")
    item_paths = [p.strip() for p in str(item["fields"].get(B.FIELD_PATHS) or "").splitlines() if p.strip()]
    if profile == "coder" and not item_paths:
        raise LaunchRefused("item %s lists no paths: the coder would have nowhere to write" % item_id)
    base = task_base(repo, profile, boards, base)
    branch = branch_name(repo, profile, item["fields"].get("System.WorkItemType"), item_id, title)
    wt = os.path.join(pcs_root, pc, "wt", str(int(item_id)))
    if not os.path.exists(wt):
        others = other_branches(repo, item_id, branch)
        if others:
            raise LaunchRefused("item %s already has the branch %s: one branch per work item" % (item_id, ", ".join(others)))
        base_sha = base_commit or gitutil.git(["rev-parse", base], repo).strip()
        if reserve:
            reserve_branch(repo, branch, base_sha)
        with gitutil.repo_lock(repo, "worktree"):        # parallel `worktree add` runs corrupted a pack («Repository hygiene»)
            gitutil.git(["worktree", "add", "-B", branch, wt, base_sha], repo)   # start() passes the commit it pinned
        # The developer's push rule reads the branch's work item from this record (tools/hooks/command_guard.py).
        gitutil.git(["config", "branch.%s.kitTask" % branch, str(int(item_id))], repo)
    else:                       # a repeat start keeps the worktree: its base is the newest target commit it already contains
        here = gitutil.git(["rev-parse", "--show-toplevel"], wt, check=False)
        if not here or os.path.normcase(os.path.abspath(here)) != os.path.normcase(os.path.abspath(wt)) or \
                gitutil.git(["symbolic-ref", "--short", "-q", "HEAD"], wt, check=False) != branch:
            raise LaunchRefused("incomplete worktree at %s (not a worktree of %s): remove it with `git worktree remove`, then "
                                "start again" % (wt, branch))
        base_sha = gitutil.git(["merge-base", "HEAD", base_commit or base], wt)
    state = os.path.join(pc_dir(pcs_root, pc), "sessions", "%d-g%d" % (int(item_id), rec["generation"]))
    os.makedirs(state, exist_ok=True)
    b = {"item": int(item_id), "generation": rec["generation"], "pc": pc, "claim": held, "profile": profile,
         "class": cls or PROFILES[profile]["cls"], "worktree": os.path.abspath(wt), "paths": item_paths, "state_dir": state,
         "boards": boards_spec, "feature": feature, "branch": branch, "base_sha": base_sha,
         "factory_release": RELEASE, "identifiers": list(identifiers), "stage_models": stage_models or {},
         "run_id": "g%d" % rec["generation"],
         "target": "refs/heads/" + base[len("origin/"):], "repo_name": repo_name(repo), "repo": os.path.abspath(repo),
         "spec": "specs/%s/tasks/%d/SPEC.md" % (feature, int(item_id)), "code_gate": profile == "coder",
         # the tag `small` (a label, a wording, a mechanical move): the argue, the hunt and the refute are skipped
         "small": "small" in [x.strip().lower() for x in str(item["fields"].get("System.Tags") or "").split(";")]}
    bpath = os.path.join(pc_dir(pcs_root, pc), "bindings", "%d.json" % int(item_id))
    BND.save(b, bpath)
    return {"binding": bpath, "worktree": os.path.abspath(wt), "branch": branch, "base": base_sha}


def stop(binding_path, reason="stopped by the launcher"):
    """Marks the task's binding revoked: from then on the guard refuses every write in its worktree. Returns the reason recorded."""
    b = BND.load(binding_path)
    BND.revoke(b, reason)
    return BND.revoked(b)


def watch_once(binding_path):
    """One look: when the claim no longer holds, revoke the binding. Returns the reason, or None."""
    b = BND.load(binding_path)
    if BND.revoked(b):
        return BND.revoked(b)
    lost = claims.confirm(B.open_boards(b["boards"]), b)
    if lost:
        stop(binding_path, lost)
    return lost


def publication_record(binding_path):
    """Frozen at the push: the claim generation, the evidence's and the report's digests, the tree and the target."""
    b = BND.load(binding_path)
    wt = b["worktree"]
    if BND.revoked(b):
        raise LaunchRefused("the session was revoked: %s" % BND.revoked(b))
    lost = claims.confirm(B.open_boards(b["boards"]), b)
    if lost:
        raise LaunchRefused(lost)
    ev_path = os.path.join(wt, ".verify", "evidence.json")
    if not os.path.exists(ev_path):
        raise LaunchRefused("no evidence: run factory verify")
    with open(ev_path, encoding="utf-8") as f:
        ev = json.load(f)
    tree = gitutil.tree_hash(wt)
    if ev.get("tree") != tree:
        raise LaunchRefused("the evidence was made on tree %s, the files are %s: verify again" % (ev.get("tree", "?")[:12], tree[:12]))
    if not ev.get("ok"):
        raise LaunchRefused("the evidence is not green")
    report_path = os.path.join(wt, ".verify", "report.md")
    if not os.path.exists(report_path):
        raise LaunchRefused("no report at .verify/report.md: the record freezes it")
    with open(report_path, "rb") as f:
        report_digest = hashlib.sha256(f.read()).hexdigest()
    if gitutil.git(["status", "--porcelain", "--untracked-files=normal"], wt).strip():
        raise LaunchRefused("uncommitted changes: commit them, then verify")
    base = ev.get("base") or b["base_sha"]          # the base the evidence was made against, not the launch-time one
    if not isinstance(base, str) or not re.match(r"^[0-9a-f]{40}$", base):
        raise LaunchRefused("the evidence names no commit id as its base (%r): verify again" % str(base)[:40])
    # The scope is never narrowed by the evidence: its base must descend from the launch commit, be on the target as last
    # fetched, and be in the task branch; an older base only widens the diff.
    target = "refs/remotes/origin/" + b["target"].split("refs/heads/", 1)[-1]
    def _anc(a, d):
        return subprocess.run(["git", "-C", wt, "merge-base", "--is-ancestor", a, d], capture_output=True).returncode == 0
    if not (_anc(b["base_sha"], base) and _anc(base, "HEAD") and _anc(base, target)):
        raise LaunchRefused("the evidence's base %s is not a commit of %s that this branch contains: verify again"
                            % (str(base)[:12], target))
    from .policy import PROTECTED
    from .selection import scope
    outside, prot = scope(gitutil.changed_files(wt, base), b.get("paths") or [], PROTECTED)
    if outside or prot:                             # the parser can miss a write; the diff cannot
        raise LaunchRefused("the change leaves the item's paths (%s): nothing is published"
                            % ", ".join((outside + prot)[:5]))
    from . import merge
    unrecorded = merge.check_merges(wt, base)
    if unrecorded:
        raise LaunchRefused("a merge in the branch is not recorded: %s" % "; ".join(unrecorded[:3]))
    rec = {"artifact_type": "publication-record", "schema_version": 1, "item": b["item"], "generation": b["generation"],
           "branch": b["branch"], "head": gitutil.head(wt), "tree": tree, "verify_digest": verify.digest(wt),
           "report_digest": report_digest, "target": b["target"], "factory_release": RELEASE, "base": base}
    with open(os.path.join(b["state_dir"], "publication-record.json"), "w", encoding="utf-8") as f:
        json.dump(rec, f, indent=1)
    return rec


def push(binding_path, remote="origin"):
    """The person's push: the record is frozen first; the push carries exactly the recorded head."""
    rec = publication_record(binding_path)
    b = BND.load(binding_path)
    gitutil.git(["push", remote, "%s:refs/heads/%s" % (rec["head"], rec["branch"])], b["worktree"])
    remote_head = gitutil.git(["ls-remote", remote, "refs/heads/" + rec["branch"]], b["worktree"]).split()[0]
    if remote_head != rec["head"]:
        raise LaunchRefused("the remote branch is %s, not the recorded head %s" % (remote_head[:12], rec["head"][:12]))
    return rec


if __name__ == "__main__":
    sys.exit("use: python -m factory launch ...")
