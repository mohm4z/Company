"""token_probe.py — whether Azure accepts this PC's token for the kit's work (a work item, the lead 2026-11-05: a developer's commit named lanes and
a gate while Azure held no item of his, because every refused write passed silently; «a refused token stops everything except reading»).

Answers one of four states, with a reason, standard library only — the hook command_guard.py imports it on every tool call, and `dotnet run`
of Boards takes seconds and needs a build:
- ok         both requests answered 200;
- refused    no credential at all, or a 401, 403, 203 or 302 (Azure's sign-in answer to a bad token) on either;
- silent     no answer in time, a connection failure, a 5xx or a 429 — or the project lacking the type «Claude» (a 404 on the first, a 400 on the
             second), which is `Boards setup`'s and not the developer's token — or anything unexpected in this file: the hook's
             onFailure «block» would otherwise stop every session on every PC for a defect of ours;
- not-azure  origin is absent or is not dev.azure.com: nothing is asked and nothing is blocked.
Refused overrides silent and silent overrides ok. The second request is skipped only when the first is refused.

The two requests, 4 s each, one attempt, as AzureBoardsClient sends them (the token as Basic, no redirect followed): a GET of the type, and a
POST with validateOnly=true, which creates nothing. The token is held in one variable: never printed, logged, written or on a command line.

The answer is kept in <work root>/token-check.json — the state, the reason, the UTC time and the first 16 hex digits of the
token's SHA-256 — and counts only for the same digits and the same remote, for LIFETIMES. A file that cannot be read or written is no cache.

python tools/hooks/token_probe.py asks afresh, prints the state and the reason, and exits 0 for ok and not-azure, 3 for refused, 4 for
silent. KIT_TOKEN_STATE set to one of the four states answers it with no credential read and no request: the kit's checks' stand-in.
"""
import datetime, hashlib, json, os, re, subprocess, sys, threading
from urllib.parse import unquote

HERE = os.path.dirname(os.path.abspath(__file__))
sys.dont_write_bytecode = True   # git_pointer.py is loaded from source, run alone or by the hook: no __pycache__ is left in the kit (R8)
if HERE not in sys.path: sys.path.insert(0, HERE)   # found beside this file, under python -I too
import git_pointer

STATES = ("ok", "refused", "silent", "not-azure")
STAND_IN = "KIT_TOKEN_STATE"
EXITS = {"ok": 0, "not-azure": 0, "refused": 3, "silent": 4}
LIFETIMES = {"ok": datetime.timedelta(hours=24), "refused": datetime.timedelta(seconds=60), "silent": datetime.timedelta(seconds=600)}
MANIFEST = os.path.join(os.path.dirname(HERE), "dev-pc", "dev-pc.manifest.json")


def listed_scope(area="Work Items"):
    """The developer's scope for <area> from the one list (dev-pc.manifest.json «tokenScopes», item 30), or the area alone when
    the list cannot be read: a hook never fails on it."""
    try:
        with open(MANIFEST, encoding="utf-8") as f:
            for entry in json.load(f)["tokenScopes"]["developer"]:
                if entry["scope"].split(":", 1)[0].strip() == area: return entry["scope"]
    except Exception:
        pass
    return area


SCOPE = listed_scope()
ASK_AGAIN = "python tools/hooks/token_probe.py"
REFUSED_STATUSES = (401, 403, 203, 302)
REMOTE_SECONDS, CREDENTIAL_SECONDS, REQUEST_SECONDS = 1, 5, 4
# Under the hook's 15 s (.claude/settings.json), whose timeout would block the call: the three steps above fit inside it, two requests included.
WHOLE_SECONDS = 14
WARNED_KEEP = datetime.timedelta(days=7)
AT = "%Y-%m-%dT%H:%M:%SZ"
# The one form the kit reads (tools/factory, AzureBoardsOptions); asked here with a time limit, so a silent Azure never hangs the hook.
AZURE_REMOTE = re.compile(r"https://(?:(?P<user>[^@/:]+)(?::[^@/]*)?@)?dev\.azure\.com/(?P<org>[^/]+)/(?P<project>[^/]+)/_git/[^/]+?(?:\.git)?/?")
AZURE_HOST = re.compile(r"https?://(?:[^@/]*@)?dev\.azure\.com(?:[:/]|$)", re.I)
HIDDEN_WINDOW = {"creationflags": getattr(subprocess, "CREATE_NO_WINDOW", 0)}   # a hook runs on every tool call: no console window of git's may flash
REQUESTS = {"a": "(a) قراءة النوع Claude", "b": "(b) كتابة عنصر من النوع Claude بلا إنشائه"}
TITLE_ONLY = json.dumps([{"op": "add", "path": "/fields/System.Title", "value": "token probe"}]).encode("utf-8")


def clock():
    return datetime.datetime.now(datetime.timezone.utc)


def within(seconds, work):
    """work() in a thread of its own, its answer or its exception; past the time a TimeoutError, the thread left behind: a name that does not
    resolve, or a credential manager holding git's pipes, outlasts any timeout the call itself takes."""
    done = {}

    def run():
        try:
            done["answer"] = work()
        except Exception as error:
            done["error"] = error

    worker = threading.Thread(target=run, daemon=True)
    worker.start()
    worker.join(seconds)
    if worker.is_alive(): raise TimeoutError()
    if "error" in done: raise done["error"]
    return done.get("answer")


def origin():
    """The checkout's origin remote, or None when it has none."""
    run = subprocess.run(["git", "-C", HERE, "remote", "get-url", "origin"], capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=REMOTE_SECONDS, **HIDDEN_WINDOW)
    return run.stdout.strip() if run.returncode == 0 else None


def credential(user):
    """The token git holds for dev.azure.com — the one a push uses, asked as tools/factory asks and with no prompt — or None when it holds none."""
    question = "protocol=https\nhost=dev.azure.com\n" + (f"username={user}\n" if user else "") + "\n"
    quiet = dict(os.environ, GIT_TERMINAL_PROMPT="0", GCM_INTERACTIVE="never", GIT_ASKPASS="", SSH_ASKPASS="")
    run = subprocess.run(["git", "-C", HERE, "credential", "fill"], input=question, capture_output=True, text=True, encoding="utf-8", errors="replace",
                         env=quiet, timeout=CREDENTIAL_SECONDS, **HIDDEN_WINDOW)
    if run.returncode != 0: return None
    secret = next((line[len("password="):] for line in run.stdout.splitlines() if line.startswith("password=")), "")
    return secret or None


def send(method, url, secret, body, seconds):
    """One request's status. No redirect is followed, so the token never travels to wherever a Location points, and a 302 is its answer."""
    import base64, urllib.error, urllib.request

    class NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *_args, **_kw):
            return None

    request = urllib.request.Request(url, data=body, method=method)
    request.add_header("Authorization", "Basic " + base64.b64encode((":" + secret).encode("utf-8")).decode("ascii"))
    request.add_header("Accept", "application/json")
    if body is not None: request.add_header("Content-Type", "application/json-patch+json")
    try:
        with urllib.request.build_opener(NoRedirect()).open(request, timeout=seconds) as answer:
            return answer.status
    except urllib.error.HTTPError as refusal:
        return refusal.code


def status_of(method, url, secret, body):
    """The request's status, or None when it had no answer."""
    try:
        return within(REQUEST_SECONDS, lambda: send(method, url, secret, body, REQUEST_SECONDS))
    except Exception:
        return None


def verdict(name, status, type_absent):
    """What one request's status says: its state and its reason."""
    what = REQUESTS[name]
    if status == 200: return "ok", ""
    if status in REFUSED_STATUSES: return "refused", f"رفض Azure {what} بـ HTTP {status}. الحل: صلاحية «{SCOPE}» في token هذا الجهاز."
    if status == type_absent: return "silent", f"أجاب Azure على {what} بـ HTTP {status}: المشروع لا يحمل النوع Claude، وهذا شأن Boards setup لا token المطوّر."
    if status is None: return "silent", f"لم يجب Azure على {what} في وقته."
    return "silent", f"أجاب Azure على {what} بـ HTTP {status}."


def ask(org, project, secret):
    """The two requests; refused overrides silent, silent overrides ok, and the second is skipped only when the first is refused."""
    base = f"https://dev.azure.com/{org}/{project}/_apis/wit/"
    first = verdict("a", status_of("GET", base + "workitemtypes/Claude?api-version=7.1", secret, None), 404)
    if first[0] == "refused": return first
    second = verdict("b", status_of("POST", base + "workitems/$Claude?validateOnly=true&api-version=7.1", secret, TITLE_ONLY), 400)
    if second[0] == "refused": return second
    if first[0] == "silent": return first
    if second[0] == "silent": return second
    return "ok", "قبل Azure الطلبين."


def is_absolute(path):
    """One rule for «absolute»: a drive letter, a colon and a backslash or
    slash on Windows; a slash and then a character other than a slash elsewhere. Checked before any normalisation, so a UNC path and
    Git Bash's /f/… spelling are not absolute."""
    return re.match(r"^[A-Za-z]:[\\/]", path) is not None if os.name == "nt" else re.match(r"^/[^/]", path) is not None


def data_folder():
    """The work root: KIT_WORK when it is an absolute path, else <primary checkout>/../work. With neither, a
    path under this file, which can never be a folder: nothing is read or written."""
    given = os.environ.get("KIT_WORK", "")
    if given.strip() and is_absolute(given):
        return given
    primary = git_pointer.primary_of(os.path.dirname(os.path.dirname(os.path.dirname(HERE))))   # A1's rule, read once (A26): the checkout above .factory/tools/hooks
    return os.path.join(os.path.dirname(primary), "work") if primary else os.path.join(os.path.abspath(__file__), "no-work-root")


def cache_file():
    return os.path.join(data_folder(), "token-check.json")


def digest(secret):
    return hashlib.sha256(secret.encode("utf-8")).hexdigest()[:16]


def cached(token, remote):
    """The answer kept for this token and this remote while its lifetime stands, or None."""
    try:
        with open(cache_file(), encoding="utf-8") as kept:
            line = json.load(kept)
        age = clock() - datetime.datetime.strptime(line["at"], AT).replace(tzinfo=datetime.timezone.utc)
        if line["token"] == token and line["remote"] == remote and datetime.timedelta(0) <= age < LIFETIMES[line["state"]]:
            return line["state"], line["reason"]
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        pass
    return None


def keep(state, reason, token, remote):
    """Written beside its place and moved onto it, so a hook reading at the same moment never sees half of it."""
    path = cache_file()
    written = f"{path}.{os.getpid()}.tmp"
    try:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(written, "w", encoding="utf-8") as out:
            json.dump({"state": state, "reason": reason, "at": clock().strftime(AT), "token": token, "remote": remote}, out, ensure_ascii=False)
        os.replace(written, path)
    except OSError:
        try:
            os.remove(written)
        except OSError:
            pass


def checked(fresh):
    remote = origin()
    found = AZURE_REMOTE.fullmatch(remote) if remote else None
    if not found:
        if remote and AZURE_HOST.match(remote): return "silent", "origin في dev.azure.com بصيغة لا تقرؤها أدوات Project، فلم يُفحص token."
        return "not-azure", "origin ليس في dev.azure.com: لا يُسأل شيء ولا يُمنع شيء."
    secret = credential(unquote(found["user"]) if found["user"] else None)
    if secret is None: return "refused", f"لا يحمل git أي credential لـ dev.azure.com. الحل: token بصلاحية «{SCOPE}»، يحفظه Git's credential manager."
    token, place = digest(secret), f"{found['org']}/{found['project']}"
    kept = None if fresh else cached(token, place)
    if kept: return kept
    state, reason = ask(found["org"], found["project"], secret)
    keep(state, reason, token, place)
    return state, reason


def answer(fresh=False):
    """The state and its reason; fresh asks whatever the cache holds. An exception here is silent, with its kind alone: its text could hold anything."""
    stood = os.environ.get(STAND_IN)
    if stood in STATES: return stood, f"{STAND_IN} يقف مكان الفحص."
    try:
        return within(WHOLE_SECONDS, lambda: checked(fresh))
    except Exception as error:
        return "silent", f"تعذّر فحص token ({type(error).__name__})."


def drop_old_markers(folder):
    try:
        names = os.listdir(folder)
    except OSError:
        return   # the session's marker is made: what cannot be listed is left to a later first warning
    for name in names:
        marker = os.path.join(folder, name)
        try:
            if clock().timestamp() - os.path.getmtime(marker) > WARNED_KEEP.total_seconds(): os.remove(marker)
        except OSError:
            pass   # another session's, gone or in use: the next first warning clears it


def first_warning(session):
    """Whether this is the session's first warning: one marker file per session, created once. A folder that cannot be written says no: at most once."""
    folder = os.path.join(data_folder(), "token-warned")
    try:
        os.makedirs(folder, exist_ok=True)
        os.close(os.open(os.path.join(folder, hashlib.sha256(str(session).encode("utf-8")).hexdigest()[:16]), os.O_CREAT | os.O_EXCL | os.O_WRONLY))
    except OSError:
        return False
    drop_old_markers(folder)
    return True


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    state_now, reason_now = answer(fresh=True)
    print(f"{state_now}: {reason_now}")
    sys.exit(EXITS[state_now])
