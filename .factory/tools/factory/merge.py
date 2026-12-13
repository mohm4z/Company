"""Merging a commit into a worktree: git's own merge, then proof that the merge carried the other side.

  - The worktree must hold no staged or unstaged change: nothing is stashed, reset or restored to make room.
  - The merge runs under the repository's merge lock for that branch (one merge at a time into one tree).
  - git does the merge itself, so `.gitattributes` (the merge drivers, `binary`, `eol`) and the checkout filters apply, and a
    binary file is never merged as text. Every read here is `--no-textconv --no-ext-diff`, so a text conversion never
    stands in for a file's bytes. A git exit of 128 or more is an error, never a conflict.
  - A conflict on a protected generated file (factory.json "generated", default the migrations) aborts the merge: the
    generator runs again after it, a person never resolves it.
  - A clean merge is committed only when every line the other side added is in the result, and every binary the other side
    changed is that side's blob; otherwise it is aborted. The commit carries `Factory-Merge: clean`.
  - A merge finished by hand (`resolved`) is committed only with a map of every line it left out,
    «missing: <file>:<line> => <what stands in for it>», kept in the commit message with `Factory-Merge: by-hand`.
  - `check_merges` reads every merge commit of a branch before its push: each carries its record, and the record holds.
"""
import collections
import json
import os
import re
import subprocess

from . import gitutil
from .paths import matches

TRAILER = "Factory-Merge:"
DEFAULT_GENERATED = ["**/Migrations/**"]
MARKERS = re.compile(r"^(<{7} |>{7} )", re.M)
HUNK = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@")
MAP_LINE = re.compile(r"^missing: (.+):(\d+) => (.+)$")
EXIT = {"up-to-date": 0, "fast-forward": 5, "merged": 5, "conflict": 4}


class MergeError(Exception):
    pass


class ProtectedConflict(MergeError):
    pass


def generated_globs(wt):
    from .selection import load_config
    try:
        return load_config(wt).get("generated") or DEFAULT_GENERATED
    except OSError:
        return DEFAULT_GENERATED


def _git(wt, *args, check=True):
    return gitutil.git(list(args), wt, check=check)


def _blob(wt, rev, path):
    """The bytes of path at rev (":" is the index), as text with LF line ends; None when absent."""
    spec = (":" if rev == ":" else rev + ":") + path
    r = subprocess.run(["git", "-c", "core.quotepath=off", "cat-file", "-p", spec], cwd=wt, capture_output=True)
    if r.returncode != 0:
        return None
    return r.stdout


def _oid(wt, rev, path):
    spec = (":" if rev == ":" else rev + ":") + path
    return _git(wt, "rev-parse", "-q", "--verify", spec, check=False) or None


def _numstat(wt, a, b):
    out = _git(wt, "diff", "--no-textconv", "--no-ext-diff", "--no-renames", "--numstat", "-z", a, b)
    rows = []
    for rec in out.split("\0"):
        if not rec:
            continue
        added, removed, path = rec.split("\t", 2)
        rows.append((path, added == "-"))
    return rows


def _added(wt, a, b, path):
    """(line number in b, text) for every line b adds to path against a."""
    out = _git(wt, "diff", "--no-textconv", "--no-ext-diff", "--no-renames", "-U0", a, b, "--", path)
    lines, n = [], 0
    for l in out.split("\n"):
        m = HUNK.match(l)
        if m:
            n = int(m.group(1))
            continue
        if l.startswith("+") and not l.startswith("+++ "):
            lines.append((n, l[1:].rstrip("\r")))
            n += 1
    return lines


def missing_lines(wt, base, theirs, result):
    """What `theirs` brought (against base) that `result` (a commit, or ":" for the index) lacks: a list of
    «<file>:<line>» keys with the line's text. A binary theirs changed must be theirs' blob in the result."""
    out = []
    for path, binary in _numstat(wt, base, theirs):
        if binary:
            want = _oid(wt, theirs, path)
            if _oid(wt, result, path) != want:
                out.append(("%s:0" % path, "the binary as %s has it" % theirs[:12]))
            continue
        data = _blob(wt, result, path)
        have = collections.Counter(l.rstrip("\r") for l in (data or b"").decode("utf-8", "replace").split("\n"))
        need = collections.Counter()
        for n, text in _added(wt, base, theirs, path):
            need[text] += 1
            if need[text] > have[text]:
                out.append(("%s:%d" % (path, n), text))
    return out


def _clean_tree(wt):
    if _git(wt, "status", "--porcelain", "--untracked-files=no"):
        raise MergeError("the tree has staged or unstaged changes: commit them first (nothing is stashed or reset here)")


def _branch(wt):
    return _git(wt, "symbolic-ref", "--short", "-q", "HEAD", check=False) or "detached-" + os.path.basename(wt)


def _in_progress(wt):
    return bool(_git(wt, "rev-parse", "-q", "--verify", "MERGE_HEAD", check=False))


def _ancestor(wt, a, d):
    return subprocess.run(["git", "merge-base", "--is-ancestor", a, d], cwd=wt, capture_output=True).returncode == 0


def _commit(wt, message):
    _git(wt, "commit", "-q", "-m", message)
    return _git(wt, "rev-parse", "HEAD")


def merge_in(wt, theirs, message, allow_ff=True, lock_wait=None):
    """Bring the commit `theirs` into the worktree's branch: up-to-date, a fast-forward, or one merge commit.
    Returns {"status", "pre", "head", "tree", "files"?}; a conflict leaves the merge in progress for `resolved`."""
    theirs = _git(wt, "rev-parse", "--verify", theirs + "^{commit}")
    if _in_progress(wt):
        raise MergeError("a merge is already in progress: finish it with `factory resolved` or abort it with `git merge --abort`")
    _clean_tree(wt)
    with gitutil.repo_lock(wt, "merge", _branch(wt), wait=lock_wait):
        pre = _git(wt, "rev-parse", "HEAD")
        if _ancestor(wt, theirs, pre):
            return {"status": "up-to-date", "pre": pre, "head": pre, "tree": _git(wt, "rev-parse", "HEAD^{tree}")}
        if allow_ff and _ancestor(wt, pre, theirs):
            _git(wt, "merge", "--ff-only", "-q", theirs)
            return {"status": "fast-forward", "pre": pre, "head": theirs, "tree": _git(wt, "rev-parse", "HEAD^{tree}")}
        r = subprocess.run(["git", "-c", "core.quotepath=off", "merge", "--no-ff", "--no-commit", "--no-edit", theirs],
                           cwd=wt, capture_output=True, text=True, encoding="utf-8", errors="replace")
        if r.returncode >= 128:
            if _in_progress(wt):
                _git(wt, "merge", "--abort", check=False)
            raise MergeError("git merge failed (exit %d): %s" % (r.returncode, (r.stderr or r.stdout).strip()[:300]))
        conflicted = [p for p in _git(wt, "diff", "--name-only", "-z", "--diff-filter=U").split("\0") if p]
        prot = [p for p in conflicted if matches(p, generated_globs(wt))]
        if prot:
            _git(wt, "merge", "--abort")
            raise ProtectedConflict("a conflict on generated files, never resolved by hand: %s; the merge is aborted — run the "
                                    "generator again after merging the rest" % ", ".join(prot[:5]))
        if conflicted:
            return {"status": "conflict", "pre": pre, "head": pre, "files": conflicted, "theirs": theirs}
        base = _git(wt, "merge-base", pre, theirs)
        lost = missing_lines(wt, base, theirs, ":")
        if lost:
            _git(wt, "merge", "--abort")
            raise MergeError("the merge did not carry %d line(s) of %s, e.g. %s: aborted" %
                             (len(lost), theirs[:12], "; ".join("%s %r" % (k, v[:60]) for k, v in lost[:3])))
        head = _commit(wt, "%s\n\n%s clean" % (message, TRAILER))
        return {"status": "merged", "pre": pre, "head": head, "tree": _git(wt, "rev-parse", "HEAD^{tree}")}


def resolved(wt, map_path=None, message=None):
    """Commit a merge a person finished by hand: every conflict staged, no marker left, no generated file changed by hand,
    and every line the merge left out mapped in map_path («missing: <file>:<line> => <replacement>», one per line)."""
    if not _in_progress(wt):
        raise MergeError("no merge in progress")
    if [p for p in _git(wt, "diff", "--name-only", "-z", "--diff-filter=U").split("\0") if p]:
        raise MergeError("files still conflicted: resolve each hunk from both sides, then `git add` it")
    if _git(wt, "diff", "--name-only"):
        raise MergeError("unstaged changes: the record is made of what is staged; stage the resolution")
    ours, theirs = _git(wt, "rev-parse", "HEAD"), _git(wt, "rev-parse", "MERGE_HEAD")
    staged = [p for p in _git(wt, "diff", "--cached", "--name-only", "-z", "HEAD").split("\0") if p]
    for p in staged:
        data = _blob(wt, ":", p)
        if data and MARKERS.search(data.decode("utf-8", "replace")):
            raise MergeError("a conflict marker is left in %s" % p)
        if matches(p, generated_globs(wt)) and _oid(wt, ":", p) not in (_oid(wt, ours, p), _oid(wt, theirs, p)):
            raise ProtectedConflict("%s is a generated file changed by hand: run its generator instead" % p)
    base = _git(wt, "merge-base", ours, theirs)
    lost = dict(missing_lines(wt, base, theirs, ":"))
    mapped = _read_map(map_path)
    unmapped = sorted(set(lost) - set(mapped))
    if unmapped:
        raise MergeError("the resolution leaves out %d line(s) with no entry in the map: %s" %
                         (len(unmapped), "; ".join("missing: %s => ? (%r)" % (k, lost[k][:60]) for k in unmapped[:5])))
    extra = sorted(set(mapped) - set(lost))
    if extra:
        raise MergeError("the map names lines the merge did not leave out: %s" % ", ".join(extra[:5]))
    lines = ["missing: %s => %s" % (k, mapped[k]) for k in sorted(lost)]
    msg = message or "Merge %s into %s (resolved by hand)" % (theirs[:12], _branch(wt))
    head = _commit(wt, "%s\n\n%s%s by-hand" % (msg, "\n".join(lines) + "\n\n" if lines else "", TRAILER))
    return {"status": "resolved", "head": head, "mapped": len(lines), "tree": _git(wt, "rev-parse", "HEAD^{tree}")}


def _read_map(path):
    if not path:
        return {}
    out = {}
    with open(path, encoding="utf-8") as f:
        for n, line in enumerate(f, 1):
            line = line.rstrip("\r\n")
            if not line.strip():
                continue
            m = MAP_LINE.match(line)
            if not m or not m.group(3).strip():
                raise MergeError("line %d of the map is not «missing: <file>:<line> => <replacement>»" % n)
            out["%s:%s" % (m.group(1), m.group(2))] = m.group(3).strip()
    return out


def check_merges(wt, base):
    """Every merge commit in base..HEAD carries its record, and the record holds. Returns the problems."""
    problems = []
    for m in _git(wt, "rev-list", "--merges", "%s..HEAD" % base).split():
        body = _git(wt, "log", "-1", "--format=%B", m)
        kind = re.findall(r"^%s (clean|by-hand)\s*$" % re.escape(TRAILER), body, re.M)
        parents = _git(wt, "rev-parse", m + "^1", m + "^2").split()
        if not kind:
            problems.append("%s has no «%s» record: merge with `factory update`, or finish it with `factory resolved`"
                            % (m[:12], TRAILER))
            continue
        mbase = _git(wt, "merge-base", parents[0], parents[1])
        lost = dict(missing_lines(wt, mbase, parents[1], m))
        mapped = {}
        for line in body.splitlines():
            mm = MAP_LINE.match(line)
            if mm:
                mapped["%s:%s" % (mm.group(1), mm.group(2))] = mm.group(3)
        if kind[-1] == "clean" and lost:
            problems.append("%s says clean but leaves out %s" % (m[:12], ", ".join(sorted(lost)[:3])))
        elif kind[-1] == "by-hand" and set(lost) - set(mapped):
            problems.append("%s leaves out %s with no map entry" % (m[:12], ", ".join(sorted(set(lost) - set(mapped))[:3])))
    return problems
