"""The lead's project setup in one pass (factory init), the new sprint (factory sprint-start) and the sync's completion
(factory sync-pr). FACTORY.md «Adding the factory to a product» and «Each sprint» as one numbered checklist: each step is done
through the Azure API with the lead's token, or printed as the exact step and checked again on the next run. A dry run
first; --apply changes only what is not already right. Branch security is read and reported, never changed. The token is
never printed: a refusal names the scope it lacks."""
import collections
import datetime
import json
import os
import re
import subprocess
import time
import urllib.parse

from . import doctor, gatekeeper, register, scopes, selection
from . import team as T

OK_MARK, LEFT_MARK, NOTE_MARK, SKIP_MARK = "✓", "✗", "!", "-"
STEP_NAMES = ("copy", "project values", "command guard", "blocked words", "path rules", "factory.json", "token", "repository",
              "branch policies", "branch security", "process", "team", "sprint", "doctor")

# The four policies doctor's branch_policy_verdict asks for (doctor.BRANCH_POLICIES), by Azure's type id.
POLICY_TYPES = collections.OrderedDict([
    ("Required reviewers", "fd2167ab-b0be-447a-8ec8-39368250530e"),
    ("Work item linking", "40e92b44-2fe1-4dd6-b3d8-74a9c21d0c6e"),
    ("Comment requirements", "c6a1889d-b943-4856-b76f-9e46bb6b0df2"),
    ("Require a merge strategy", gatekeeper.MERGE_STRATEGY_POLICY_TYPE),
])
MERGE_TYPES = {"squash": "allowSquash", "noFastForward": "allowNoFastForward", "rebase": "allowRebase",
               "rebaseMerge": "allowRebaseMerge"}
# The kit's merge rule, never a project's choice: into sprint/*, a task is squashed (factory merge) and main comes in with a
# basic merge (factory sync-pr); into main, only a basic merge, so the sprint's commits stay main's ancestors and the next
# release meets no conflict of its own.
INTEGRATION_MERGE = ("squash", "noFastForward")
MAIN_MERGE = ("noFastForward",)

GIT_NAMESPACE = scopes.GIT_NAMESPACE
FORCE_PUSH, BYPASS_PUSH, BYPASS_PR = 8, 128, 32768
GUARDED = ((FORCE_PUSH, "Force push"), (BYPASS_PUSH, "Bypass policies when pushing"),
           (BYPASS_PR, "Bypass policies when completing pull requests"))
ZERO = "0" * 40
MEMORY = os.path.join(os.path.expanduser("~"), ".factory", "sprint.json")
INIT_MEMORY = os.path.join(os.path.expanduser("~"), ".factory", "init.json")     # the roster the lead confirmed
TEMPLATE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "project-values.json")


class Refused(Exception):
    """A step the lead must decide or fix first; nothing was written."""


# ---- the files (no network) ----

VALUES_FILE = ".factory/PROJECT-VALUES.md"     # the product's «Project values» table, from its root
INLINE_VALUES = ("Answer language",)       # the rows CLAUDE.md keeps as well: every reply needs them


def value_rows(text):
    """The rows of a «Project values» table in this text: row name -> what the project wrote."""
    rows = collections.OrderedDict()
    for line in text.splitlines():
        if not line.startswith("|") or line.startswith("|---"):
            continue
        parts = [p.strip() for p in line.strip().strip("|").split("|", 1)]
        if parts[0] != "Value":
            rows[parts[0]] = parts[1] if len(parts) > 1 else ""
    return rows


def _read(path):
    try:
        with open(path, encoding="utf-8") as f:
            return f.read()
    except FileNotFoundError:
        return None


def _claude_md_rows(root):
    text = _read(os.path.join(root, "CLAUDE.md"))
    if not text or "## Project values" not in text:
        return collections.OrderedDict()
    return value_rows(text.split("## Project values", 1)[1].split("\n## ", 1)[0])


def read_project_values(root):
    """The product's «Project values», from its root: .factory/PROJECT-VALUES.md's table, and the rows CLAUDE.md keeps inline
    (Answer language) where the file has none. Every reader reads them here; nothing else parses CLAUDE.md for a value."""
    text = _read(os.path.join(root, *VALUES_FILE.split("/")))
    rows = value_rows(text) if text else collections.OrderedDict()
    for name, value in _claude_md_rows(root).items():
        rows.setdefault(name, value)
    return rows


def project_value_template():
    with open(TEMPLATE, encoding="utf-8") as f:
        return collections.OrderedDict(json.load(f, object_pairs_hook=collections.OrderedDict)["rows"])


def project_value_rows():
    return list(project_value_template())


def _tracked(root):
    r = subprocess.run(["git", "-c", "core.quotepath=off", "ls-files", "--cached", "--others", "--exclude-standard"], cwd=root, capture_output=True, text=True, encoding="utf-8")
    return [l for l in r.stdout.splitlines() if l]


def _glob_re(pattern):
    out, i = "", 0
    while i < len(pattern):
        if pattern.startswith("**/", i):
            out, i = out + "(?:.*/)?", i + 3
        elif pattern.startswith("**", i):
            out, i = out + ".*", i + 2
        elif pattern[i] == "*":
            out, i = out + "[^/]*", i + 1
        elif pattern[i] == "?":
            out, i = out + "[^/]", i + 1
        else:
            out, i = out + re.escape(pattern[i]), i + 1
    return re.compile(out + r"\Z")


def _rule_paths(path):
    with open(path, encoding="utf-8") as f:
        text = f.read()
    if not text.startswith("---"):
        return []
    head = text.split("---", 2)[1]
    found, inside = [], False
    for line in head.splitlines():
        if re.match(r"^paths\s*:", line):
            inside = True
            continue
        if inside and re.match(r"^\s*-\s*", line):
            found.append(re.sub(r"^\s*-\s*", "", line).strip().strip("\"'"))
        elif inside and line.strip():
            inside = False
    return found


def check_copy(root):
    need = ("CLAUDE.md", "AGENTS.md", VALUES_FILE, ".claude/rules/code-rules.md", ".claude/settings.json",
            ".factory/FACTORY.md")
    missing = [n for n in need if not os.path.exists(os.path.join(root, *n.split("/")))]
    if missing:
        return LEFT_MARK, "missing %s: copy them from the kit (FACTORY.md step 2), merging a file the product already has" % ", ".join(missing)
    return OK_MARK, "the kit's files are in place"


def check_project_values(root):
    if not os.path.exists(os.path.join(root, "CLAUDE.md")):
        return LEFT_MARK, "no CLAUDE.md"
    fix = " (%s, FACTORY.md step 3)" % VALUES_FILE
    if not os.path.exists(os.path.join(root, *VALUES_FILE.split("/"))):
        return LEFT_MARK, "no %s: copy it from the kit (FACTORY.md step 2) and fill it%s" % (VALUES_FILE, fix)
    rows, template = read_project_values(root), project_value_template()
    absent = [n for n in template if n not in value_rows(_read(os.path.join(root, *VALUES_FILE.split("/"))) or "")]
    empty = [n for n, v in rows.items() if not v or v.upper() in ("TBD", "TODO", "-") or v == template.get(n)]
    inline = _claude_md_rows(root)
    apart = [n for n in INLINE_VALUES if inline.get(n) != rows.get(n)]
    if absent or empty or apart:
        text = []
        if empty:
            text.append("still to fill: %s" % ", ".join(empty))
        if absent:
            text.append("rows missing: %s" % ", ".join(absent))
        if apart:
            text.append("CLAUDE.md «Project values» must repeat the file's %s row as it is" % ", ".join(apart))
        return LEFT_MARK, "; ".join(text) + fix
    return OK_MARK, "%d rows filled" % len(rows)


def check_command_guard(root):
    path = os.path.join(root, ".factory", "tools", "guards", "command-rules.json")
    try:
        with open(path, encoding="utf-8") as f:
            rules = json.load(f)
    except (OSError, ValueError) as e:
        return LEFT_MARK, "command-rules.json not read (%s)" % str(e)[:80]
    allowed = {a.lower() for a in (rules.get("top_level") or {}).get("allowed") or []}
    top = sorted({p.split("/", 1)[0] for p in _tracked(root)} | {".git"})
    problems = []
    outside = [t for t in top if t.lower() not in allowed]
    if outside:
        problems.append("top_level.allowed lacks %s" % ", ".join(outside))
    if not (rules.get("secret_files") or {}).get("names"):
        problems.append("secret_files.names is empty")
    if not (rules.get("worker_writes") or {}).get("allowed_inside"):
        problems.append("worker_writes.allowed_inside is empty")
    if problems:
        return LEFT_MARK, "; ".join(problems) + " (FACTORY.md step 4)"
    return OK_MARK, "top level, secret files and worker writes set"


WORDS = ".factory/tools/guards/blocked-words.txt"
WORDS_HOW = ("copy .factory/tools/guards/blocked-words.example.txt to blocked-words.txt beside it, replace the example's "
             "placeholders with the project's words in Notepad (one per line), save, and commit it (FACTORY.md step 4)")


def check_blocked_words(root):
    """The project's blocked words: the lead fills the list once, here, and commits it, so every PC gets it with the clone and
    each pull, and a later edit of the lead's reaches everyone on the next pull. Read with the prompt guard's own reader,
    counted, never printed."""
    path = os.path.join(root, *WORDS.split("/"))
    if not os.path.exists(path):
        return LEFT_MARK, "no project list yet: " + WORDS_HOW
    guard = doctor.prompt_guard()
    try:
        with open(path, encoding="utf-8-sig") as f:
            words = guard.parse_word_list(f.read()).words
    except (ValueError, OSError) as e:
        return LEFT_MARK, ("the list cannot be used (%s): the prompt guard stops every message; fix the entry it names (an "
                           "exception «!» left empty, or a file not saved as UTF-8)" % type(e).__name__)
    if not words:
        return LEFT_MARK, "the list holds no word yet: " + WORDS_HOW
    example = os.path.join(doctor.launcher.PLUGIN_ROOT, "tools", "guards", "blocked-words.example.txt")
    if os.path.exists(example):
        with open(example, encoding="utf-8-sig") as f:
            placeholders = {w.key for w in guard.parse_word_list(f.read()).words}
        kept = sum(w.key in placeholders for w in words)
        if kept:
            return LEFT_MARK, ("%d of its %d entries are still the example's placeholders: replace them with the project's "
                               "words in Notepad, save, and commit it" % (kept, len(words)))
    listed = "%d listed" % len(words)
    tracked = subprocess.run(["git", "ls-files", "--error-unmatch", "--", WORDS], cwd=root, capture_output=True).returncode == 0
    changed = tracked and subprocess.run(["git", "diff", "--quiet", "HEAD", "--", WORDS], cwd=root,
                                         capture_output=True).returncode != 0
    if not tracked or changed:
        return LEFT_MARK, ("%s, %s: commit %s so every PC gets it with the next pull" % (
            listed, "not committed yet" if not tracked else "the change not committed yet", WORDS))
    return OK_MARK, listed


def check_path_rules(root):
    folder = os.path.join(root, ".claude", "rules")
    if not os.path.isdir(folder):
        return LEFT_MARK, "no .claude/rules"
    files = _tracked(root)
    dead = []
    for name in sorted(os.listdir(folder)):
        if not name.endswith(".md") or name == "code-rules.md":     # the code rules cast a wide net on purpose
            continue
        for pattern in _rule_paths(os.path.join(folder, name)):
            rx = _glob_re(pattern)
            if not any(rx.match(f) for f in files):
                dead.append("%s: %s" % (name, pattern))
    if dead:
        return NOTE_MARK, ("no file yet for %s: fine if the product has none of these; edit the glob when the first one lands "
                           "(FACTORY.md step 5)" % "; ".join(dead))
    return OK_MARK, "every rule's paths match the product's files"


def load_config(root):
    config = selection.load_config(root)
    targets = (config.get("release") or {}).get("targets") or []
    pattern = (config.get("branches") or {}).get("integration")
    return config, targets, pattern


def check_config(root):
    try:
        config, targets, pattern = load_config(root)
    except (OSError, ValueError, selection.ConfigError) as e:
        return LEFT_MARK, "factory.json not read (%s): FACTORY.md step 6" % str(e)[:120]
    problems = []
    if not targets:
        problems.append("release.targets names no main branch")
    if not pattern:
        problems.append("branches.integration is not set")
    if not (config.get("verify") or {}).get("build"):
        problems.append("verify.build is not set")
    reviewer = config.get("reviewer") or {}
    unset = ["reviewer.%s" % k for k in ("model", "effort") if not reviewer.get(k)]
    if unset:                       # item 32: every PC's argue and hunt need both (Project values: Main model and reviewer models)
        problems.append("%s %s not set (Project values: Main model and reviewer models)" % (
            " and ".join(unset), "is" if len(unset) == 1 else "are"))
    if problems:
        return LEFT_MARK, "; ".join(problems) + " (FACTORY.md step 6)"
    said = "main branches %s, integration %s" % (", ".join(targets), pattern)
    if "merge" in (config.get("release") or {}):
        return NOTE_MARK, said + "; release.merge is not read: the kit's rule is a basic merge into main (delete the key)"
    return OK_MARK, said


# ---- Azure ----

def _origin_repo(root):
    url = subprocess.run(["git", "remote", "get-url", "origin"], cwd=root, capture_output=True, text=True).stdout
    return doctor.repo_from_remote(url) if url.strip() else None


def integration_scope(pattern):
    """The ref the integration branches' policies hold: a prefix when the pattern has a {placeholder}, else the branch."""
    if "{" in pattern:
        return "refs/heads/" + pattern.split("{", 1)[0], "Prefix"
    return "refs/heads/" + pattern, "Exact"


def _ref_sha(call, rid, branch):
    s, b = call("GET", "git/repositories/%s/refs?filter=heads/%s" % (rid, branch))
    if s != 200:
        raise Refused(register._refusal("the branches could not be read", s, b, "Code"))
    return next((r["objectId"] for r in (b or {}).get("value") or [] if r.get("name") == "refs/heads/" + branch), None)


def wanted_policies(targets, pattern, lead):
    """(ref, matchKind, policy name, settings) the kit needs; settings hold only the values judged."""
    scopes = [("refs/heads/" + t, "Exact", list(MAIN_MERGE)) for t in targets]
    if pattern:
        ref, match = integration_scope(pattern)
        scopes.append((ref, match, list(INTEGRATION_MERGE)))
    out = []
    for ref, match, merge in scopes:
        out.append((ref, match, "Required reviewers", {"requiredReviewerIds": [lead], "minimumApproverCount": 1,
                                                       "creatorVoteCounts": True,
                                                       "message": "The lead reviews every pull request into this branch."}))
        out.append((ref, match, "Work item linking", {}))
        out.append((ref, match, "Comment requirements", {}))
        out.append((ref, match, "Require a merge strategy", {v: k in merge for k, v in MERGE_TYPES.items()}))
    return out


def _right(name, have, want):
    if name == "Required reviewers":
        return want["requiredReviewerIds"][0] in (have.get("requiredReviewerIds") or []) and bool(have.get("creatorVoteCounts"))
    return all(bool(have.get(k)) == v for k, v in want.items() if k.startswith("allow"))


def plan_policies(configs, rid, wanted):
    """Each wanted policy: ("kept", …), ("create", …), ("update", …, config) or ("project-wide", …, config)."""
    plan = []
    for ref, match, name, settings in wanted:
        tid = POLICY_TYPES[name]
        found = [c for c in configs if c["type"]["id"] == tid and any(
            s.get("repositoryId") in (None, rid) and s.get("refName") == ref and s.get("matchKind", "Exact") == match
            for s in (c.get("settings") or {}).get("scope") or [])]
        good = [c for c in found if c.get("isEnabled") and c.get("isBlocking") and _right(name, c.get("settings") or {}, settings)]
        if good:
            plan.append(("kept", ref, match, name, settings, good[0]))
        elif not found:
            plan.append(("create", ref, match, name, settings, None))
        elif any(s.get("repositoryId") is None for s in found[0]["settings"].get("scope") or []):
            plan.append(("project-wide", ref, match, name, settings, found[0]))
        else:
            plan.append(("update", ref, match, name, settings, found[0]))
    return plan


def _policy_body(rid, ref, match, name, settings, old=None):
    merged = dict((old or {}).get("settings") or {})
    merged.update(settings)
    if name == "Required reviewers" and old:
        ids = list((old.get("settings") or {}).get("requiredReviewerIds") or [])
        merged["requiredReviewerIds"] = ids + [i for i in settings["requiredReviewerIds"] if i not in ids]
    if not old:
        merged["scope"] = [{"repositoryId": rid, "refName": ref, "matchKind": match}]
    return {"isEnabled": True, "isBlocking": True, "type": {"id": POLICY_TYPES[name]}, "settings": merged}


def _short(ref, match):
    name = ref[len("refs/heads/"):]
    return name + "*" if match == "Prefix" else name


def step_policies(call, rid, targets, pattern, apply):
    s, me = call("GET", "connectionData", org_level=True, version="7.1-preview")
    if s != 200:
        return LEFT_MARK, register._refusal("who is signed in could not be read", s, me, None)
    lead = me["authenticatedUser"]["id"]
    s, configs = call("GET", "policy/configurations")
    if s != 200:
        return LEFT_MARK, register._refusal("the policies could not be read", s, configs, "Code")
    plan = plan_policies((configs or {}).get("value") or [], rid, wanted_policies(targets, pattern, lead))
    counts = collections.Counter(p[0] for p in plan)
    notes = []
    if apply:
        for kind, ref, match, name, settings, old in plan:
            if kind == "create":
                st, b = call("POST", "policy/configurations", body=_policy_body(rid, ref, match, name, settings))
            elif kind == "update":
                st, b = call("PUT", "policy/configurations/%s" % old["id"], body=_policy_body(rid, ref, match, name, settings, old))
            else:
                continue
            if st not in (200, 201):
                return LEFT_MARK, register._refusal("%s on %s could not be set" % (name, _short(ref, match)), st, b,
                                                    "Code")
        s, configs = call("GET", "policy/configurations")
        status, found, _ = doctor.branch_policy_verdict((configs or {}).get("value") or [], rid, targets)
        if status != doctor.OK:
            notes.append("doctor: " + found)
    else:
        pending = [p for p in plan if p[0] in ("create", "update")]
        if pending:
            notes.append("would create %d and update %d (%s): run with --apply" % (
                counts["create"], counts["update"], ", ".join("%s on %s" % (p[3], _short(p[1], p[2])) for p in pending)))
    wide = [p for p in plan if p[0] == "project-wide"]
    if wide:
        notes.append("a project-wide policy differs, left for the lead: %s" % ", ".join("%s on %s" % (p[3], _short(p[1], p[2])) for p in wide))
    done = "%s %d" % ("created" if apply else "to create", counts["create"]) if counts["create"] else ""
    head = ", ".join(x for x in ("kept %d" % counts["kept"] if counts["kept"] else "", done,
                                 "updated %d" % counts["update"] if apply and counts["update"] else "") if x)
    scopes = ", ".join(sorted({_short(p[1], p[2]) for p in plan}))
    if notes:
        return LEFT_MARK, "%s on %s; %s" % (head, scopes, "; ".join(notes))
    return OK_MARK, "%s on %s" % (head, scopes)


def branch_token(project_id, repo_id, branch):
    """Azure's security token of a branch: each part of the name as hex of its UTF-16LE bytes."""
    parts = [n.encode("utf-16-le").hex() for n in branch.split("/")]
    return "repoV2/%s/%s/refs/heads/%s" % (project_id, repo_id, "/".join(parts))


def step_security(call, project_id, rid, branches):
    """Who may force push or bypass policies on each branch: read from the explicit entries, never changed."""
    seen = collections.defaultdict(set)       # descriptor -> {(branch, permission)}
    for label, branch in branches:
        for token in ("repoV2/%s" % project_id, "repoV2/%s/%s" % (project_id, rid), branch_token(project_id, rid, branch)):
            s, b = call("GET", "accesscontrollists/%s?token=%s&includeExtendedInfo=true" % (GIT_NAMESPACE, token), org_level=True)
            if s != 200:
                return NOTE_MARK, ("not read (%s): %s. Check by hand: Repos → Branches → the branch's «…» → Branch security: "
                                   "no one may Bypass policies or Force push" % (s, scopes.lacks(scopes.needed("Security", "lead"))))
            for acl in (b or {}).get("value") or []:
                for d, ace in (acl.get("acesDictionary") or {}).items():
                    allow = ((ace.get("extendedInfo") or {}).get("effectiveAllow")) or ace.get("allow") or 0
                    allow &= ~(ace.get("deny") or 0)
                    for bit, what in GUARDED:
                        if allow & bit:
                            seen[ace.get("descriptor") or d].add((label, what))
    if not seen:
        return OK_MARK, "no explicit entry lets anyone bypass policies or force push on %s" % ", ".join(l for l, _ in branches)
    names = {}
    s, b = call("GET", "identities?descriptors=%s" % urllib.parse.quote(",".join(seen), safe=","), org_level=True, host="vssps")
    if s == 200:
        names = {i.get("descriptor"): i.get("providerDisplayName") for i in (b or {}).get("value") or []}
    text = "; ".join("%s may %s" % (names.get(d) or _who(d), ", ".join("%s on %s" % (w, l) for l, w in sorted(v)))
                     for d, v in sorted(seen.items()))
    return NOTE_MARK, text + " — reported only: changing it is the lead's choice (Repos → Branches → «…» → Branch security)"


def step_token(call, project):
    """The lead's token: the token itself, then one row per scope of the lead's list (tools/dev-pc/dev-pc.manifest.json
    «tokenScopes», probed by scopes.probe). (mark, text, [(mark, scope, text)], [scopes not ✓])."""
    result = scopes.probe(call, project, "lead")
    rows = [(r["mark"], r["scope"], r["text"]) for r in result["rows"]]
    return result["token"]["mark"], result["token"]["text"], rows, [r["scope"] for r in result["rows"] if r["mark"] != OK_MARK]


def _who(descriptor):
    """A descriptor the identity service did not name: the user it ends with, never its type."""
    tail = descriptor.split(";", 1)[-1].rsplit("\\", 1)[-1]
    return "the user %s (an explicit entry: often the repository's creator)" % tail


def _confirmed_roster(memory, project, team, names):
    try:
        with open(memory, encoding="utf-8") as f:
            return json.load(f).get("%s/%s" % (project, team)) == sorted(names)
    except (OSError, ValueError, AttributeError):
        return False


def _confirm_roster(memory, project, team, names):
    try:
        with open(memory, encoding="utf-8") as f:
            seen = json.load(f)
    except (OSError, ValueError):
        seen = {}
    seen["%s/%s" % (project, team)] = sorted(names)
    os.makedirs(os.path.dirname(memory), exist_ok=True)
    with open(memory, "w", encoding="utf-8") as f:
        json.dump(seen, f, ensure_ascii=False)


def step_team(call, info, project, apply, team_ok, memory, team=None):
    """The team's members are who factory team and the PC registry know: the lead adds them and confirms the roster once
    (again when it changes). team: factory.json's "team", else the project's default team; read by team.read_roster."""
    default = info.get("defaultTeam") or {}
    name = team or default.get("name")
    add = ("add your developers to %s (Project settings → Teams → %s → Members): they are who factory team and the PC "
           "registry know" % (name, name))
    try:
        names = sorted(m["name"] for m in T.read_roster(call, info["id"], team or default.get("id"))["members"])
    except T.Unread as e:
        return LEFT_MARK, "%s's members not read (%s): %s" % (name, e, add)
    roster = "%s: %d member(s): %s" % (name, len(names), ", ".join(names) or "none")
    if _confirmed_roster(memory, project, name, names):
        return OK_MARK, roster + " (the roster the lead confirmed)"
    yes = team_ok is True or (callable(team_ok) and apply and team_ok(
        "%s. Is this the whole team, the lead and every developer? [y/N] " % roster))
    if yes:
        _confirm_roster(memory, project, name, names)
        return OK_MARK, roster + " (confirmed)"
    return LEFT_MARK, "%s — %s, then confirm it: factory init --apply asks (or --team-ok)" % (roster, add)


def init(call=None, root=None, apply=False, setup=None, doctor_rows=None, out=print, project=None, team_ok=None,
         memory=INIT_MEMORY):
    """The lead's one pass. Returns 0 when nothing is left (no ✗), else 1."""
    if call is None:
        from . import azdo
        call, project = azdo.call, azdo.PROJECT
    project = project or "p"
    root = root or doctor.launcher.PROJECT_ROOT
    setup = setup or register.setup
    doctor_rows = doctor_rows or (lambda: doctor.run_all())
    rows = []

    def show(mark, name, text):
        rows.append(mark)
        out("%2d. %s [%s] %s" % (len(rows), mark, name, text))

    out("factory init for %s — %s" % (root, "apply: what is not right is set" if apply else "dry run: nothing is changed"))
    for name, fn in (("copy", check_copy), ("project values", check_project_values), ("command guard", check_command_guard),
                     ("blocked words", check_blocked_words), ("path rules", check_path_rules), ("factory.json", check_config)):
        try:
            mark, text = fn(root)
            show(mark, name, text)
        except Exception as e:                                  # a step that fails is a step left, never a crash
            show(LEFT_MARK, name, "the check itself failed: %s" % str(e)[:120])
    try:
        config, targets, pattern = load_config(root)
    except Exception:
        config, targets, pattern = {}, [], None

    mark, text, scope_rows, refused = step_token(call, project)
    show(mark, "token", text)
    for row in scope_rows:
        show(*row)
    s, info = call("GET", "projects/%s" % urllib.parse.quote(project, safe=""), org_level=True)
    azure = s == 200 and mark == OK_MARK and not any(scopes.area(r) == "Code" for r in refused)
    rid = None
    if not azure:
        for name in STEP_NAMES[STEP_NAMES.index("repository"):STEP_NAMES.index("branch security") + 1]:
            show(SKIP_MARK, name, "not read: the token step above")
    else:
        repo = _origin_repo(root)
        st, body = call("GET", "git/repositories/%s" % urllib.parse.quote(repo or "", safe="")) if repo else (0, None)
        if not repo:
            show(LEFT_MARK, "repository", "this clone has no origin remote: clone the product from Azure Repos")
        elif st != 200:
            show(LEFT_MARK, "repository", "%s not found (HTTP %s): the lead creates it in Azure Repos (Repos → New repository) "
                                          "with its main branch, then runs factory init again" % (repo, st))
        else:
            rid = body["id"]
            absent = [t for t in targets if not _ref_sha(call, rid, t)]
            if absent:
                show(LEFT_MARK, "repository", "%s has no %s: push it from the lead's clone (git push origin %s)" % (
                    repo, ", ".join(absent), absent[0]))
            else:
                show(OK_MARK, "repository", "%s, with %s; this clone's origin" % (repo, ", ".join(targets) or "no main branch named"))
        if rid:
            try:
                show(*_swap(step_policies(call, rid, targets, pattern, apply), "branch policies"))
            except Refused as e:
                show(LEFT_MARK, "branch policies", str(e))
            branches = [(t, t) for t in targets]
            if pattern:
                ref, match = integration_scope(pattern)
                branches.append((_short(ref, match), ref[len("refs/heads/"):].rstrip("/")))
            show(*_swap(step_security(call, info["id"], rid, branches), "branch security"))
        else:
            show(SKIP_MARK, "branch policies", "after the repository")
            show(SKIP_MARK, "branch security", "after the repository")

    try:
        result = setup(call=call, apply=apply, project=project)
        pending = [x for x in result["steps"] if "would" in x]
        if pending:
            show(LEFT_MARK, "process", "%s: %d to do (%s): run with --apply" % (result["process"], len(pending), "; ".join(pending[:4])))
        else:
            show(OK_MARK, "process", "%s: the kit's fields and types in place (%d steps)" % (result["process"], len(result["steps"])))
    except register.Refused as e:
        show(LEFT_MARK, "process", str(e))

    if s != 200:
        show(SKIP_MARK, "team", "the project was not read")
        show(SKIP_MARK, "sprint", "the project was not read")
    else:
        show(*_swap(step_team(call, info, project, apply, team_ok, memory, team=config.get("team")), "team"))
        show(*_swap(step_sprint(call, rid, pattern), "sprint"))

    rows_d = doctor_rows()
    failed = [r["check"] for r in rows_d if r["status"] == doctor.FAIL]
    if failed:
        show(LEFT_MARK, "doctor", "FAIL on this PC: %s — run factory doctor for the fixes" % ", ".join(failed))
    else:
        show(OK_MARK, "doctor", "no FAIL (%d warning(s))" % sum(r["status"] == doctor.WARN for r in rows_d))
    left = rows.count(LEFT_MARK)
    out("")
    out("Nothing left to do." if not left else "Left: %d step(s), each line says how%s." % (
        left, "" if apply else "; a dry run changed nothing: factory init --apply"))
    return 0 if not left else 1


def _swap(pair, name):
    return pair[0], name, pair[1]


def _sprint_number(name):
    m = re.search(r"(\d+)\s*$", name or "")
    return m.group(1) if m else None


def step_sprint(call, rid, pattern):
    s, b = call("GET", "work/teamsettings/iterations?$timeframe=current")
    current = (b or {}).get("value") or [] if s == 200 else []
    if len(current) != 1:
        return LEFT_MARK, "the team has no current sprint: run «factory sprint-start NN» (it asks the start date and the length)"
    name = current[0]["name"]
    number = _sprint_number(name)
    if not number:
        return LEFT_MARK, "the current iteration %r ends in no number: name it «Sprint NN»" % name
    if not pattern:
        return OK_MARK, "%s (factory.json names no integration branch)" % name
    branch = pattern.replace("{sprint}", number)
    if rid and not _ref_sha(call, rid, branch):
        return LEFT_MARK, "%s is current, %s does not exist: run «factory sprint-start %s»" % (name, branch, number)
    return OK_MARK, "%s is current, with %s" % (name, branch)


# ---- each sprint ----

def _date(text, what):
    try:
        return datetime.date.fromisoformat(str(text).strip()[:10])
    except ValueError:
        raise Refused("%s %r is not a date (YYYY-MM-DD)" % (what, text))


def _nodes(tree):
    out = []
    for c in (tree or {}).get("children") or []:
        a = c.get("attributes") or {}
        out.append({"name": c["name"], "id": c.get("identifier"),
                    "start": a.get("startDate", "")[:10] or None, "finish": a.get("finishDate", "")[:10] or None})
        out.extend(_nodes(c))
    return out


def _remembered(memory):
    try:
        with open(memory, encoding="utf-8") as f:
            return int(json.load(f)["length_days"])
    except (OSError, ValueError, KeyError, TypeError):
        return None


def sprint_start(call, root, number, start=None, finish=None, length=None, apply=False, ask=None, confirm=None, memory=MEMORY):
    """«Sprint NN» with the lead's dates, selected for the team, and its integration branch cut from the first main branch.
    The dates are the lead's: given, already on the iteration, or asked; never assumed. A dry run unless apply; with apply,
    confirm (when given) sees the plan first. The length is remembered as the next question's shown default."""
    if not re.match(r"^\d+$", str(number)):
        raise Refused("the sprint number %r is not a number" % number)
    name = "Sprint %s" % number
    config, targets, pattern = load_config(root)
    if not pattern:
        raise Refused("factory.json names no branches.integration (FACTORY.md step 6)")
    base = (targets or ["main"])[0]
    branch = pattern.replace("{sprint}", str(number))
    s, tree = call("GET", "wit/classificationnodes/Iterations?$depth=10")
    if s != 200:
        raise Refused(register._refusal("the iterations could not be read", s, tree, "Work Items"))
    nodes = _nodes(tree)
    existing = next((n for n in nodes if n["name"] == name), None)

    if start is None and finish is None and length is None and existing and existing["start"] and existing["finish"]:
        start, finish = existing["start"], existing["finish"]
    if start is None or (finish is None and length is None):
        if ask is None:
            raise Refused("give --start and --length (days) or --finish: the lead decides %s's dates, nothing is assumed" % name)
        if start is None:
            start = ask("Start date of %s (YYYY-MM-DD): " % name)
        if finish is None and length is None:
            last = _remembered(memory)
            said = ask("Length of %s in days%s: " % (name, " [%d, the length used last: Enter keeps it]" % last if last else ""))
            length = last if not str(said).strip() and last else said
    start = _date(start, "the start")
    if finish is not None:
        finish = _date(finish, "the finish")
        length = (finish - start).days + 1
    else:
        try:
            length = int(length)
        except (TypeError, ValueError):
            raise Refused("the length %r is not a number of days" % length)
        finish = start + datetime.timedelta(days=length - 1)
    if length < 1:
        raise Refused("%s would finish (%s) before it starts (%s)" % (name, finish, start))
    if existing and (existing["start"], existing["finish"]) != (start.isoformat(), finish.isoformat()):
        raise Refused("%s exists with %s – %s: change its dates in Boards by hand, or give those dates"
                      % (name, existing["start"], existing["finish"]))
    for n in nodes:
        if n is existing or not n["start"] or not n["finish"]:
            continue
        if not (finish < _date(n["start"], "a start") or start > _date(n["finish"], "a finish")):
            raise Refused("%s (%s – %s) overlaps %s (%s – %s)" % (name, start, finish, n["name"], n["start"], n["finish"]))

    repo = _origin_repo(root)
    s, r = call("GET", "git/repositories/%s" % urllib.parse.quote(repo or "", safe=""))
    if s != 200:
        raise Refused(register._refusal("the repository %r could not be read" % repo, s, r, "Code"))
    rid = r["id"]
    base_sha = _ref_sha(call, rid, base)
    if not base_sha:
        raise Refused("%s has no %s to cut %s from" % (repo, base, branch))
    have_branch = _ref_sha(call, rid, branch)
    s, team = call("GET", "work/teamsettings/iterations")
    selected = {t.get("id") for t in (team or {}).get("value") or []} if s == 200 else set()

    plan = {"iteration": name, "start": start.isoformat(), "finish": finish.isoformat(), "length": length, "branch": branch,
            "base": "%s at %s" % (base, base_sha[:12]), "steps": [], "applied": False}
    todo = {"iteration": not existing, "team": not (existing and existing["id"] in selected), "branch": not have_branch}
    word = "created" if apply else "would be created"
    plan["steps"] = [
        "iteration %s %s – %s: %s" % (name, plan["start"], plan["finish"], word if todo["iteration"] else "kept"),
        "selected for the team: %s" % (("done" if apply else "would be done") if todo["team"] else "kept"),
        "branch %s from %s: %s" % (branch, plan["base"], word if todo["branch"] else "kept"),
    ]
    if not apply:
        return plan
    if any(todo.values()) and confirm is not None and not confirm(
            "Create %s (%s – %s, %d days) and %s from %s? [y/N] " % (name, plan["start"], plan["finish"], length, branch, base)):
        plan["steps"] = [x.replace(word, "not created: the lead said no") for x in plan["steps"]]
        return plan
    node_id = existing["id"] if existing else None
    if todo["iteration"]:
        s, b = call("POST", "wit/classificationnodes/Iterations", body={"name": name, "attributes": {
            "startDate": start.isoformat() + "T00:00:00Z", "finishDate": finish.isoformat() + "T00:00:00Z"}})
        if s not in (200, 201):
            raise Refused(register._refusal("%s could not be created" % name, s, b, "Work Items"))
        node_id = b["identifier"]
    if todo["team"]:
        s, b = call("POST", "work/teamsettings/iterations", body={"id": node_id})
        if s not in (200, 201):
            raise Refused(register._refusal("%s could not be selected for the team" % name, s, b, "Work Items"))
    if todo["branch"]:
        s, b = call("POST", "git/repositories/%s/refs" % rid, content_type="application/json",
                    body=[{"name": "refs/heads/" + branch, "oldObjectId": ZERO, "newObjectId": base_sha}])
        if s not in (200, 201) or not all(u.get("success") for u in (b or {}).get("value") or [{}]):
            raise Refused(register._refusal("%s could not be cut" % branch, s, b, "Code"))
    os.makedirs(os.path.dirname(memory), exist_ok=True)
    with open(memory, "w", encoding="utf-8") as f:
        json.dump({"length_days": length}, f)
    plan["applied"] = True
    return plan


def sync_pr(api, root, number, item=None, sleep=time.sleep, policy_seconds=gatekeeper.POLICY_WAIT_SECONDS,
            wait_seconds=gatekeeper.COMPLETION_WAIT_SECONDS):
    """The pull request from the first main branch into the sprint's branch, completed with a basic merge (no fast-forward)
    after the lead's approval, the source kept: main's commits become the sprint branch's ancestors."""
    config, targets, pattern = load_config(root)
    if not pattern:
        raise gatekeeper.Refused("factory.json names no branches.integration")
    base = (targets or ["main"])[0]
    target_branch = pattern.replace("{sprint}", str(number))
    source, target = "refs/heads/" + base, "refs/heads/" + target_branch
    rid = api.repo_id(_origin_repo(root))
    pr_id = api.find_pr(rid, source, target)
    if pr_id is None:
        if item is None:
            raise gatekeeper.Refused("no open pull request from %s to %s: give --item <work item> to open one" % (base, target_branch))
        pr_id = api.create_pr(rid, {"sourceRefName": source, "targetRefName": target, "title": "Sync %s into %s" % (base, target_branch),
                                    "description": "factory sync-pr: completed with a basic merge (no fast-forward).",
                                    "workItemRefs": [{"id": str(item)}]})
    deadline = time.monotonic() + policy_seconds
    pr = api.pr(pr_id)
    while pr.get("mergeStatus") in ("queued", "notSet") and time.monotonic() < deadline:
        sleep(5)
        pr = api.pr(pr_id)
    if pr.get("mergeStatus") == "conflicts":
        raise gatekeeper.Refused("PR %d conflicts: make a branch from %s in a worktree, run «factory sync --worktree <it>», resolve "
                                 "each conflict, «factory resolved», push it and complete its pull request into %s with "
                                 "factory sync-pr the same way" % (pr_id, target_branch, target_branch))
    head = pr["lastMergeSourceCommit"]["commitId"]
    api.vote(rid, pr_id, 10)
    while True:
        reasons = gatekeeper.check_policies(api, pr, strategy="noFastForward")
        if not reasons or time.monotonic() >= deadline:
            break
        sleep(5)
        pr = api.pr(pr_id)
    if reasons:
        raise gatekeeper.Refused("; ".join(reasons))
    api.complete(rid, pr_id, head, pr["title"], strategy="noFastForward", delete_source=False)
    for _ in range(max(1, wait_seconds // 5)):
        now = api.pr(pr_id)
        if now.get("status") == "completed":
            return {"pr": pr_id, "merge": (now.get("lastMergeCommit") or {}).get("commitId"), "strategy": "noFastForward"}
        sleep(5)
    raise gatekeeper.Refused("PR %d did not complete within %d s" % (pr_id, wait_seconds))
