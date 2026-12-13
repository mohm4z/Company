"""The second-family reviewer's two calls: the argue of the lane spec before code, and the hunt of the written change.

Each call prints exactly one closing SEAT line, even on an error, so a call that never ran is never read as a skip:
  SEAT <stage> <reviewer>=<answered|silent|not-asked|refused> asked=<0|1> answered=<0|1>
and records the same in the task's journal. The argue runs the lane spec check first: a failing spec asks no model.
Codex is called as `.claude/skills/argue-plan/codex.md` says: the prompt on stdin, model and effort pinned, read-only, the
findings from its final message (`-o`), a time limit. A refusal (balance, quota, rate) is read from the log's last 20 lines;
the reviewer is then not asked again in this run. The hunt sends the diff against the task's launch commit, with every
secret file left out. Codex writes no code and no file of the repository. hunt_pr is the same hunt over a pull request on the
lead's PC (factory review-pr), with the task's and the story's acceptance in place of the spec and no journal.

The reviewer is the manifest's one «reviewer» entry (tools/dev-pc/dev-pc.manifest.json, npmGlobals): the command on PATH that
setup.ps1 installs at the kit's pinned version and the person signs in to once. reviewer_state is the one readiness check, the
same steps in the same order as setup.ps1's «reviewer» item (installed, the pinned version, signed in, the project's model and
effort, a ping the model-check skill's way); factory doctor shows it, and a call stops on it before any model is asked, with
the setup step to finish. The reviewer's credential is never read here: `codex login status` answers for it.
"""
import json
import os
import re
import shutil
import subprocess
import tempfile

from . import journal
from .policy import SECRET_GLOBS
from . import paths as P

REFUSAL = re.compile(r"(?i)\b(insufficient|balance|quota|billing|rate.?limit|usage limit|exceeded your|too many requests|429)\b")
KIT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))   # the product's root, holding .claude/
PROMPTS = {"argue": os.path.join(KIT, ".claude", "skills", "argue-plan", "PROMPT_ARGUE.md"),
           "hunt": os.path.join(KIT, ".claude", "skills", "code-hunt", "PROMPT_HUNT.md")}
ANSWERS = {"argue": "ARGUE-codex.md", "hunt": "HUNT-codex.md"}


MANIFEST = os.path.join(KIT, ".factory", "tools", "dev-pc", "dev-pc.manifest.json")
SETUP = r".factory\tools\dev-pc\setup.ps1"
STEP = "the PC setup's «reviewer» step"
PING = "Reply with exactly: OK"


def reviewer_entry(manifest=None):
    """The manifest's one reviewer entry: its package, the version the kit pins, its command."""
    if manifest is None:
        with open(MANIFEST, encoding="utf-8") as f:
            manifest = json.load(f)
    found = [e for e in manifest.get("npmGlobals", []) if e.get("reviewer")]
    if len(found) != 1:
        raise ValueError("dev-pc.manifest.json needs exactly one npmGlobals entry marked \"reviewer\", not %d" % len(found))
    return found[0]


def codex_binary(explicit=None, which=shutil.which):
    """The reviewer's command: an explicit path, else the manifest's command on PATH (setup.ps1 installs it), else None."""
    if explicit:
        return explicit if os.path.isfile(explicit) else None
    return which(reviewer_entry()["cmd"])


def signed_in(binary, run=subprocess.run):
    """Codex's own answer, `codex login status`: exit 0 when signed in. Its credential file is never opened here."""
    try:
        return run([binary, "login", "status"], capture_output=True, text=True, timeout=60).returncode == 0
    except (OSError, subprocess.SubprocessError):
        return False


def _flags(config):
    """The flags of every call: read-only, the model and its effort on the command line (never a default)."""
    return ["-s", "read-only", "-m", config["model"], "-c", 'model_reasoning_effort="%s"' % config["effort"],
            "--skip-git-repo-check"]


def ping(binary, config, run=subprocess.run):
    """The model-check skill's ping: (the final message, codex's exit code)."""
    with tempfile.TemporaryDirectory(prefix="factory-ping-") as d:
        answer = os.path.join(d, "ping.txt")
        try:
            r = run([binary, "exec"] + _flags(config) + ["-o", answer, "-"], input=PING, capture_output=True, text=True,
                    encoding="utf-8", errors="replace", timeout=300)
            code = r.returncode
        except subprocess.TimeoutExpired:
            return "", "timeout"
        except (OSError, subprocess.SubprocessError):
            return "", "not run"
        if not os.path.isfile(answer):
            return "", code
        with open(answer, encoding="utf-8", errors="replace") as f:
            return f.read().strip(), code


def reviewer_state(config, codex=None, run=subprocess.run, which=shutil.which, pinged=True, pinned=True):
    """The reviewer on this PC: (ready, what was found, the fix). The order is setup.ps1's: installed, the kit's pinned version
    (pinned), signed in, the project's model and effort, a ping (pinged). A call needs only the first three it checks."""
    entry = reviewer_entry()
    install = "npm install -g %s@%s" % (entry["id"], entry["version"])
    binary = codex_binary(codex, which)
    if not binary:
        return False, None, "the second-family reviewer (Codex) is not installed on this PC", \
            "finish %s: run %s (it runs «%s»), then sign in with «codex login»" % (STEP, SETUP, install)
    if pinned:
        try:
            r = run([binary, "--version"], capture_output=True, text=True, timeout=60)
            version = (r.stdout or "").strip() if r.returncode == 0 else ""
        except (OSError, subprocess.SubprocessError):
            version = ""
        if not version:
            return False, binary, "the %s at %s does not answer «--version»" % (entry["cmd"], binary), \
                "finish %s: %s" % (STEP, install)
        if not re.search(r"(?<![\d.])%s(?![\d.])" % re.escape(entry["version"]), version):
            return False, binary, "%s here; the kit pins %s" % (version, entry["version"]), "finish %s: %s" % (STEP, install)
    if not signed_in(binary, run):
        return False, binary, "Codex is installed but not signed in", \
            ("finish %s: open a new terminal, run «codex login» and sign in in the browser with your own account" % STEP)
    if not (config or {}).get("model") or not config.get("effort"):
        return False, binary, "factory.json names no reviewer model and effort", \
            ("the lead's project setup writes «reviewer»: {\"model\", \"effort\"} in factory.json "
             "(Project values: Main model and reviewer models)")
    said = "Codex %s, signed in" % (entry["version"] if pinned else "at %s" % binary)
    if not pinged:
        return True, binary, said, None
    answer, code = ping(binary, config, run)
    if not re.match(r"OK\b", answer):
        return False, binary, "%s; %s at effort %s did not answer OK (codex exit %s)" % (said, config["model"], config["effort"],
                                                                                       code), \
            "run the model-check skill's ping by hand and read its message (a quota, or a model this account lacks)"
    return True, binary, "%s; %s at effort %s answered OK" % (said, config["model"], config["effort"]), None


def seat_line(stage, reviewer, status, asked):
    return "SEAT %s %s=%s asked=%d answered=%d" % (stage, reviewer, status, asked, 1 if status == "answered" else 0)


def refused_in(log_text):
    return any(REFUSAL.search(l) for l in log_text.splitlines()[-20:])


def _diff(worktree, base):
    names = subprocess.run(["git", "-C", worktree, "diff", "--name-only", base, "--"], capture_output=True, text=True,
                           encoding="utf-8", errors="replace").stdout.split()
    keep = [n for n in names if not (P.matches(n, SECRET_GLOBS) or P.matches("x/" + n, SECRET_GLOBS))]
    if not keep:
        return "", len(names) - len(keep)
    out = subprocess.run(["git", "-C", worktree, "diff", base, "--"] + keep, capture_output=True, text=True,
                         encoding="utf-8", errors="replace").stdout
    return out, len(names) - len(keep)


def run(stage, binding, journal_path, folder, config, lane_check=None, codex=None, runner=subprocess.run, say=None):
    """stage is argue or hunt. Returns (exit code, the SEAT line). config is factory.json's "reviewer" block:
    {"model": <id>, "effort": <effort>, "argue_timeout": 600, "hunt_timeout": 900}. A reviewer not ready stops the call
    first, before the spec is checked or argued: say(<one plain line naming the setup step to finish>), then not-asked."""
    reviewer = "codex"
    os.makedirs(folder, exist_ok=True)
    log = os.path.join(folder, "%s-codex.log" % stage)

    def close(status, asked, code, why=""):
        line = seat_line(stage, reviewer, status, asked)
        with open(log, "a", encoding="utf-8") as f:
            f.write((why + "\n" if why else "") + line + "\n")
        journal.seat(journal_path, stage, reviewer, status, asked, answer=answer if status == "answered" else None)
        return code, line

    answer = os.path.join(folder, ANSWERS[stage])
    wt = binding["worktree"]
    spec = os.path.join(wt, *binding.get("spec", "specs/F/tasks/%d/SPEC.md" % binding["item"]).split("/"))
    with open(log, "w", encoding="utf-8") as f:
        f.write("%s of item %s\n" % (stage, binding["item"]))
    binary, why = _ready(config, codex)
    if not binary:
        if say:
            say("stopped: %s — the spec is not %s and the code gate stays closed until it is" % (
                why, "argued" if stage == "argue" else "hunted"))
        return close("not-asked", 0, 1, why)
    if stage == "argue":
        failures = lane_check(spec, wt) if lane_check else None
        if failures is None or failures:
            why = "the lane spec does not pass: no model asked" if failures else "the lane spec could not be read: no model asked"
            with open(log, "a", encoding="utf-8") as f:
                f.write("".join("FAIL %s\n" % x for x in failures or []) + "exit=1\n")
            return close("not-asked", 0, 1, why)
    if any(s["stage"] == stage and s["reviewer"] == reviewer and s["status"] == "refused"
           for s in journal.state(journal_path)["seats"]):
        return close("not-asked", 0, 1, "the reviewer refused earlier in this run (balance or quota): not asked again")
    if not os.path.isfile(spec):
        return close("not-asked", 0, 1, "no spec at %s" % spec)
    with open(spec, encoding="utf-8") as f:
        spec_text = f.read()
    if stage == "argue":
        with open(PROMPTS[stage], encoding="utf-8") as f:
            prompt = f.read()
        message = ("Below are two documents. First the SPEC, then the REVIEW PROMPT. Do exactly what the review prompt says about "
                   "the spec. Do not write any file: your findings go in your final message.\n\n=== SPEC ===\n%s\n\n"
                   "=== REVIEW PROMPT ===\n%s\n\nRespond in English.\n" % (spec_text, prompt))
    else:
        message = _hunt_message(wt, binding["base_sha"], spec_text)
        if message is None:
            return close("not-asked", 0, 1, "no change to hunt against %s" % binding["base_sha"][:12])
    return close(*_ask(stage, binary, message, wt, folder, config, runner))


def _ready(config, codex):
    """(the codex binary, None), or (None, why the reviewer cannot be asked and the setup step to finish): installed, signed
    in, the model and effort named. No model is asked here: the ping is setup's and doctor's."""
    ready, binary, found, fix = reviewer_state(config, codex, pinged=False, pinned=False)
    return (binary, None) if ready else (None, "%s: %s" % (found, fix))


def _hunt_message(worktree, base, spec_text):
    """The hunt's one message: the prompt, the spec, the diff against base with every secret file left out; None when no
    change is left to hunt."""
    with open(PROMPTS["hunt"], encoding="utf-8") as f:
        prompt = f.read()
    diff, left_out = _diff(worktree, base)
    if not diff.strip():
        return None
    return ("Below are three documents: the HUNT PROMPT, the SPEC the code was written from, and the DIFF of the change "
            "(%d secret file(s) left out). Do exactly what the hunt prompt says. Do not write any file: your findings go "
            "in your final message.\n\n=== HUNT PROMPT ===\n%s\n\n=== SPEC ===\n%s\n\n=== DIFF ===\n%s\n\n"
            "Respond in English.\n" % (left_out, prompt, spec_text, diff))


def hunt_pr(worktree, base, spec_text, folder, config, codex=None, runner=subprocess.run):
    """The hunt of a pull request on the lead's PC (factory review-pr): the same message and the same call as a task's hunt,
    with the task's and the story's acceptance standing in for the spec. Nothing goes to a journal: the review's packet
    records the SEAT line. Returns (status, the SEAT line)."""
    os.makedirs(folder, exist_ok=True)
    log = os.path.join(folder, "hunt-codex.log")
    with open(log, "w", encoding="utf-8") as f:
        f.write("hunt of a pull request against %s\n" % base[:12])
    binary, why = _ready(config, codex)
    if binary:
        message = _hunt_message(worktree, base, spec_text)
        if message is None:
            status, asked, why = "not-asked", 0, "no change to hunt against %s" % base[:12]
        else:
            status, asked, _, why = _ask("hunt", binary, message, worktree, folder, config, runner)
    else:
        status, asked = "not-asked", 0
    line = seat_line("hunt", "codex", status, asked)
    with open(log, "a", encoding="utf-8") as f:
        f.write((why + "\n" if why else "") + line + "\n")
    return status, line


def _ask(stage, binary, message, wt, folder, config, runner):
    """One Codex call: (status, asked, exit code, why). The answer is ANSWERS[stage] in folder; the log is <stage>-codex.log."""
    log = os.path.join(folder, "%s-codex.log" % stage)
    answer = os.path.join(folder, ANSWERS[stage])
    prompt_file = os.path.join(folder, "%s-codex-prompt.txt" % stage)
    with open(prompt_file, "w", encoding="utf-8") as f:
        f.write(message)
    timeout = int(config.get("%s_timeout" % stage) or (600 if stage == "argue" else 900))
    cmd = [binary, "exec", "-C", wt] + _flags(config) + ["-o", answer, "-"]
    if os.path.exists(answer):
        os.remove(answer)
    try:
        with open(prompt_file, "rb") as stdin, open(log, "ab") as out:
            r = runner(cmd, stdin=stdin, stdout=out, stderr=subprocess.STDOUT, timeout=timeout)
        code = r.returncode
    except subprocess.TimeoutExpired:
        return "silent", 1, 1, "no answer in %d s" % timeout
    with open(log, encoding="utf-8", errors="replace") as f:
        text = f.read()
    got = os.path.isfile(answer) and os.path.getsize(answer) > 0
    if not got and refused_in(text):
        return "refused", 1, 1, "the reviewer refused (balance, quota or rate): not asked again in this run"
    if not got:
        return "silent", 1, 1, "codex exit=%s and no answer file" % code
    with open(answer, encoding="utf-8", errors="replace") as f:
        if "read-only sandbox" in f.read() and os.path.getsize(answer) < 400:
            return "silent", 1, 1, "the answer is only the read-only sandbox's refusal: findings were asked in a file"
    return "answered", 1, 0, ""
