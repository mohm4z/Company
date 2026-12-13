"""Git helpers: the working tree's hash (untracked, non-ignored files included), the files a change touches, and the
repository lock that serialises worktree creation and merges on one PC."""
import contextlib
import json
import os
import socket
import subprocess
import tempfile
import time

LOCK_WAIT = {"worktree": 15 * 60, "merge": 60 * 60}
SNAPSHOT_TRIES = 3
NEVER_IN_A_SNAPSHOT = ["bin/", "obj/", "node_modules/"]   # build output and packages, even where .gitignore forgets them


class Locked(Exception):
    """The lock is held past its wait (exit 9): someone else is creating a worktree or merging."""


def git(args, cwd, env=None, check=True):
    r = subprocess.run(["git", "-c", "core.quotepath=off"] + list(args), cwd=cwd, env=env, capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if check and r.returncode != 0:
        raise RuntimeError("git %s failed: %s" % (" ".join(args[:2]), r.stderr.strip()[:200]))
    return r.stdout.strip()


def _z(out):
    return [x for x in out.split("\0") if x]


def tree_hash(worktree):
    """git write-tree of a temporary index built from the working files (git add -A), so the hash names exactly the files on
    disk, whichever tool changed them; the real index is not touched. Build output and packages are left out; a failed try
    (a file locked mid-read) is tried again, at most SNAPSHOT_TRIES times."""
    last = None
    for attempt in range(SNAPSHOT_TRIES):
        fd, idx = tempfile.mkstemp(prefix="factory-index-")
        os.close(fd)
        os.remove(idx)
        env = dict(os.environ, GIT_INDEX_FILE=idx)
        try:
            if git(["rev-parse", "--verify", "-q", "HEAD"], worktree, check=False):
                git(["read-tree", "HEAD"], worktree, env=env)
            git(["add", "-A", "--", "."] + [":(exclude,glob)**/%s**" % d for d in NEVER_IN_A_SNAPSHOT], worktree, env=env)
            return git(["write-tree"], worktree, env=env)
        except RuntimeError as e:
            last = e
            time.sleep(0.5 * (attempt + 1))
        finally:
            if os.path.exists(idx):
                os.remove(idx)
    raise last


def head(worktree):
    return git(["rev-parse", "HEAD"], worktree)


def changed_files(worktree, base):
    """Files that differ between base and the working tree, untracked non-ignored files included. Read NUL-separated with
    quotepath off, so a name with a space or in Arabic comes back as written."""
    out = set(_z(git(["diff", "--name-only", "-z", "--no-renames", base], worktree)))      # a rename: both sides
    out.update(_z(git(["ls-files", "-z", "--others", "--exclude-standard"], worktree)))
    return sorted(out)


def deleted_files(worktree, base):
    """Files the change deletes or renames away (a rename's old side), NUL-separated."""
    return sorted(_z(git(["diff", "--name-only", "-z", "--no-renames", "--diff-filter=D", base], worktree)))


def common_dir(worktree):
    d = git(["rev-parse", "--git-common-dir"], worktree)
    return os.path.abspath(os.path.join(worktree, d))


def _alive(pid):
    if os.name == "nt":
        r = subprocess.run(["tasklist", "/FI", "PID eq %d" % pid, "/NH"], capture_output=True, text=True, errors="replace")
        return str(pid) in r.stdout
    try:
        os.kill(pid, 0)
        return True
    except OSError:
        return False


@contextlib.contextmanager
def repo_lock(worktree, kind, name="repo", wait=None, poll=2.0):
    """One holder at a time per repository and name: an O_EXCL file in the repository's common git folder, holding who
    took it. kind is "worktree" or "merge" (its wait, then Locked). A lock whose holder process is gone on this PC is
    stale and removed; one held from another PC is never removed here."""
    folder = os.path.join(common_dir(worktree), "factory-locks")
    os.makedirs(folder, exist_ok=True)
    path = os.path.join(folder, "%s-%s.lock" % (kind, "".join(c if c.isalnum() or c in "-_." else "_" for c in name)))
    deadline = time.time() + (LOCK_WAIT[kind] if wait is None else wait)
    me = {"pid": os.getpid(), "host": socket.gethostname(), "at": time.strftime("%Y-%m-%dT%H:%M:%S")}
    while True:
        try:
            fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
            with os.fdopen(fd, "w") as f:
                json.dump(me, f)
            break
        except FileExistsError:
            try:
                with open(path, encoding="utf-8") as f:
                    holder = json.load(f)
            except (OSError, ValueError):
                holder = None
            if holder and holder.get("host") == me["host"] and not _alive(int(holder.get("pid", 0))):
                try:
                    os.remove(path)
                except OSError:
                    pass
                continue
            if time.time() >= deadline:
                raise Locked("%s lock %s is held by %s: wait for it, or remove it only when nothing of that holder runs"
                             % (kind, path, holder or "an unreadable holder"))
            time.sleep(poll)
    try:
        yield path
    finally:
        try:
            os.remove(path)
        except OSError:
            pass
