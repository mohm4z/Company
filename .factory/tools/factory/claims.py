"""Claim, release and reassign: revision-checked updates on Boards, so Boards is the lock; and the guard's confirmation.

Every claim, release and reassign increments the item's claim generation (a repeat claim by the same PC included), so any
session bound to an older generation stops at its next write. These are a person's commands: the guard refuses them in an
agent session.

Who holds a claim: Custom.FactoryClaimPC holds «<display name> — <pc>», the token's Azure person (identity.me) on this
computer (identity.this_pc). A claim is the caller's when
- its PC is the caller's PC, the name's case aside, and its name is the caller's display name, case aside: the same person on
  the same computer; the same person on another PC, or another person on a PC of the same name, is refused;
- or it is an old claim, written before the person was recorded: a bare PC name, with no « — ». It names no person, so the
  computer stands for one: it is the caller's when it is this PC's name or a name this clone had in the old layout
  (identity.old_pcs: the folder between FACTORY_PCS and the clone). The next claim rewrites it in the new form.
A session confirms the exact value it was bound to (the binding's "claim"; an older binding's "pc"), so a session started
under an old claim goes on until that claim changes.
"""
import json
import os

from . import boards as B

CLAIMABLE_STATES = {"New", "Ready", "Active", "To Do", "Approved", "Committed"}
SEP = " — "


class ClaimRefused(Exception):
    pass


def holder(value):
    """(display name or None, pc) of a claim value; an old claim has no name."""
    value = str(value or "").strip()
    if SEP in value:
        name, pc = value.rsplit(SEP, 1)
        return name.strip(), pc.strip()
    return None, value


def holder_text(pc, me=None):
    """The value a claim by me on pc writes: «<display name> — <pc>»; a bare pc when the person is unknown (a stand-in)."""
    return "%s%s%s" % (me["name"], SEP, pc) if me and me.get("name") else pc


def is_mine(value, pc, me=None, old_pcs=()):
    """Is this claim value the caller's (me on pc)? The rules are the module's docstring."""
    name, held = holder(value)
    if not held:
        return False
    if name is None:
        return held.casefold() in {p.casefold() for p in (pc,) + tuple(old_pcs) if p}
    same_person = me is None or not me.get("name") or name.casefold() == me["name"].casefold()
    return held.casefold() == str(pc).casefold() and same_person


def _state(item):
    f = item["fields"]
    return {"claim": f.get(B.FIELD_CLAIM_PC) or "", "gen": int(f.get(B.FIELD_CLAIM_GEN) or 0),
            "state": f.get("System.State", ""), "rev": item["rev"]}


def _take(boards, item_id, value, record_dir, allowed):
    item = boards.get(item_id)
    st = _state(item)
    if st["state"] not in CLAIMABLE_STATES:
        raise ClaimRefused("item %s is %s: not claimable" % (item_id, st["state"]))
    if st["claim"] and not allowed(st["claim"]):
        raise ClaimRefused("item %s is claimed by %s" % (item_id, st["claim"]))
    gen = st["gen"] + 1
    new = boards.update(item_id, {B.FIELD_CLAIM_PC: value, B.FIELD_CLAIM_GEN: gen, "System.State": "Active"}, st["rev"])
    rec = {"item": int(item_id), "pc": holder(value)[1], "claim": value, "generation": gen, "rev": new["rev"]}
    if record_dir:
        _write_record(record_dir, rec)
    return rec


def claim(boards, item_id, pc, record_dir=None, take_over=False, me=None, old_pcs=()):
    """Claims the item for me on pc. Someone else's live claim is refused unless take_over (the lead's reassign path)."""
    return _take(boards, item_id, holder_text(pc, me), record_dir,
                 lambda held: take_over or is_mine(held, pc, me, old_pcs))


def release(boards, item_id, pc, record_dir=None, me=None, old_pcs=()):
    item = boards.get(item_id)
    st = _state(item)
    if not is_mine(st["claim"], pc, me, old_pcs):
        raise ClaimRefused("item %s is not claimed by %s (it is %s)" % (item_id, holder_text(pc, me), st["claim"] or "unclaimed"))
    new = boards.update(item_id, {B.FIELD_CLAIM_PC: "", B.FIELD_CLAIM_GEN: st["gen"] + 1}, st["rev"])
    if record_dir:
        p = os.path.join(record_dir, "%s.json" % int(item_id))
        if os.path.exists(p):
            os.remove(p)
    return {"item": int(item_id), "generation": st["gen"] + 1, "rev": new["rev"]}


def reassign(boards, item_id, to, record_dir=None):
    """The lead moves a claim to «<display name> — <pc>» (as factory team shows it); the old session stops at its next write."""
    return _take(boards, item_id, str(to).strip(), record_dir, lambda held: True)


def confirm(boards, binding):
    """None when the session's claim still stands; otherwise why it does not. Never cached; a timeout counts as lost."""
    try:
        st = _state(boards.get(binding["item"]))
    except B.Unreadable as e:
        return "the item could not be read (%s)" % e
    if st["claim"] != (binding.get("claim") or binding["pc"]):
        return "item %s is now claimed by %s" % (binding["item"], st["claim"] or "nobody")
    if st["gen"] != int(binding["generation"]):
        return "item %s's claim generation is %d, the session holds %d" % (binding["item"], st["gen"], binding["generation"])
    return None


def _write_record(record_dir, rec):
    os.makedirs(record_dir, exist_ok=True)
    with open(os.path.join(record_dir, "%s.json" % rec["item"]), "w", encoding="utf-8") as f:
        json.dump(rec, f)
