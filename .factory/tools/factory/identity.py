"""Who and where (the lead's ruling after the second PC). Nothing here is ever asked.

- The person is the token's Azure identity: connectionData's authenticated user (team.whoami), read through the boards
  connection (boards.whoami). It is what claims, the inbox, the team and the PC registry show.
- The PC is this computer's own name: FACTORY_PC when set (an override nothing asks for), else COMPUTERNAME on Windows, else
  the host name without its domain. It only tells one person's PCs apart: in claims, lane and session folders, the registry.
- The clone stays where the developer put it. Lanes and sessions live in the work folder: FACTORY_PCS when set (an override),
  else <clone>-work beside the clone (setup.ps1's Get-WorkFolder derives the same). Under it each PC has <pc>/.factory and
  <pc>/wt, as before.
- Before the ruling the PC was the folder between FACTORY_PCS and the clone (<FACTORY_PCS>/<pc>/<repo>). That old name
  (legacy_pc) still counts as this PC for a claim written then, and a task begun under it keeps its folder (lane_pc).
"""
import os
import socket

from . import launcher

PC_ENV = "FACTORY_PC"
WORK_ENV = "FACTORY_PCS"
WORK_SUFFIX = "-work"


def this_pc(env=None, windows=None, hostname=socket.gethostname):
    """This computer's name, or FACTORY_PC; refused when it is not one plain folder name."""
    env = os.environ if env is None else env
    windows = (os.name == "nt") if windows is None else windows
    name = (env.get(PC_ENV) or "").strip()
    if not name and windows:
        name = (env.get("COMPUTERNAME") or "").strip()
    if not name:
        name = (hostname() or "").split(".")[0].strip()
    return launcher.check_folder_name(name, "PC name")


def work_root(root=None, env=None):
    """Where lanes and sessions live: FACTORY_PCS, else <clone>-work beside the clone."""
    env = os.environ if env is None else env
    override = (env.get(WORK_ENV) or "").strip()
    if override:
        return os.path.normpath(override)
    return os.path.normpath(root or launcher.PROJECT_ROOT) + WORK_SUFFIX


def legacy_pc(root=None, pcs=None):
    """The PC name the old layout gave this clone, <pcs>/<pc>/<repo> with pcs FACTORY_PCS; else None."""
    pcs = pcs if pcs is not None else os.environ.get(WORK_ENV)
    if not pcs:
        return None
    above = os.path.dirname(os.path.normpath(root or launcher.PROJECT_ROOT))
    if os.path.normcase(os.path.dirname(above)) != os.path.normcase(os.path.normpath(pcs)):
        return None
    return os.path.basename(above) or None


def old_pcs(pc=None):
    """The names an old claim or registry line of this PC may carry, besides pc itself."""
    old = legacy_pc()
    return (old,) if old and (pc is None or old.casefold() != pc.casefold()) else ()


def lane_pc(pcs_root, pc, item, legacy=None):
    """The PC folder an item's files are under: pc, unless only the old folder name holds the item's binding or claim."""
    for name in (pc, legacy):
        if name and any(os.path.exists(os.path.join(launcher.pc_dir(pcs_root, name), kind, "%d.json" % int(item)))
                        for kind in ("bindings", "claims")):
            return name
    return pc


def me(boards):
    """The token's person, {"id", "name"}, from the boards connection; None when it cannot say (a stand-in without one)."""
    ask = getattr(boards, "whoami", None)
    return ask() if ask else None
