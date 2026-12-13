"""verify: the one verify command. It selects the tests (test-select), runs the project's check steps in order, reads their
counts, and writes .verify/evidence.json with the tree hash, the base and the factory release as separate fields.

The order: no conflict marker in the changed files; every test project of the solution known to factory.json; the build;
the type check; the lint (its per-file counts may only go down against the project's baseline); the selected server tests;
the client tests (the worker bound written in the command; a file whose worker never started is run once more); the
client build; the vulnerable-package check (on a developer's PC only). The first red step stops the run: every later step
is recorded as skipped, never as passed. Each step's time is recorded, and the slowest tests when the runner reports them.

`at_base` runs the same selection on the task's base commit in a temporary worktree: "tests" with the change's test files
copied in (each new test must fail there: the fail-first proof), "plain" as it is (was a failure already there?).

The digest of evidence.json and the claim generation go only into the launcher's publication record, never into the report.
"""
import glob
import hashlib
import json
import os
import re
import shutil
import subprocess
import tempfile
import time
import xml.etree.ElementTree as ET

from . import RELEASE
from . import gitutil
from . import paths as P
from . import selection

COUNT_PATTERNS = [
    re.compile(r"(?:Passed|Failed)!\s+-\s+Failed:\s+(?P<failed>\d+),\s+Passed:\s+(?P<passed>\d+),\s+Skipped:\s+(?P<skipped>\d+)"),
    re.compile(r"total:\s*(?P<total>\d+),\s*failed:\s*(?P<failed>\d+),\s*succeeded:\s*(?P<passed>\d+),\s*skipped:\s*(?P<skipped>\d+)", re.I),
    re.compile(r"Tests\s+(?:(?P<failed>\d+)\s+failed\s+\|\s+)?(?P<passed>\d+)\s+passed(?:\s+\|\s+(?P<skipped>\d+)\s+skipped)?"),
    re.compile(r"Ran (?P<total>\d+) tests? in [\d.]+s\s+(?:OK|FAILED \((?:failures|errors)=(?P<failed>\d+)\))"),
]
MARKER = re.compile(r"^(?:<{7}|>{7})(?: |$)", re.M)
WORKER_BOUND = re.compile(r"max-?workers|maxWorkers|--pool(?:Options)?|--maxConcurrency|-w\d", re.I)
CLIENT_TEST_FILE = ["**/*.test.*", "**/*.spec.*", "**/__tests__/**"]
RERUN_AT_MOST = 40
SLOWEST = 10
COMMAND_LINE_MAX = 30000      # Windows refuses a command line over 32,767 characters: a longer path list runs the whole client


def counts(output):
    """Sums every summary line found in a test command's output."""
    tot = {"passed": 0, "failed": 0, "skipped": 0, "found": 0}
    for rx in COUNT_PATTERNS:
        for m in rx.finditer(output):
            g = {k: int(v) for k, v in m.groupdict().items() if v is not None}
            if "passed" not in g and "total" in g:
                g["passed"] = g["total"] - g.get("failed", 0) - g.get("skipped", 0)
            for k in ("passed", "failed", "skipped"):
                tot[k] += g.get(k, 0)
            tot["found"] += 1
        if tot["found"]:
            break
    return tot


def _expand(template, **values):
    out = []
    for part in template:
        if part == "{files}" and isinstance(values.get("files"), list):
            out.extend(values["files"])
        else:
            out.append(part.format(**{k: v for k, v in values.items() if not isinstance(v, list)}))
    return out


def is_test(label):
    """A test step: a server test project ("test <project>") or the client's tests ("client <folders>"). Every build step's
    label starts with "build", so a build is counted by its exit, never by a test summary it does not print."""
    return label.startswith(("test ", "client "))


def _client_files(config, sel):
    root = config["client"].get("root", "")
    relative = lambda path: path[len(root):] if root and path.startswith(root) else path
    if sel["client"] == ["*"]:
        return []
    return [relative(config["client"]["features"] + c) for c in sel["client"]] + \
        [relative(p) for p in config["client"].get("always", [])]


def plan_commands(config, sel, results_dir, client_installed=True):
    """The commands verify runs, in order. A worktree a claim just made has no client packages, so the client's tests are
    preceded by an install of exactly its lockfile (npm ci), labelled as a build step: it is counted by its exit, not a summary."""
    v = config["verify"]
    cmds = []
    if v.get("build"):
        cmds.append(("build", v["build"]))
    if v.get("typecheck"):
        cmds.append(("typecheck", v["typecheck"]))
    lint = v.get("lint")
    if lint:
        cmds.append(("lint", lint["command"] if isinstance(lint, dict) else lint))
    for t in sel["tests"]:
        cmds.append(("test " + t, _expand(v["dotnet_test"], project=t, results=results_dir)))
    if sel["client"]:
        # A run narrowed to feature folders keeps the client's always-on tests (its guards); the whole suite already holds them.
        # The client's runner starts in its root, so each path is given relative to that root.
        root = config["client"].get("root", "")
        if not client_installed:
            cmds.append(("build client packages", v.get("client_install") or
                         ["npm", "ci", "--prefix", root.rstrip("/") or ".", "--no-audit", "--no-fund"]))
        argv = _expand(v["client_test"], files=_client_files(config, sel), report=os.path.join(results_dir, "client-report.json"))
        label = "client " + " ".join(sel["client"])
        if len(" ".join(argv)) > COMMAND_LINE_MAX:
            argv = _expand(v["client_test"], files=[], report=os.path.join(results_dir, "client-report.json"))
            label = "client * (the path list is longer than a command line)"
        cmds.append((label, argv))
        if v.get("client_build"):
            cmds.append(("build client", v["client_build"]))
    env = os.environ.get("FACTORY_ENVIRONMENT", "development")
    for i, check in enumerate(v.get("vuln") or [], 1):
        if env in check.get("environments", ["development"]):
            cmds.append(("vuln %d" % i, check["command"]))
    return cmds


def markers(worktree, changed):
    """Conflict markers left in the changed text files."""
    out = []
    for rel in changed:
        path = os.path.join(worktree, *rel.split("/"))
        if not os.path.isfile(path) or os.path.getsize(path) > 5_000_000:
            continue
        with open(path, "rb") as f:
            data = f.read()
        if b"\0" in data[:8000]:
            continue
        text = data.decode("utf-8", "replace")
        if MARKER.search(text):
            out.append(rel)
    return out


def _lint_check(worktree, lint, output):
    """(red, detail): the per-file counts of an ESLint JSON report against the baseline; a file may only go down."""
    try:
        start = output.index("[")
        report = json.loads(output[start:output.rindex("]") + 1])
    except ValueError:
        return True, "the lint output is not an ESLint JSON report (-f json)"
    now = {}
    for r in report:
        rel = os.path.relpath(r.get("filePath", ""), worktree).replace("\\", "/")
        n = int(r.get("errorCount", 0)) + int(r.get("warningCount", 0))
        if n:
            now[rel] = n
    base_path = os.path.join(worktree, lint["baseline"])
    try:
        with open(base_path, encoding="utf-8") as f:
            baseline = json.load(f)
    except (OSError, ValueError):
        return True, "no readable lint baseline at %s" % lint["baseline"]
    up = {k: (baseline.get(k, 0), v) for k, v in now.items() if v > baseline.get(k, 0)}
    down = sorted(k for k, v in baseline.items() if now.get(k, 0) < v)
    with open(os.path.join(worktree, ".verify", "lint-counts.json"), "w", encoding="utf-8") as f:
        json.dump(now, f, indent=1, sort_keys=True)
    if up:
        return True, "lint counts went up: " + ", ".join("%s %d→%d" % (k, a, b) for k, (a, b) in sorted(up.items())[:10])
    return False, ("lower than the baseline in %d file(s): lower it in %s in this change" % (len(down), lint["baseline"])
                   if down else "")


def _client_report(path):
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return None


def _unrun(report, expected):
    """The test files of a vitest/jest JSON report that ran no test (their worker never started), and the selected files
    missing from it."""
    seen, out = set(), []
    for r in report.get("testResults", []):
        name = r.get("name", "").replace("\\", "/")
        seen.add(name)
        if not r.get("assertionResults") and r.get("status") != "passed":
            out.append(name)
    for e in expected:
        if not any(s.endswith("/" + e.lstrip("./")) or s == e for s in seen) and not any(s.startswith(e.rstrip("/") + "/") or
                                                                                      ("/" + e.rstrip("/") + "/") in s for s in seen):
            out.append(e)
    return out


def _report_counts(report):
    tot = {"passed": 0, "failed": 0, "skipped": 0, "found": 1}
    for r in report.get("testResults", []):
        for a in r.get("assertionResults", []):
            s = a.get("status")
            tot["passed" if s == "passed" else "failed" if s == "failed" else "skipped"] += 1
    return tot


def _slowest(results_dir, report):
    found = []
    for trx in glob.glob(os.path.join(results_dir, "**", "*.trx"), recursive=True):
        try:
            for el in ET.parse(trx).getroot().iter():
                if el.tag.endswith("UnitTestResult") and el.get("duration"):
                    h, m, s = el.get("duration").split(":")
                    found.append((int(h) * 3600 + int(m) * 60 + float(s), el.get("testName")))
        except (ET.ParseError, OSError, ValueError):
            continue
    for r in (report or {}).get("testResults", []):
        if r.get("endTime") and r.get("startTime"):
            found.append(((r["endTime"] - r["startTime"]) / 1000.0, r.get("name")))
    return [{"seconds": round(s, 2), "test": n} for s, n in sorted(found, reverse=True)[:SLOWEST]]


SECRET_ENV = re.compile(r"(?i)(TOKEN|SECRET|PASSWORD|PASSWD|PWD|API_?KEY|PAT|CREDENTIAL|CONNECTION_?STRING)")


def redact(text):
    """A command's output with every secret it could carry masked before anything is written: the values of the
    environment's secret-named variables, and what the prompt scan recognises as a key or a token."""
    from .secrets_scan import PATTERNS
    for name, value in os.environ.items():
        if SECRET_ENV.search(name) and value and len(value) >= 8:
            text = text.replace(value, "[redacted:%s]" % name)
    for kind, rx in PATTERNS[:9]:                       # keys, tokens, JWTs, passwords and secret assignments
        text = rx.sub("[redacted:%s]" % kind, text)
    return text


def _write_atomic(path, obj):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(obj, f, indent=1)
    os.replace(tmp, path)


def verify_dir(worktree):
    """The worktree's .verify folder, made with a .gitignore of "*": its files are never part of the change, the snapshot's
    tree or a commit, whether or not the product's own .gitignore names the folder."""
    path = os.path.join(worktree, ".verify")
    os.makedirs(path, exist_ok=True)
    ignore = os.path.join(path, ".gitignore")
    if not os.path.exists(ignore):
        with open(ignore, "w", encoding="utf-8") as f:
            f.write("*\n")
    return path


def _steps(worktree, config, sel, changed, out_dir, runner, log_name="verify.log"):
    results, total, red = [], {"passed": 0, "failed": 0, "skipped": 0}, None
    results_dir = os.path.join(out_dir, "results")
    log = os.path.join(out_dir, log_name)
    v = config["verify"]

    def record(label, command, code, c, found, seconds=0.0, note=""):
        results.append({"label": label, "command": command, "exit": code, "counts": {k: c[k] for k in ("passed", "failed", "skipped")},
                        "summary_found": found, "seconds": round(seconds, 2), **({"note": note} if note else {})})

    zero = {"passed": 0, "failed": 0, "skipped": 0}
    left = markers(worktree, changed)
    record("conflict markers", "scan of the changed files", 1 if left else 0, zero, True,
           note=("left in " + ", ".join(left[:10])) if left else "")
    if left:
        red = "conflict markers"
    problems = selection.inventory(worktree, config)
    if not red:
        record("solution inventory", "the solution's test projects against factory.json", 1 if problems else 0, zero, True,
               note="; ".join(problems[:5]))
        if problems:
            red = "solution inventory"
    if not red and sel["client"] and not WORKER_BOUND.search(" ".join(v.get("client_test", []))):
        record("client worker bound", "factory.json verify.client_test", 1, zero, True,
               note="the client test command names no worker bound (e.g. --maxWorkers=4): unbounded workers leave files unrun")
        red = "client worker bound"
    client_root = os.path.join(worktree, config.get("client", {}).get("root", ""))
    installed = os.path.isdir(os.path.join(client_root, "node_modules"))
    report = None
    for label, argv in plan_commands(config, sel, results_dir, client_installed=installed):
        if red:
            results.append({"label": label, "command": " ".join(argv), "exit": None, "counts": dict(zero),
                            "summary_found": False, "skipped": True, "note": "skipped: %s is red" % red})
            continue
        started = time.monotonic()
        code, output = runner(argv, worktree)
        output = redact(output)
        note, c, found = "", {"passed": 0, "failed": 0, "skipped": 0, "found": 0}, True
        if is_test(label):
            c = counts(output)
            found = bool(c["found"])
            if label.startswith("client ") and any("{report}" in p for p in v.get("client_test", [])):
                report = _client_report(os.path.join(results_dir, "client-report.json"))
                if report is not None:
                    unrun = _unrun(report, _client_files(config, sel))
                    if unrun:
                        again = unrun[:RERUN_AT_MOST]
                        code2, output2 = runner(_expand(v["client_test"], files=again,
                                                        report=os.path.join(results_dir, "client-report-rerun.json")), worktree)
                        output += "\n== rerun of %d unrun file(s)\n%s" % (len(again), redact(output2))
                        rerun = _client_report(os.path.join(results_dir, "client-report-rerun.json")) or {}
                        still = _unrun(rerun, again) + unrun[RERUN_AT_MOST:]
                        note = "%d file(s) unrun, run once more; %d still unrun" % (len(unrun), len(still))
                        if still:
                            code = code or 1
                        else:
                            code = code2
                            report = {"testResults": [r for r in report.get("testResults", [])
                                                      if r.get("name", "").replace("\\", "/") not in unrun] +
                                      rerun.get("testResults", [])}
                    c, found = _report_counts(report), True
        elif label == "lint" and isinstance(v.get("lint"), dict):
            bad, note = _lint_check(worktree, v["lint"], output)
            code = 1 if bad else 0 if code in (0, 1) else code         # eslint exits 1 on findings; the ratchet decides
        elif label.startswith("vuln "):
            check = (v.get("vuln") or [])[int(label.split()[1]) - 1]
            if check.get("fail_when") and re.search(check["fail_when"], output, re.I | re.M):
                code, note = code or 1, "vulnerable packages reported"
        record(label, " ".join(argv), code, c, found, time.monotonic() - started, note)
        for k in total:
            total[k] += c[k]
        with open(log, "a", encoding="utf-8") as f:
            f.write("== %s (exit %s)\n%s\n" % (label, code, output[-4000:]))
        if code != 0 or c["failed"] or (is_test(label) and not found):
            red = label
    return results, total, red, _slowest(results_dir, report)


def _test_files(changed, config):
    projects, client = config.get("projects", {}), config.get("client") or {}
    guards = (config.get("guards") or {}).get("tests", "")
    out = []
    for f in changed:
        if selection._test_owner(f, projects) or (guards and f.lower().startswith(guards.rstrip("/").lower() + "/")) or \
                (client.get("root") and f.startswith(client["root"]) and P.matches(f, CLIENT_TEST_FILE)):
            out.append(f)
    return out


def at_base(worktree, base, mode, sel, config, changed, runner):
    """The same selection run on the base commit, in a temporary worktree removed afterwards."""
    tmp = tempfile.mkdtemp(prefix="factory-base-")
    wt = os.path.join(tmp, "wt")
    with gitutil.repo_lock(worktree, "worktree"):
        gitutil.git(["worktree", "add", "--detach", wt, base], worktree)
    try:
        copied = []
        if mode == "tests":
            for rel in _test_files(changed, config):
                src = os.path.join(worktree, *rel.split("/"))
                if os.path.isfile(src):
                    dst = os.path.join(wt, *rel.split("/"))
                    os.makedirs(os.path.dirname(dst), exist_ok=True)
                    shutil.copyfile(src, dst)
                    copied.append(rel)
        results, total, red, _ = _steps(wt, config, sel, [], verify_dir(wt), runner)
        shutil.copyfile(os.path.join(wt, ".verify", "verify.log"), os.path.join(worktree, ".verify", "verify-at-base-%s.log" % mode)) \
            if os.path.exists(os.path.join(wt, ".verify", "verify.log")) else None
        out = {"mode": mode, "base": base, "copied": copied, "commands": results, "counts": total, "red": red}
        if mode == "tests":
            out["fail_first"] = bool(copied) and total["failed"] > 0
        return out
    finally:
        gitutil.git(["worktree", "remove", "--force", wt], worktree, check=False)
        shutil.rmtree(tmp, ignore_errors=True)


def run(worktree, base, runner=None, now=None, at_base_mode=None, full=False):
    """Runs verify in the worktree; returns the evidence dict (also written to .verify/evidence.json)."""
    runner = runner or _run
    config = selection.load_config(worktree)
    out_dir = verify_dir(worktree)                     # first, so a folder an older run left is ignored too
    changed = gitutil.changed_files(worktree, base)
    sel = selection.select(changed, config, deleted=gitutil.deleted_files(worktree, base), worktree=worktree, full=full)
    results, total, red, slowest = _steps(worktree, config, sel, changed, out_dir, runner)
    ev = {"artifact_type": "verify", "schema_version": 1, "tree": gitutil.tree_hash(worktree), "base": base,
          "factory_release": RELEASE, "commands": results, "counts": total, "selection": sel, "slowest": slowest,
          "changed": changed, "at": now or time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())}
    ev["ok"] = red is None and total["failed"] == 0 and all(
        r["summary_found"] for r in results if is_test(r["label"]))
    if red:
        ev["red"] = red
    if at_base_mode:
        base_sha = gitutil.git(["rev-parse", "--verify", base + "^{commit}"], worktree)
        ev["at_base"] = at_base(worktree, base_sha, at_base_mode, sel, config, changed, runner)
    _write_atomic(os.path.join(out_dir, "evidence.json"), ev)
    return ev


def digest(worktree):
    with open(os.path.join(worktree, ".verify", "evidence.json"), "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


def _run(argv, cwd):
    exe = argv[0]
    if os.name == "nt" and exe in ("npm", "pnpm", "npx"):
        exe += ".cmd"
    r = subprocess.run([exe] + argv[1:], cwd=cwd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    return r.returncode, (r.stdout or "") + (r.stderr or "")


def tests_section(ev):
    """The TESTS lines of the evidence report, from the evidence itself."""
    lines = ["TESTS (tree %s, base %s, factory %s)" % (ev["tree"][:12], ev["base"][:12], ev["factory_release"])]
    for r in ev["commands"]:
        c = r["counts"]
        if r.get("skipped"):
            lines.append("- `%s` skipped (%s)" % (r["command"], r.get("note", "")))
            continue
        lines.append("- `%s` exit %s: %s passed, %s failed, %s skipped, %ss%s%s" % (
            r["command"], r["exit"], c["passed"], c["failed"], c["skipped"], r.get("seconds", 0),
            "" if r["summary_found"] or not is_test(r["label"]) else " (no summary line found: UNVERIFIED)",
            " — " + r["note"] if r.get("note") else ""))
    s = ev["selection"]
    lines.append("- selection: %s%s%s" % (", ".join(s["tests"]) or "no server tests", "; client " + ", ".join(s["client"]) if s["client"] else "",
                                           "; full suite" if s["full"] else ""))
    if ev.get("slowest"):
        lines.append("- slowest: " + ", ".join("%s %ss" % (x["test"], x["seconds"]) for x in ev["slowest"][:5]))
    ab = ev.get("at_base")
    if ab:
        lines.append("- at base %s (%s): %s passed, %s failed%s" % (ab["base"][:12], ab["mode"], ab["counts"]["passed"],
                     ab["counts"]["failed"], "; fail-first proved" if ab.get("fail_first") else
                     ("; fail-first NOT proved" if ab["mode"] == "tests" else "")))
    return "\n".join(lines)
