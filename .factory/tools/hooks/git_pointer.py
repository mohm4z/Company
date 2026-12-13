"""git_pointer.py — the primary checkout a folder belongs to, read from its .git without running git (lane 954, A1 and A26): the one rule
command_guard.py and token_probe.py both read, so the hook and the probe never answer differently. Standard library only; importing it does
nothing (command_guard.py runs on every tool call).

<folder>/.git a folder: <folder> is the primary. A .git file whose first line is «gitdir: <p>/.git/worktrees/<name>» (a relative gitdir
resolved against <folder>, which holds the file): <p>. Anything else names none — no .git, a pointer that cannot be read, is not UTF-8 or
holds a NUL, or a gitdir of another shape (a submodule's). `worktrees` and `.git` are compared exactly, on every platform, as git writes
them and as WorkRoot.cs and tools/load/lib/roots.js compare them.
"""
import os

GIT_ENTRY = ".git"
WORKTREES = "worktrees"
GIT_DIR_PREFIX = "gitdir:"


def primary_of(folder):
    """The primary checkout of <folder>, or None; the path as built from <folder> and the pointer, normalised, never case-folded."""
    marker = os.path.join(folder, GIT_ENTRY)
    if os.path.isdir(marker): return folder
    try:
        with open(marker, encoding="utf-8") as pointer: first = pointer.readline().strip()
    except (OSError, ValueError):   # ValueError: a pointer that is not UTF-8 is no pointer, never a failure of the caller
        return None
    if not first.startswith(GIT_DIR_PREFIX) or "\0" in first: return None   # a NUL names no folder (WorkRoot.cs answers the same)
    worktrees = os.path.dirname(os.path.normpath(os.path.join(folder, first[len(GIT_DIR_PREFIX):].strip())))
    dot_git = os.path.dirname(worktrees)
    if os.path.basename(worktrees) != WORKTREES or os.path.basename(dot_git) != GIT_ENTRY: return None
    return os.path.dirname(dot_git)
