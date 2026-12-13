---
name: troubleshoot
description: "When a stage will not run: the symptom, its cause and the fix, for workers, Codex, locks and builds. Use when a worker returns nothing, a report does not match the disk, a server dies with the session, a lock is left behind or a tool disappears mid-session."
---

# troubleshoot — if a stage will not run

| Symptom | Cause | Fix |
|---|---|---|
| A worker returns at once with no findings | it was asked to read outside its workspace and was refused | copy the prompt into its folder and pass a relative path |
| A worker reports success and the result is not there | its brief lacked the path, the branch or the port, and it worked somewhere else | put every path and name in the brief (`worker-brief`); check with `git rev-parse`, `curl`, a row count — never re-run a git sequence or a deploy on a void report, it is not idempotent |
| A worker reports a server healthy and the port is dead | it started the server inside a session's process tree, which ended with the worker | start it detached and hidden (`.factory/rules-details/environments-and-delivery.md` «Running locally»), from a stable folder; prove the port with `curl`, not `netstat` |
| A worker is silent past its limit | queued, stuck or reading too much | drop it, do the step here, say so in one clause |
| `codex: command not found` | the CLI is bundled with the desktop app in a build-numbered folder, not on PATH | glob it (`.claude/skills/argue-plan/codex.md`) |
| Codex wrote nothing to the `-o` file | it answered on stdout only, or the time limit cut it | read its log; a silent limit is a drop, said in one clause |
| The `-o` file says only «Couldn't write … read-only sandbox» | the prompt asked Codex to write a file under `-s read-only` | ask for the findings in the final message, never a file |
| A model replies in another language | the account's language | end the prompt «Respond in English.» |
| A run stops with a stage, its round and a reason | that stage's agent, command or record failed; no later stage ran | read the task's logs, repair the cause, start the run again: it resumes at that stage (`resume`) |
| A command ends «lock not taken … (held by …)» and no such step runs | a killed command left its lock behind | make sure nothing of the named owner runs, then remove that lock by hand |
| A build fails with a file-lock error | the app is running and holds its own DLL | stop it, build, restart |
| A wrapper says `exit=0` and the step failed | the wrapper's exit is not the step's | read the step's own exit line or the file it should have written |
| A verification tool refuses or disappears mid-session (a browser pane, a device, a preview) | a permission state or a classifier, not the action | do not retry the same call; reason from the source and report the step `UNVERIFIED — <check> — <why> — <what stands in for it>` |
