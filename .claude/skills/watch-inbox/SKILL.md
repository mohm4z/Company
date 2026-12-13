---
name: watch-inbox
description: "Watch what waits for this PC's person on Azure Boards and Repos every 10 minutes and say only what is new, never an item twice. Use when the developer or the lead says 'watch my inbox', 'tell me when a task comes', 'راقب المهام' or 'راقب الإنبوكس'."
---

# watch-inbox — say what is new, once

**Who runs it:** the developer or the lead, in a Claude Code session on their own PC.
**Why:** a message between Claude sessions reaches only the same PC; Azure is the team's shared channel, so each PC asks it.
**Input:** for a developer, the clone (the person is the token's, the PC this computer's; neither is asked). **Output:** a short note each time something new waits.

## How

1. **Start the loop** with Claude Code's own loop:
   `/loop 10m run factory inbox --repo <my clone> --json --new and tell me only what it lists`
   (the lead leaves out `--repo`). `--new` keeps the seen list on the PC (`<clone>-work\<this PC>\.factory\inbox-seen.json`): an entry
   shown once is never listed again; a changed one (a new vote, a new note, a new push) is listed once more.
2. **Each round:** an empty list says nothing at all. Otherwise one line per entry: its `why` and its `next` command, in the
   answer language. Never repeat an entry from an earlier round, and never list what the seen list filtered.
3. **A developer's new `start` entry** may be acted on at once, in this same session and only when it works on no task: run the
   `dev-task` skill on it up to the code gate (its `factory start`, then the task's own spec until `spec-check` passes, the
   argue (`factory argue`) and `factory code-gate`). No lead approval is waited for: the lead
   reviews at the pull request. One task at a time, and never a task listed as `waits`.
4. **The lead's entries are notices only:** `merge`, `sync`, `request` and `stale` are told, never acted on. The loop never runs
   `factory merge`, `factory sync-pr`, a vote or an approval by itself; those stay the lead's word.
5. **Stop** when the person says so (stop the loop), or when `factory inbox` is refused twice in a row: say the refusal once
   and stop.

## When the PC is off

Nothing watches. Azure's own e-mail notifications are the fallback: a work item assigned to you, and a pull request review
requested of you or changed (Azure DevOps → User settings → Notifications).

## Never

- Merge, approve, vote, push or complete anything because an entry appeared.
- Start a second task while this session works on one, or a task that waits for another to land.
