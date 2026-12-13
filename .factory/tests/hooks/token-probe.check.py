"""a work item (lane 344): the check of token_probe.py and of the kit's stop on a refused token — python -I token-probe.check.py tools/hooks.

token_probe.py is loaded as a module with its seams replaced — the remote, the credential, the two requests and the clock — so no request
leaves the PC and no real credential is read; its cache and its warned folder live in a scratch work root of this check's own (KIT_WORK). T1 the
states of the two requests' statuses, T2 the cache, T5 an exception inside the probe, then the real send over a stand-in opener (no
redirect followed, the token only in its header), the real credential's read over a stand-in subprocess, the command line's exits, and
One line per case, PASS or FAIL; exit 1 when any fails.
"""
import base64, datetime, hashlib, importlib.util, io, json, os, shutil, subprocess, sys, tempfile, threading, urllib.error, urllib.request

sys.dont_write_bytecode = True
sys.stdout.reconfigure(encoding="utf-8")
P = os.path.abspath(sys.argv[1])
SCRATCH = tempfile.mkdtemp(prefix="token-probe-check-")
ROOT = os.path.join(SCRATCH, "work-root")
os.environ["KIT_WORK"] = ROOT
os.environ.pop("KIT_TOKEN_STATE", None)
TOKEN = "the-stubs-token-text-which-no-file-or-reason-may-ever-hold"
OTHER_TOKEN = "another-token-text"
REMOTE = "https://ExampleOrg@dev.azure.com/ExampleOrg/Project/_git/Project"
GATE_A = "https://dev.azure.com/ExampleOrg/Project/_apis/wit/workitemtypes/Claude?api-version=7.1"
GATE_B = "https://dev.azure.com/ExampleOrg/Project/_apis/wit/workitems/$Claude?validateOnly=true&api-version=7.1"
SCOPE = "Work Items: Read & write"
failed = 0


def check(name, ok, detail=""):
    global failed
    print(f"{'PASS' if ok else 'FAIL'} {name}{'' if ok else ' — ' + str(detail)[:400]}")
    failed += 0 if ok else 1


def load():
    spec = importlib.util.spec_from_file_location("token_probe", os.path.join(P, "token_probe.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def forbidden(*_args, **_kw):
    raise AssertionError("this seam must not be reached")


class Wire:
    """The two requests' answers, a status or an exception, and the calls made."""
    def __init__(self, *answers):
        self.answers, self.calls = list(answers), []

    def __call__(self, method, url, secret, body, seconds):
        self.calls.append((method, url, secret, body, seconds))
        answer = self.answers.pop(0)
        if isinstance(answer, BaseException): raise answer
        return answer


def clear_cache():
    shutil.rmtree(ROOT, ignore_errors=True)


def probe_over(wire, remote=REMOTE, token=TOKEN):
    module = load()
    module.origin = lambda: remote
    module.credential = lambda user: token
    module.send = wire
    return module


def state_of(*answers):
    clear_cache()
    wire = Wire(*answers)
    state, reason = probe_over(wire).answer()
    return state, reason, wire.calls


REFUSED_STATUSES = (401, 403, 203, 302)

# ---- P-root and its kin: the work root is KIT_WORK when absolute, else <primary checkout>/../work, read from .git without git
# They run first: the work root is what every later case's cache stands on, and a baseline run of this file (a fail-first proof)
# must reach them even when a later case stops it (verify r1).
def layout_in(base, layout):
    """The folder holding a fixture's .git, made under <base>: the shapes A1 reads (a .git folder, a gitdir pointer, absolute or
    relative) and those that name no primary."""
    def lane_pointing_at(text):
        holder = os.path.join(base, "lanes", "L7"); os.makedirs(holder)
        with open(os.path.join(holder, ".git"), "wb") as pointer: pointer.write(text if isinstance(text, bytes) else text.encode("utf-8"))
        return holder
    if layout == "primary":
        holder = os.path.join(base, "repo"); os.makedirs(os.path.join(holder, ".git")); return holder
    if layout == "linked":
        return lane_pointing_at("gitdir: " + os.path.join(base, "repo", ".git", "worktrees", "L7").replace("\\", "/") + "\n")
    if layout == "relative":   # git's relative form, resolved against the folder that holds the .git file
        return lane_pointing_at("gitdir: ../../repo/.git/worktrees/L7\n")
    if layout == "upper":   # differs from the linked pointer only in the case of .git and worktrees
        return lane_pointing_at("gitdir: " + base.replace("\\", "/") + "/repo/.GIT/WORKTREES/L7\n")
    if layout == "module":   # a gitdir that is no worktree's (a submodule's): no pointer
        return lane_pointing_at("gitdir: " + base.replace("\\", "/") + "/repo/.git/modules/L7\n")
    if layout == "nul":   # a .git file whose gitdir line holds a NUL: no pointer (A1), as WorkRoot.cs answers
        return lane_pointing_at("gitdir: " + base.replace("\\", "/") + "/p\0x/.git/worktrees/L7\n")
    if layout == "corrupt":   # a .git file that is not UTF-8: no pointer
        return lane_pointing_at(b"\xff\xfegitdir: x\n")
    holder = os.path.join(base, "plain"); os.makedirs(holder); return holder


def kit_in(holder, names=("token_probe.py", "git_pointer.py")):
    """<holder>/tools/hooks holding the named kit files, copied as the repository has them."""
    folder = os.path.join(holder, ".factory", "tools", "hooks"); os.makedirs(folder)
    for name in names: shutil.copy(os.path.join(P, name), folder)
    if "command_guard.py" in names:   # the guard reads its rules from <kit>/tools/guards/command-rules.json
        guards = os.path.join(holder, ".factory", "tools", "guards"); os.makedirs(guards)
        shutil.copy(os.path.join(os.path.dirname(P), "guards", "command-rules.json"), guards)
    return folder


def data_folder_of(layout, given=None):
    base = tempfile.mkdtemp(prefix="token-probe-root-")
    try:
        folder = kit_in(layout_in(base, layout))
        spec =importlib.util.spec_from_file_location("token_probe_copy", os.path.join(folder, "token_probe.py"))
        module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
        saved = os.environ.pop("KIT_WORK", None)
        if given is not None: os.environ["KIT_WORK"] = given
        try:
            return os.path.normcase(os.path.normpath(module.data_folder())), os.path.normcase(os.path.normpath(os.path.join(base, "work"))), os.path.normcase(os.path.join(folder, "token_probe.py"))
        finally:
            os.environ.pop("KIT_WORK", None)
            if saved is not None: os.environ["KIT_WORK"] = saved
    finally:
        shutil.rmtree(base, ignore_errors=True)


got, want, _ = data_folder_of("primary")
check("P-root a checkout with a .git folder and no KIT_WORK: <checkout>/../work", got == want, (got, want))
got, want, _ = data_folder_of("linked")
check("P-linked a lane worktree whose .git file names the primary: the primary's <checkout>/../work", got == want, (got, want))
got, want, _ = data_folder_of("primary", ROOT)
check("P-override an absolute KIT_WORK wins", got == os.path.normcase(os.path.normpath(ROOT)), (got, ROOT))
for label, value in (("P-blank", "  "), ("P-relative", "rel/root"), ("P-unc", "\\\\server\\share\\w"), ("P-unc-slashes", "//server/share/w")):
    got, want, _ = data_folder_of("primary", value)
    check(f"{label} a KIT_WORK of {value!r} is unset: <checkout>/../work", got == want, (got, want))
got, want, _ = data_folder_of("primary", "/f/Project/work")
check("P-windows-posix Git Bash's /f/… spelling is not absolute on Windows (and is on POSIX)", (got == want) if os.name == "nt" else (got == os.path.normcase("/f/Project/work")), (got, want))
got, _, held = data_folder_of("plain")
check("P-none no checkout and no KIT_WORK: a path under the module's own file, never a folder", got == os.path.normcase(os.path.normpath(os.path.join(held, "no-work-root"))), (got, held))
try:
    got, _, held = data_folder_of("corrupt")
    good = got == os.path.normcase(os.path.normpath(os.path.join(held, "no-work-root")))
except Exception as error:   # the defect itself: the probe failing on the pointer
    got, held, good = f"{type(error).__name__}: {error}"[:160], "", False
check("P-corrupt a .git file that is not UTF-8 is no pointer: no checkout, the path under the module's own file, and no failure", good, (got, held))
try:
    got, _, held = data_folder_of("nul")
    good = got == os.path.normcase(os.path.normpath(os.path.join(held, "no-work-root")))
except Exception as error:   # a failure on the pointer is the defect too
    got, held, good = f"{type(error).__name__}: {error}"[:160], "", False
check("P-nul a .git file whose gitdir line holds a NUL names no primary: the path under the module's own file, and no failure", good, (got, held))

# ---- T7 (A26): the hook and the probe read A1's primary one way, so they answer alike over the same .git of every shape — the pointer
# that differs only in case included. Each is a copy in <fixture>/tools/hooks; the hook's answer is its DISCOVERED (its source run in
# a child with an empty call, which it refuses), turned into the work root the probe would derive from it; the probe's is its work root
# with no KIT_WORK.
GUARD_KIT = ("command_guard.py", "token_probe.py", "git_pointer.py")
HOOK_DISCOVERY = (
    "import io, json, sys\n"
    "path = sys.argv[1]; sys.stdin, sys.stdout = io.TextIOWrapper(io.BytesIO(b'')), io.StringIO()\n"
    "found = {'__file__': path, '__name__': 'command_guard_copy'}\n"
    "try: exec(compile(open(path, encoding='utf-8').read(), path, 'exec'), found)\n"
    "except SystemExit: pass\n"
    "sys.__stdout__.write(json.dumps(found['DISCOVERED']))\n")


def hook_and_probe(layout):
    """(the work root the hook's primary gives, the probe's work root), both case-folded and normalised; a failure of either is its text."""
    base = tempfile.mkdtemp(prefix="token-probe-both-")
    try:
        folder = kit_in(layout_in(base, layout), GUARD_KIT)
        held = os.path.join(folder, "token_probe.py")
        fallback = os.path.normcase(os.path.normpath(os.path.join(held, "no-work-root")))
        run = subprocess.run([sys.executable, "-I", "-c", HOOK_DISCOVERY, os.path.join(folder, "command_guard.py")], capture_output=True, text=True, encoding="utf-8")
        if run.returncode != 0: return f"hook exit {run.returncode}: {run.stderr.strip()[-200:]}", None
        primary = json.loads(run.stdout)   # the hook's DISCOVERED: a folder or null
        hook = os.path.normcase(os.path.normpath(os.path.join(os.path.dirname(primary), "work"))) if primary else fallback
        spec = importlib.util.spec_from_file_location("token_probe_both", held)
        module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
        saved = os.environ.pop("KIT_WORK", None)
        try:
            return hook, os.path.normcase(os.path.normpath(module.data_folder()))
        finally:
            if saved is not None: os.environ["KIT_WORK"] = saved
    finally:
        shutil.rmtree(base, ignore_errors=True)


apart = {}
for layout in ("primary", "linked", "relative", "upper", "module", "nul", "corrupt", "plain"):
    try:
        hook, probe = hook_and_probe(layout)
    except Exception as error:   # a failure of either reader on the pointer is a disagreement too
        hook, probe = f"{type(error).__name__}: {error}"[:160], None
    if hook != probe: apart[layout] = (hook, probe)
check("T7 the hook's primary and the probe's work root agree over the same .git of every shape: a folder, an absolute and a relative "
      "pointer, one differing only in case (.GIT/WORKTREES), a submodule's, a NUL, not UTF-8, none", not apart, apart)

# ---- T8 (A26): git_pointer.primary_of itself, the one place of A1's rule — what each shape names, the path untouched by case-folding
spec = importlib.util.spec_from_file_location("git_pointer_direct", os.path.join(P, "git_pointer.py"))
pointer_module = importlib.util.module_from_spec(spec); spec.loader.exec_module(pointer_module)
wrong = {}
for layout, named in (("primary", "repo"), ("linked", "repo"), ("relative", "repo"), ("upper", None), ("module", None), ("nul", None), ("corrupt", None), ("plain", None)):
    base = tempfile.mkdtemp(prefix="git-pointer-")
    try:
        holder = layout_in(base, layout)
        got, want = pointer_module.primary_of(holder), named and os.path.normpath(os.path.join(base, named))
        if got != want: wrong[layout] = (got, want)
    except Exception as error:   # primary_of never fails on a pointer
        wrong[layout] = f"{type(error).__name__}: {error}"[:160]
    finally:
        shutil.rmtree(base, ignore_errors=True)
check("T8 git_pointer.primary_of: a .git folder names its folder, an absolute or relative worktree pointer its primary (as built, never "
      "case-folded); .GIT/WORKTREES, a submodule's gitdir, a NUL, not UTF-8 and no .git name none, with no failure", not wrong, wrong)

# ---- T1: each status maps as R3 and A3 say
state, reason, calls = state_of(200, 200)
check("T1 200+200 is ok", state == "ok" and len(calls) == 2, (state, reason, calls))
check("T1 request (a) is the GET of the type, (b) the validateOnly POST of one title", calls[0][:2] == ("GET", GATE_A) and calls[1][:2] == ("POST", GATE_B)
      and json.loads(calls[1][3]) == [{"op": "add", "path": "/fields/System.Title", "value": "token probe"}] and calls[0][3] is None and calls[0][4] == 4 and calls[1][4] == 4, calls)
for status in REFUSED_STATUSES:
    state, reason, calls = state_of(status)
    check(f"T1 {status} on (a) is refused, (b) not asked, the reason naming (a) and the scope", state == "refused" and len(calls) == 1 and "(a)" in reason and SCOPE in reason and TOKEN not in reason, (state, reason, calls))
    state, reason, calls = state_of(200, status)
    check(f"T1 200+{status} is refused, the reason naming (b) and the scope", state == "refused" and len(calls) == 2 and "(b)" in reason and SCOPE in reason and TOKEN not in reason, (state, reason, calls))
state, reason, calls = state_of(500, 403)
check("T1 (A3) 500+403 is refused with both asked, the reason naming (b)", state == "refused" and len(calls) == 2 and "(b)" in reason and "(a)" not in reason, (state, reason, calls))
for name, first, second in (("200+500", 200, 500), ("500+200", 500, 200), ("429+200", 429, 200), ("200+429", 200, 429), ("200+503", 200, 503),
                            ("a refused connection then 200", ConnectionRefusedError(), 200), ("200 then no answer in time", 200, TimeoutError()),
                            ("a refused connection twice", ConnectionRefusedError(), ConnectionRefusedError()), ("an answer no rule names", 418, 200)):
    state, reason, calls = state_of(first, second)
    check(f"T1 {name} is silent, with both asked", state == "silent" and len(calls) == 2 and TOKEN not in reason, (state, reason, calls))
for name, first, second in (("404 on (a)", 404, 200), ("400 on (b)", 200, 400), ("404 on (a) and 400 on (b)", 404, 400)):
    state, reason, calls = state_of(first, second)
    check(f"T1 {name} is silent, the reason naming Boards setup", state == "silent" and "Boards setup" in reason, (state, reason, calls))
state, reason, calls = state_of(404, 403)
check("T1 (A3) refused overrides the project's lacking the type: 404+403 is refused", state == "refused" and "(b)" in reason, (state, reason))

clear_cache()
wire = Wire()
state, reason = probe_over(wire, token=None).answer()
check("T1 no credential at all is refused with no request, the reason naming the scope", state == "refused" and wire.calls == [] and SCOPE in reason, (state, reason, wire.calls))
for name, remote in (("a GitHub remote", "https://github.com/someone/Project.git"), ("an absent origin", None), ("an ssh remote", "git@ssh.dev.azure.com:v3/ExampleOrg/Project/Project")):
    clear_cache()
    module = load()
    module.origin, module.credential, module.send = (lambda r=remote: r), forbidden, forbidden
    state, reason = module.answer()
    check(f"T1 {name} is not-azure, with no credential read and no request", state == "not-azure", (state, reason))
clear_cache()
module = load()
module.origin, module.credential, module.send = (lambda: "https://dev.azure.com/ExampleOrg/_git/Project"), forbidden, forbidden
state, reason = module.answer()
check("T1 a dev.azure.com remote of a form the kit cannot read is silent, never not-azure, its reason naming no URL user", state == "silent" and "ExampleOrg" not in reason, (state, reason))

# ---- the stand-in (R5)
for name in ("ok", "refused", "silent", "not-azure"):
    os.environ["KIT_TOKEN_STATE"] = name
    module = load()
    module.origin, module.credential, module.send = forbidden, forbidden, forbidden
    check(f"R5 KIT_TOKEN_STATE={name} answers it with no credential read and no request", module.answer()[0] == name)
    os.environ.pop("KIT_TOKEN_STATE")
os.environ["KIT_TOKEN_STATE"] = "maybe"
clear_cache()
check("R5 a value that names no state is no stand-in", probe_over(Wire(200, 200)).answer()[0] == "ok")
os.environ.pop("KIT_TOKEN_STATE")

# ---- T2: the cache
START = datetime.datetime(2026, 11, 5, 8, 0, 0, tzinfo=datetime.timezone.utc)
CACHE = os.path.join(ROOT, "token-check.json")


def timed(wire, minutes=0, seconds=0, token=TOKEN, remote=REMOTE, fresh=False):
    module = probe_over(wire, remote=remote, token=token)
    module.clock = lambda: START + datetime.timedelta(minutes=minutes, seconds=seconds)
    return module.answer(fresh=fresh)[0]


clear_cache()
timed(Wire(200, 200))
held = open(CACHE, encoding="utf-8").read()
kept = json.loads(held)
check("T2 the cache is one JSON object: state, reason, UTC time and the first 16 hex digits of the token's SHA-256, never the token",
      TOKEN not in held and kept["state"] == "ok" and kept["reason"] and kept["at"] == "2026-11-05T08:00:00Z" and kept["token"] == hashlib.sha256(TOKEN.encode()).hexdigest()[:16], held)
wire = Wire()
check("T2 an ok at 23 h 59 min is used, nothing asked", timed(wire, minutes=23 * 60 + 59) == "ok" and wire.calls == [], wire.calls)
wire = Wire(200, 200)
timed(wire, minutes=24 * 60 + 1)
check("T2 an ok at 24 h 1 min is asked again", len(wire.calls) == 2, wire.calls)
clear_cache(); timed(Wire(200, 200))
wire = Wire(200, 200)
timed(wire, token=OTHER_TOKEN)
check("T2 another token's digits are asked again at once", len(wire.calls) == 2 and OTHER_TOKEN not in open(CACHE, encoding="utf-8").read(), wire.calls)
clear_cache(); timed(Wire(200, 200))
wire = Wire(200, 200)
timed(wire, remote="https://dev.azure.com/Another/Project/_git/Repo")
check("T2 another remote is asked again at once", len(wire.calls) == 2, wire.calls)
clear_cache(); timed(Wire(403))
wire = Wire()
check("T2 a refused at 59 s is used", timed(wire, seconds=59) == "refused" and wire.calls == [], wire.calls)
wire = Wire(200, 200)
check("T2 a refused at 61 s is asked again", timed(wire, seconds=61) == "ok" and len(wire.calls) == 2, wire.calls)
clear_cache(); timed(Wire(500, 500))
wire = Wire()
check("T2 a silent at 599 s is used", timed(wire, seconds=599) == "silent" and wire.calls == [], wire.calls)
wire = Wire(200, 200)
check("T2 a silent at 601 s is asked again", timed(wire, seconds=601) == "ok" and len(wire.calls) == 2, wire.calls)
clear_cache(); timed(Wire(200, 200))
wire = Wire(403)
check("T2 asked afresh ignores a standing ok and rewrites the cache", timed(wire, fresh=True) == "refused" and wire.calls and json.load(open(CACHE, encoding="utf-8"))["state"] == "refused", wire.calls)
wire = Wire(200, 200)
timed(wire, minutes=-5)
check("T2 an answer dated in the future counts for nothing", len(wire.calls) == 2, wire.calls)
open(CACHE, "w", encoding="utf-8").write("{ not json")
check("T2 a cache that cannot be read is no cache, and no failure", timed(Wire(200, 200)) == "ok")
clear_cache()
os.makedirs(SCRATCH, exist_ok=True)
open(os.path.dirname(CACHE), "w").close()   # the work root is a file: nothing can be written under it
check("T2 a cache that cannot be written is no cache, and no failure", timed(Wire(200, 200)) == "ok")
os.remove(os.path.dirname(CACHE))
os.makedirs(os.path.dirname(CACHE), exist_ok=True)
leftovers = [n for n in os.listdir(os.path.dirname(CACHE)) if n.endswith(".tmp")]
timed(Wire(200, 200))
check("T2 a write leaves no temporary file", leftovers == [] and [n for n in os.listdir(os.path.dirname(CACHE)) if n.endswith(".tmp")] == [])

# ---- T5: an exception inside the probe is silent
module = probe_over(Wire())


def broken(*_a):
    raise RuntimeError(TOKEN)


clear_cache()
module.credential = broken
state, reason = module.answer()
check("T5 an exception reading the credential is silent, its message never in the reason", state == "silent" and TOKEN not in reason, (state, reason))
module = load()
module.origin = broken
state, reason = module.answer()
check("T5 an exception reading the remote is silent", state == "silent" and TOKEN not in reason, (state, reason))
module = probe_over(Wire(200, 200))
module.digest = broken
state, reason = module.answer()
check("T5 an exception in the cache's own code is silent", state == "silent" and TOKEN not in reason, (state, reason))
clear_cache()
module = probe_over(lambda *_a: threading.Event().wait(30))
module.REQUEST_SECONDS = 0.05
state, reason = module.answer()
check("R2 a request past its time is silent, its thread left behind", state == "silent", (state, reason))
module = load()
module.WHOLE_SECONDS = 0.05
module.origin = lambda: threading.Event().wait(30)
check("R8 the whole probe past its time is silent, so the hook's own timeout never blocks a session", module.answer()[0] == "silent")


def cannot_list(_folder):
    raise PermissionError("denied")


module = load()
real_listdir = os.listdir
os.listdir = cannot_list
try:
    said = module.first_warning("a-folder-that-cannot-be-listed")
except OSError as error:
    said = error
finally:
    os.listdir = real_listdir
check("R8 a warned folder that cannot be listed still warns the session's first call", said is True, said)

# ---- the real send, over a stand-in opener: the redirect not followed, the token only in its header
module = load()
seen = {}


class Opener:
    def __init__(self, handler): self.handler = handler
    def open(self, request, timeout=None):
        seen.update(request=request, timeout=timeout)
        answer = seen.get("answer", 200)
        if answer != 200: raise urllib.error.HTTPError(request.full_url, answer, "refused", {}, io.BytesIO(b""))
        return Answer()


class Answer:
    status = 203
    def __enter__(self): return self
    def __exit__(self, *_a): return False


real_build = urllib.request.build_opener
urllib.request.build_opener = lambda handler: seen.setdefault("opener", Opener(handler))
try:
    status = module.send("POST", GATE_B, TOKEN, b"[]", 4)
    request = seen["request"]
    check("R2 send answers 203 as it came, a 203 being no error", status == 203, status)
    check("R2 the token travels only in its Basic header", request.get_header("Authorization") == "Basic " + base64.b64encode((":" + TOKEN).encode()).decode()
          and TOKEN not in request.full_url and request.get_method() == "POST" and seen["timeout"] == 4, request.headers)
    check("R2 the POST's content type is application/json-patch+json", request.get_header("Content-type") == "application/json-patch+json", request.headers)
    check("R3 no redirect is followed, so the token never travels to where a Location points", seen["opener"].handler.redirect_request(request, None, 302, "Found", {}, "https://elsewhere.test/") is None)
    seen["answer"] = 302
    check("R3 a 302 is answered as its status", module.send("GET", GATE_A, TOKEN, None, 4) == 302)
finally:
    urllib.request.build_opener = real_build

# ---- the real credential's read, over a stand-in subprocess: no prompt, the token's line read
module = load()
runs = []


class Ran:
    def __init__(self, code, out): self.returncode, self.stdout = code, out


module.subprocess = type("S", (), {"run": staticmethod(lambda command, **kw: runs.append((command, kw)) or Ran(0, f"protocol=https\nhost=dev.azure.com\nusername=x\npassword={TOKEN}\n")), "CREATE_NO_WINDOW": 0})
check("R1 the credential is read from git credential fill", module.credential("ExampleOrg") == TOKEN and runs[0][0][-2:] == ["credential", "fill"], runs)
env = runs[0][1]["env"]
check("R1 it never opens a prompt: GIT_TERMINAL_PROMPT=0 and GCM_INTERACTIVE=never, 5 s", env["GIT_TERMINAL_PROMPT"] == "0" and env["GCM_INTERACTIVE"] == "never" and runs[0][1]["timeout"] == 5, runs[0][1].get("timeout"))
check("R1 it asks for the remote's user at dev.azure.com", runs[0][1]["input"] == "protocol=https\nhost=dev.azure.com\nusername=ExampleOrg\n\n", runs[0][1]["input"])
module.subprocess = type("S", (), {"run": staticmethod(lambda command, **kw: Ran(128, "")), "CREATE_NO_WINDOW": 0})
check("R3 git holding no credential is no credential", module.credential(None) is None)

# ---- the command line (R5): the state and the reason, and its exit
for name, code in (("ok", 0), ("not-azure", 0), ("refused", 3), ("silent", 4)):
    run = subprocess.run([sys.executable, "-I", os.path.join(P, "token_probe.py")], capture_output=True, text=True, encoding="utf-8", env=dict(os.environ, KIT_TOKEN_STATE=name))
    check(f"R5 the command line prints {name} and its reason, and exits {code}", run.returncode == code and run.stdout.startswith(name + ": "), (run.returncode, run.stdout, run.stderr))

shutil.rmtree(SCRATCH, ignore_errors=True)
sys.exit(1 if failed else 0)
