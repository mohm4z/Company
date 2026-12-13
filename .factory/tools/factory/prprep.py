"""pr-prep: the pull request's title and description, checked before anything is pushed.

The description is the display copy: the evidence report (its eight sections, TESTS regenerated from the evidence itself) and a
pointer to the publication record, which stays authoritative. Azure DevOps refuses a description over 4,000 characters, so the
length is checked here, before the push, never after.
"""
import json
import os

from . import evidence, verify

MAX_DESCRIPTION = 4000


class PrepRefused(Exception):
    pass


def prepare(item_id, title, report_text, ev, record=None):
    missing = evidence.missing_sections(report_text)
    if missing:
        raise PrepRefused("the report misses %s" % ", ".join(missing))
    lines, skip = [], False
    for line in report_text.splitlines():
        head = line.strip().lstrip("#* ").split(" ", 1)[0].rstrip(":*")
        if head == "TESTS":
            lines.append(verify.tests_section(ev))
            skip = True
            continue
        if skip and head in evidence.SECTIONS:
            skip = False
        if not skip:
            lines.append(line)
    if record:
        lines += ["", "Publication record: item %s, generation %s, head %s, evidence %s (authoritative; this text is its display copy)."
                  % (record["item"], record["generation"], record["head"][:12], record["verify_digest"][:12])]
    desc = "\n".join(lines).strip()
    if len(desc) > MAX_DESCRIPTION:
        raise PrepRefused("the description is %d characters, over Azure's %d: shorten the report before pushing" % (len(desc), MAX_DESCRIPTION))
    t = "AB#%d %s" % (int(item_id), title.strip())
    return {"title": t[:400], "description": desc, "work_item": int(item_id)}


def prepare_from_worktree(item_id, title, worktree, record=None):
    rp = os.path.join(worktree, ".verify", "report.md")
    if not os.path.exists(rp):
        raise PrepRefused("no report at .verify/report.md")
    with open(rp, encoding="utf-8") as f:
        report = f.read()
    with open(os.path.join(worktree, ".verify", "evidence.json"), encoding="utf-8") as f:
        ev = json.load(f)
    return prepare(item_id, title, report, ev, record)
