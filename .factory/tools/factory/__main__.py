"""The factory CLI. Person's commands: claim, release, reassign, publish, launch, stop, push, open-pr, deploy-gate,
update and resolved (a merge into the task branch); the cycle's one-command steps: request, start, open, finish,
merge; the lead's sync, gate and gate-merge; doctor (is this PC ready), scopes (the token's, probed) and whoami (who
and where this PC works as).
--pc is an override nobody is asked for: by default the PC is FACTORY_PC, else the computer's own name (identity.this_pc),
and the person is the token's Azure identity. --pcs (or FACTORY_PCS) overrides the work folder, <clone>-work by default.
The lead's project setup: init, sprint-start, sync-pr. Merge exits: 0 up to date, 5 merged (verify again), 4 conflict (finish it with resolved), 7 a generated file conflicts, 9 locked.
Agent-allowed commands: verify, evidence, test-select, scope-check, spec-check, code-gate, journal, argue, hunt, cost,
migration-gate. Nothing runs in an Azure pipeline or on a build agent: merge runs CHECK again on the lead's PC."""
import argparse
import json
import os
import sys

from . import binding as BND
from . import boards as B
from . import claims, codegate, cycle, gatekeeper, gates, gitutil, identity, journal, launcher, prprep, publish, register, selection, spec_check, verify
from . import team as _team
from .lane_spec import check_file as lane_check

from .project_init import Refused as _InitRefused

PC_HELP = "an override: by default FACTORY_PC, else this computer's name; never asked"
# With neither an item nor --pc, these act on the task this session works on (factory start or factory resume took it).
BOUND_COMMANDS = ("code-gate", "journal", "argue", "hunt", "cost", "result")


def _pcs(a):
    return a.pcs or identity.work_root()


def _resolve_pc(a):
    """--pc when given; else this computer's name, or, for an item begun under the old layout, that folder's name."""
    if not hasattr(a, "pc") or a.pc:
        return
    item = getattr(a, "item", None)
    if a.cmd in BOUND_COMMANDS and item is None:
        return
    a.pc = identity.this_pc()
    if isinstance(item, int) and a.cmd != "reassign":
        a.pc = identity.lane_pc(_pcs(a), a.pc, item, identity.legacy_pc())


def _print(obj):
    print(json.dumps(obj, indent=1, ensure_ascii=False))


def _binding_of(a):
    """The task's binding: by item (on this PC, or --pc), or, when neither is given, the task this session works on."""
    if a.item is not None and a.pc:
        return BND.load(os.path.join(launcher.pc_dir(_pcs(a), a.pc), "bindings", "%d.json" % a.item))
    if a.item is None and not a.pc:
        return BND.load() or BND.active(_pcs(a), BND.session_id())
    return None


def _task_paths(b):
    """The journal file and the task's own folder for logs and answers, both on the PC, outside the worktree."""
    pcd = os.path.dirname(os.path.dirname(b["state_dir"]))       # <pc>/.factory/sessions/<item>-g<n> -> <pc>/.factory
    return journal.path_for(pcd, b["item"]), os.path.join(pcd, "tasks", str(int(b["item"])))


def main(argv=None):
    p = argparse.ArgumentParser(prog="factory")
    p.add_argument("--boards", default=os.environ.get("FACTORY_BOARDS", "azure"))
    p.add_argument("--pcs", default=None)
    sub = p.add_subparsers(dest="cmd", required=True)
    for name in ("claim", "release"):
        s = sub.add_parser(name); s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s = sub.add_parser("reassign"); s.add_argument("item", type=int)
    s.add_argument("--to", required=True, help="«<display name> — <pc>», as factory team shows the person's PC")
    sub.add_parser("whoami", help="who and where this PC works as: the token's person, this PC's name, the work folder")
    s = sub.add_parser("publish"); s.add_argument("split"); s.add_argument("--dry-run", action="store_true"); s.add_argument("--recorded")
    s = sub.add_parser("request", help="the lead files a hand-written request; again with --spec once it is clarified")
    s.add_argument("text"); s.add_argument("--title"); s.add_argument("--spec"); s.add_argument("--type", default="User Story")
    s.add_argument("--iteration"); s.add_argument("--area")
    s = sub.add_parser("show", help="the register: each item as JSON with its description, acceptance and parent (read only); "
                                    "with no id, the task this session works on and its parent story")
    s.add_argument("ids", nargs="*", type=int)
    s = sub.add_parser("note", help="a comment on an item's history, from a file")
    s.add_argument("item", type=int); s.add_argument("--file", required=True)
    s = sub.add_parser("add", help="items from a JSON file of rows; every row checked first; an existing title is kept")
    s.add_argument("file")
    s = sub.add_parser("activate", help="an item to Active")
    s.add_argument("item", type=int)
    s = sub.add_parser("close", help="an item to Closed, with a note file saying where it was verified")
    s.add_argument("item", type=int); s.add_argument("--file", required=True)
    s = sub.add_parser("setup", help="the lead: the kit's fields on the project's inherited process (a dry run without --apply)")
    s.add_argument("--apply", action="store_true")
    s = sub.add_parser("init", help="the lead: the project's one-time setup as one numbered checklist (a dry run without --apply)")
    s.add_argument("--apply", action="store_true")
    s.add_argument("--team-ok", action="store_true", help="the team's members, as listed, are the whole team")
    s = sub.add_parser("sprint-start", help="the lead: «Sprint NN» with dates the lead gives or is asked, selected for the team, "
                                           "and its branch cut from main (a dry run without --apply)")
    s.add_argument("number"); s.add_argument("--start", help="YYYY-MM-DD"); s.add_argument("--length", type=int, help="days")
    s.add_argument("--finish", help="YYYY-MM-DD"); s.add_argument("--apply", action="store_true")
    s = sub.add_parser("sync-pr", help="the lead: complete the pull request from main into the sprint's branch with a basic "
                                      "merge, after the lead's approval")
    s.add_argument("number"); s.add_argument("--item", type=int, help="the work item to link when no pull request is open yet")
    s = sub.add_parser("start", help="a developer claims a task and prepares its worktree; this session then works on it")
    s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP); s.add_argument("--repo", required=True)
    s.add_argument("--profile", default="coder"); s.add_argument("--feature", default="F")
    s.add_argument("--base", help="origin/<branch>; by default the integration branch factory.json names (branches.integration)")
    s = sub.add_parser("code-gate", help="open the coder's gate: the lane spec passes and the reviewer argued it (a small task: the spec)")
    s.add_argument("item", type=int, nargs="?"); s.add_argument("--pc", help=PC_HELP)
    for name, hlp in (("journal", "the task's stage journal: read it, or record a stage done, stopped or reported"),
                      ("argue", "the second-family reviewer argues the lane spec (its readiness, then the spec check, first); one SEAT line"),
                      ("hunt", "the second-family reviewer hunts the change against the launch commit; one SEAT line"),
                      ("cost", "the task's token use from its sessions' transcripts, recorded in the journal"),
                      ("result", "the task's run result from its journal and evidence, written by the factory, never a model")):
        s = sub.add_parser(name, help=hlp); s.add_argument("item", type=int, nargs="?"); s.add_argument("--pc", help=PC_HELP)
        if name == "journal":
            s.add_argument("action", nargs="?", default="read", choices=["read", "done", "stopped", "reported"])
            s.add_argument("--stage"); s.add_argument("--log"); s.add_argument("--round", type=int, default=0)
            s.add_argument("--why"); s.add_argument("--small", action="store_true")
    s = sub.add_parser("update", help="merge the moved target into the task branch: one merge commit, checked line by line")
    s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s = sub.add_parser("resolved", help="commit a merge finished by hand, with the map of every line it left out")
    s.add_argument("--worktree", required=True); s.add_argument("--map")
    s = sub.add_parser("sync", help="the lead: merge origin/<source> into a branch made from the integration branch, for its pull request")
    s.add_argument("--worktree", required=True); s.add_argument("--source", default="main")
    s = sub.add_parser("gate", help="the lead: cut a gate worktree at a base, to merge task branches into one at a time")
    s.add_argument("name"); s.add_argument("--pc", help=PC_HELP); s.add_argument("--repo", required=True)
    s.add_argument("--base", required=True)
    s = sub.add_parser("gate-merge", help="the lead: merge one task branch into the gate, under its lock")
    s.add_argument("name"); s.add_argument("--pc", help=PC_HELP); s.add_argument("--ref", required=True)
    s = sub.add_parser("boundary-check", help="before text leaves the PC for a class B worker: |IDS| and MATCHES, 0 to pass")
    s.add_argument("file"); s.add_argument("--worktree", default="."); s.add_argument("--strip", metavar="OUT",
                   help="write the stripped excerpt (whole lines deleted, at most 50 kept) to OUT and check that")
    s = sub.add_parser("release-prs", help="the lead: one pull request per main branch, in order, after CHECK whole; never completes")
    s.add_argument("--worktree", required=True); s.add_argument("--targets", help="comma-separated, in order (default: "
                   "factory.json release.targets)"); s.add_argument("--repo-name", required=True)
    s = sub.add_parser("prune", help="retention: remove the worktrees of items landed more than --days ago (a dry run without --apply)")
    s.add_argument("--pc", help=PC_HELP); s.add_argument("--days", type=int, default=30); s.add_argument("--apply", action="store_true")
    s = sub.add_parser("doctor", help="is this PC ready? one line per check, with the fix; never prints a token")
    s.add_argument("--offline", action="store_true", help="skip what needs the network (Azure, the Claude sign-in)")
    s.add_argument("--blocked-words", action="store_true",
                   help="only the blocked-words line, as JSON, for setup.ps1 (an old local copy the project's list covers is removed)")
    s = sub.add_parser("scopes", help="the token's scopes, one line each, each probed live (a write by a request Azure cannot "
                       "carry out); never prints the token. 0: all granted, 1: one missing, 3: the token itself refused")
    s.add_argument("--role", choices=["developer", "lead"], default="developer", help="whose list (dev-pc.manifest.json tokenScopes)")
    s.add_argument("--json", action="store_true", help="one ASCII JSON object, for setup.ps1")
    s.add_argument("--list", action="store_true", help="only the list, as the token is made; nothing is asked of Azure")
    s = sub.add_parser("inbox", help="read only: what waits for you (a developer's tasks and reviews, the lead's merges, "
                       "sync, requests and stale tasks), each with its next command")
    s.add_argument("--pc", help="where --new keeps its seen list; " + PC_HELP)
    s.add_argument("--json", action="store_true", help="a list of {kind, id, title, why, next}")
    s.add_argument("--new", action="store_true", help="only what this PC has not shown before; marks it shown")
    s.add_argument("--repo", help="your clone, for the start command it prints")
    s.add_argument("--role", choices=["lead", "developer"], help="by default: the lead .factory/PROJECT-VALUES.md names, else a developer")
    s.add_argument("--days", type=int, default=3, help="the lead: an Active task unchanged this many days is stale")
    s = sub.add_parser("team", help="who is on the team, their ready PCs and last-ready date, then who has none (read only)")
    s.add_argument("--json", action="store_true")
    s = sub.add_parser("resume", help="take a started task into this session: its worktree, branch, base and journal")
    s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s = sub.add_parser("finish", help="verify, push and open the PR, refused without the report")
    s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s = sub.add_parser("merge", help="the lead's PC runs CHECK again on the PR's head, votes and squash-merges it; the PR's "
                                     "items are marked landed")
    s.add_argument("pr", type=int)
    s = sub.add_parser("review-pr", help="the lead's AI on one task PR: the hunt and the escalation checks; --apply merges it, "
                                         "returns it or escalates it from the agent's findings.json; --summary prints the log")
    s.add_argument("pr", type=int, nargs="?"); s.add_argument("--pc", help=PC_HELP); s.add_argument("--apply", action="store_true")
    s.add_argument("--summary", action="store_true"); s.add_argument("--since", help="YYYY-MM-DD; today by default")
    s = sub.add_parser("launch"); s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s.add_argument("--profile", default="coder"); s.add_argument("--repo", required=True); s.add_argument("--base")
    s.add_argument("--feature", default="F")
    s = sub.add_parser("stop"); s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s = sub.add_parser("watch"); s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s = sub.add_parser("push"); s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s = sub.add_parser("open-pr"); s.add_argument("item", type=int); s.add_argument("--pc", help=PC_HELP)
    s = sub.add_parser("verify"); s.add_argument("--base", required=True); s.add_argument("--worktree", default=".")
    s.add_argument("--full", action="store_true", help="CHECK: the whole suite, whatever changed")
    s.add_argument("--at-base", choices=["tests", "plain"], help="also run at the base: with the change's tests (fail-first "
                   "proof) or as it is (was a failure already there?)")
    s = sub.add_parser("evidence"); s.add_argument("--worktree", default=".")
    s = sub.add_parser("test-select"); s.add_argument("--base", required=True); s.add_argument("--worktree", default=".")
    s = sub.add_parser("scope-check"); s.add_argument("--base", required=True); s.add_argument("--worktree", default=".")
    s.add_argument("--paths", nargs="*")
    s = sub.add_parser("spec-check"); s.add_argument("spec"); s.add_argument("--kind", default="story", choices=["story", "defect", "lane"])
    s.add_argument("--root", default=".", help="lane kind: the checkout the CONTEXT excerpts are read from (the task's worktree)")
    s = sub.add_parser("migration-gate"); s.add_argument("--base", required=True); s.add_argument("--worktree", default=".")
    s = sub.add_parser("pr-prep"); s.add_argument("item", type=int); s.add_argument("--title", required=True); s.add_argument("--worktree", default=".")
    s = sub.add_parser("deploy-gate"); s.add_argument("manifest"); s.add_argument("--env", required=True); s.add_argument("--receipts", required=True)
    s.add_argument("--artifacts"); s.add_argument("--mode", default="deploy"); s.add_argument("--authorization"); s.add_argument("--change-record")
    s.add_argument("--receipt", action="store_true", help="write the cutover receipt instead of checking")
    a = p.parse_args(argv)

    try:
        _resolve_pc(a)
        if a.cmd in ("claim", "release", "reassign", "publish"):
            boards = B.open_boards(a.boards)
            if a.cmd == "claim":
                _print(claims.claim(boards, a.item, a.pc, record_dir=os.path.join(launcher.pc_dir(_pcs(a), a.pc), "claims"),
                                    me=identity.me(boards), old_pcs=identity.old_pcs(a.pc)))
            elif a.cmd == "release":
                _print(claims.release(boards, a.item, a.pc, record_dir=os.path.join(launcher.pc_dir(_pcs(a), a.pc), "claims"),
                                      me=identity.me(boards), old_pcs=identity.old_pcs(a.pc)))
            elif a.cmd == "reassign":
                to_pc = launcher.check_folder_name(claims.holder(a.to)[1], "PC name")
                _print(claims.reassign(boards, a.item, a.to, record_dir=os.path.join(launcher.pc_dir(_pcs(a), to_pc), "claims")))
            else:
                split = publish.load_split(a.split)
                recorded = json.load(open(a.recorded, encoding="utf-8")) if a.recorded else None
                _print(publish.publish(boards, split, recorded, dry_run=a.dry_run))
        elif a.cmd in ("show", "note", "add", "activate", "close", "setup"):
            if a.cmd == "setup":
                _print(register.setup(apply=a.apply))
                return 0
            boards = B.open_boards(a.boards)
            if a.cmd == "show" and not a.ids:            # item 31a: the session reads its own task and story, no id typed
                own = BND.load() or BND.active(_pcs(a), BND.session_id())
                if not own:
                    print("give the item ids: this session works on no task (factory start or factory resume takes one)",
                          file=sys.stderr)
                    return 2
                parent = (register.show(boards, [own["item"]])["items"] or [{}])[0].get("parent")
                a.ids = [own["item"]] + ([parent] if parent else [])
            out = {"show": lambda: register.show(boards, a.ids), "note": lambda: register.note(boards, a.item, a.file),
                   "add": lambda: register.add(boards, a.file), "activate": lambda: register.activate(boards, a.item),
                   "close": lambda: register.close(boards, a.item, a.file)}[a.cmd]()
            _print(out)
            return 1 if out.get("missing") else 0
        elif a.cmd in ("init", "sprint-start", "sync-pr"):
            from . import project_init as PI
            try:
                sys.stdout.reconfigure(errors="replace")
            except (AttributeError, ValueError):
                pass
            if a.cmd == "init":
                tty = sys.stdin.isatty()
                return PI.init(apply=a.apply, team_ok=True if a.team_ok else
                               ((lambda q: input(q).strip().lower() in ("y", "yes")) if tty else None))
            if a.cmd == "sync-pr":
                _print(PI.sync_pr(gatekeeper.AzureApi(), launcher.PROJECT_ROOT, a.number, item=a.item))
                return 0
            from . import azdo
            tty = sys.stdin.isatty()
            plan = PI.sprint_start(azdo.call, launcher.PROJECT_ROOT, a.number, start=a.start, finish=a.finish, length=a.length,
                                   apply=a.apply, ask=input if tty else None,
                                   confirm=(lambda q: input(q).strip().lower() in ("y", "yes")) if tty else None)
            _print(plan)
            if not a.apply:
                print("dry run: nothing created; again with --apply to create it", file=sys.stderr)
        elif a.cmd == "request":
            _print(cycle.file_request(B.open_boards(a.boards), a.text, a.title, a.spec, a.type, a.iteration, a.area))
        elif a.cmd == "start":
            boards = B.open_boards(a.boards)
            _print(cycle.start(boards, a.item, a.pc, _pcs(a), a.repo, a.boards, a.profile, a.base, a.feature,
                               me=identity.me(boards), old_pcs=identity.old_pcs(a.pc)))
        elif a.cmd == "whoami":
            me = identity.me(B.open_boards(a.boards)) or {}
            _print({"you": me.get("name"), "sign-in": me.get("mail") or None, "pc": identity.this_pc(), "work": _pcs(a)})
        elif a.cmd == "code-gate":
            if a.item is not None and a.pc:
                b = BND.load(os.path.join(launcher.pc_dir(_pcs(a), a.pc), "bindings", "%d.json" % a.item))
            elif a.item is None and not a.pc:
                b = _binding_of(a)                   # the task this session works on
            else:
                print("give the item (--pc is optional), or neither in the session that works on the task", file=sys.stderr)
                return 2
            if not b:
                print("no binding: give the item, or run it in the session that works on the task", file=sys.stderr)
                return 2
            _print(codegate.open_gate(b, lane_check, _task_paths(b)[0]))
        elif a.cmd in ("update", "resolved", "sync", "gate", "gate-merge"):
            from . import merge
            try:
                if a.cmd == "update":
                    b = BND.load(os.path.join(launcher.pc_dir(_pcs(a), a.pc), "bindings", "%d.json" % a.item))
                    out = cycle.update(os.path.join(launcher.pc_dir(_pcs(a), a.pc), "bindings", "%d.json" % a.item),
                                       _task_paths(b)[0])
                elif a.cmd == "resolved":
                    out = merge.resolved(os.path.abspath(a.worktree), a.map)
                elif a.cmd == "sync":
                    out = cycle.sync(os.path.abspath(a.worktree), a.source)
                elif a.cmd == "gate":
                    out = cycle.gate_cut(_pcs(a), a.pc, a.name, a.repo, a.base)
                else:
                    out = cycle.gate_merge(_pcs(a), a.pc, a.name, a.ref)
            except merge.ProtectedConflict as e:
                print("refused: %s" % e, file=sys.stderr)
                return 7
            except gitutil.Locked as e:
                print("locked: %s" % e, file=sys.stderr)
                return 9
            except merge.MergeError as e:
                print("refused: %s" % e, file=sys.stderr)
                return 3
            _print(out)
            return merge.EXIT.get(out.get("status"), 0)
        elif a.cmd in ("journal", "argue", "hunt", "cost", "result"):
            b = _binding_of(a)
            if not b:
                print("give the item (--pc is optional), or neither in the session that works on the task", file=sys.stderr)
                return 2
            jpath, folder = _task_paths(b)
            if a.cmd == "journal":
                if a.action == "read":
                    _print(journal.state(jpath, small=a.small or bool(b.get("small"))))
                elif a.action == "done":
                    _print(journal.done(jpath, a.stage, a.log or "", round=a.round))
                elif a.action == "stopped":
                    _print(journal.stopped(jpath, a.stage, a.round, a.why or "", folder))
                else:
                    _print(journal.reported(jpath, a.round, a.why or "", folder))
            elif a.cmd == "result":
                from . import evidence
                try:
                    with open(os.path.join(b["worktree"], ".verify", "evidence.json"), encoding="utf-8") as f:
                        ev = json.load(f)
                except (OSError, ValueError):
                    ev = None
                st = journal.state(jpath, small=bool(b.get("small")))
                unverified = [] if ev and ev.get("ok") else ["verify — no green evidence for this tree"]
                stop = st["stopped"][-1]["log"] if st["stopped"] else ""
                _print(evidence.task_run_result(b["item"], st, ev, unverified=unverified, stop_record=stop))
            elif a.cmd == "cost":
                from . import cost
                _print(journal.cost(jpath, cost.usage(b["worktree"])))
            else:
                from . import review
                try:
                    config = (selection.load_config(b["worktree"]) or {}).get("reviewer") or {}
                except (OSError, ValueError):
                    config = {}
                code, line = review.run(a.cmd, b, jpath, folder, config, lane_check=lane_check, say=print)
                print(line)
                return code
        elif a.cmd == "release-prs":
            wt = os.path.abspath(a.worktree)
            targets = [x.strip() for x in (a.targets or "").split(",") if x.strip()] or \
                ((selection.load_config(wt).get("release") or {}).get("targets") or [])
            if not targets:
                print("no targets: give --targets or factory.json release.targets", file=sys.stderr)
                return 2
            out = cycle.release(gatekeeper.AzureApi(), wt, targets, a.repo_name)
            _print(out)
            return 0 if all(t["status"] == "open" for t in out["targets"]) and len(out["targets"]) == len(targets) else 4
        elif a.cmd == "prune":
            _print(cycle.prune(B.open_boards(a.boards), _pcs(a), a.pc, a.days, a.apply))
        elif a.cmd == "boundary-check":
            from . import boundary
            ids = boundary.identifiers(os.path.abspath(a.worktree))
            with open(a.file, encoding="utf-8", errors="replace") as f:
                text = f.read()
            out = {"file": a.file}
            if a.strip:
                text, removed, cut = boundary.strip(text, ids)
                with open(a.strip, "w", encoding="utf-8") as f:
                    f.write(text)
                out.update(stripped=a.strip, lines_removed=removed, lines_cut=cut)
            out.update(boundary.check(text, ids))
            _print(out)
            return 0 if out["matches"] == 0 else 1
        elif a.cmd == "doctor":
            from . import doctor
            return doctor.main(offline=a.offline, blocked_words=a.blocked_words)
        elif a.cmd == "scopes":
            from . import scopes
            return scopes.main(role=a.role, as_json=a.json, only_list=a.list)
        elif a.cmd == "inbox":
            from . import inbox
            try:
                call = inbox.azure_call()          # first: a PC with no token file is told so before Boards loads it
                out = inbox.collect(B.open_boards(a.boards), call, launcher.PROJECT_ROOT, pc=a.pc, pcs_root=_pcs(a),
                                    repo=a.repo, new=a.new, role=a.role, days=a.days)
            except inbox.Refused as e:
                print("refused: %s" % e, file=sys.stderr)
                return 3
            print(inbox.to_json(out) if a.json else inbox.render(out))
        elif a.cmd == "team":
            from . import team
            try:
                return team.main(as_json=a.json, boards=B.open_boards(a.boards))
            except team.Unread as e:
                print("refused: the team was not read: %s" % e, file=sys.stderr)
                return 2
        elif a.cmd == "resume":
            out = cycle.resume(os.path.join(launcher.pc_dir(_pcs(a), a.pc), "bindings", "%d.json" % a.item))
            b = BND.load(out["binding"])
            out["journal"] = journal.state(_task_paths(b)[0], small=bool(b.get("small")))
            _print(out)
        elif a.cmd == "finish":
            bpath = os.path.join(launcher.pc_dir(_pcs(a), a.pc), "bindings", "%d.json" % a.item)
            _print(cycle.finish(bpath, gatekeeper.AzureApi(), B.open_boards(BND.load(bpath)["boards"])))
        elif a.cmd == "merge":
            _print(cycle.merge(gatekeeper.AzureApi(), B.open_boards(a.boards), a.pr,
                               recheck=lambda pr, head: gatekeeper.recheck_locally(launcher.PROJECT_ROOT, pr, head)))
        elif a.cmd == "review-pr":
            from . import prreview
            return prreview.cli(a, _pcs(a))
        elif a.cmd == "launch":
            _print(launcher.launch(a.item, a.pc, a.profile, _pcs(a), a.repo, a.boards, base=a.base, feature=a.feature))
        elif a.cmd in ("stop", "watch", "push"):
            bpath = os.path.join(launcher.pc_dir(_pcs(a), a.pc), "bindings", "%d.json" % a.item)
            fn = {"stop": launcher.stop, "watch": launcher.watch_once, "push": launcher.push}[a.cmd]
            _print({a.cmd: fn(bpath)})
        elif a.cmd == "open-pr":
            bpath = os.path.join(launcher.pc_dir(_pcs(a), a.pc), "bindings", "%d.json" % a.item)
            b = BND.load(bpath)
            with open(os.path.join(b["state_dir"], "publication-record.json"), encoding="utf-8") as f:
                record = json.load(f)
            _print(gatekeeper.open_pr(gatekeeper.AzureApi(), b, record, B.open_boards(b["boards"])))
        elif a.cmd == "verify":
            ev = verify.run(os.path.abspath(a.worktree), a.base, at_base_mode=a.at_base, full=a.full)
            print(verify.tests_section(ev))
            return 0 if ev["ok"] else 1
        elif a.cmd == "evidence":
            with open(os.path.join(a.worktree, ".verify", "evidence.json"), encoding="utf-8") as f:
                print(verify.tests_section(json.load(f)))
        elif a.cmd == "test-select":
            _print(selection.select(gitutil.changed_files(a.worktree, a.base), selection.load_config(a.worktree),
                                    deleted=gitutil.deleted_files(a.worktree, a.base), worktree=a.worktree))
        elif a.cmd == "scope-check":
            b = BND.load()
            allowed = a.paths or (b or {}).get("paths") or []
            from .policy import PROTECTED
            outside, prot = selection.scope(gitutil.changed_files(a.worktree, a.base), allowed, PROTECTED)
            _print({"outside": outside, "protected": prot})
            return 1 if outside or prot else 0
        elif a.cmd == "spec-check":
            if a.kind == "lane":
                problems = lane_check(a.spec, a.root)
                if problems is None:
                    return 2
                _print({"problems": problems})
                return 1 if problems else 0
            with open(a.spec, encoding="utf-8") as f:
                problems = spec_check.check(f.read(), a.kind)
            _print({"problems": problems})
            return 1 if problems else 0
        elif a.cmd == "migration-gate":
            cfg = selection.load_config(a.worktree)
            man_path = os.path.join(a.worktree, cfg["data"]["manifest"])
            man = json.load(open(man_path, encoding="utf-8")) if os.path.exists(man_path) else None
            problems = gates.migration_gate(gitutil.changed_files(a.worktree, a.base), cfg["data"], man)
            _print({"problems": problems})
            return 1 if problems else 0
        elif a.cmd == "pr-prep":
            _print(prprep.prepare_from_worktree(a.item, a.title, a.worktree))
        elif a.cmd == "deploy-gate":
            if a.receipt:
                _print(gates.write_receipt(a.manifest, a.env, a.receipts, mode=a.mode, change_record=a.change_record))
                return 0
            auth = json.load(open(a.authorization, encoding="utf-8")) if a.authorization else None
            problems = gates.deploy_check(a.manifest, a.env, a.receipts, a.artifacts, a.mode, auth, a.change_record)
            _print({"problems": problems})
            return 1 if problems else 0
    except (claims.ClaimRefused, B.Conflict, B.Unreadable, publish.PublishRefused, launcher.LaunchRefused, prprep.PrepRefused,
            gatekeeper.Refused, cycle.Refused, codegate.Refused, journal.JournalError, selection.ConfigError, register.Refused,
            _InitRefused, _team.Unread) as e:
        print("refused: %s" % e, file=sys.stderr)
        return 3
    return 0


if __name__ == "__main__":
    sys.exit(main())
