---
name: resume
description: "Resume a task after a stop, a failure or the PC going off: read the task's stage journal and start at the first stage with no done line, never re-running what is done. Use when the developer says «كمل التاسك N» or 'resume task N' in any session, when a stage stopped, or when the developer asks where the task stands."
---

# resume — start again where the task stopped

The task's journal is `<clone>-work\<this PC>\.factory\journal\<item>.jsonl` on the PC, outside the worktree; it outlives sessions and claims.

0. **Take the task into this session.** «كمل التاسك N» works the same in any session, the one that started the task or a new
   one: run `factory resume <item>`. It finds the task's worktree and binding on this PC, refuses a revoked binding or a claim
   that moved, makes the task this session's own (no other session keeps it) and prints the worktree, the branch, the base sha,
   the paths and the journal. The work goes on here, by the worktree's absolute paths (the `dev-task` skill's steps); nothing
   else is opened or started.
1. `factory journal` in the session that works on the task (or `factory journal <item>` in any other) prints what is done, the
   fix rounds used and left, every reviewer seat, the stops, and `next`: the first stage with no `done` line. A small task
   (the tag `small`) skips argue, hunt and refute.
2. Start at `next`. A stage with a `done` line is never run again in this run; a new run is a new session, never a
   resumed one.
3. When a stage finishes, write its log first, then `factory journal done --stage <stage> --log <path>`; a fix adds
   `--round <n>`. A stage with no log on disk is refused, so a stage is never «done» on a word.
4. A stage a worker could not finish and the main session ran itself is recorded the same way, with the log of that run.
5. A stage that stops: `factory journal stopped --stage <stage> --round <n> --why "<cause>"` writes `stop-r<n>-<k>.md` in
   the task's folder; a later round reads it before trying again.
6. At most two fix rounds; the journal refuses a third. What still stands goes to the lead at the gate: fix, reject with
   a reason, or register it as a Bug.
7. A malformed line in the middle of the journal stops the read: say so and ask the lead; never guess around it. A cut
   last line (no line end) counts as absent: that stage runs again.
8. `factory cost` adds the task's token use from its sessions' transcripts to the journal; report it with the evidence.
