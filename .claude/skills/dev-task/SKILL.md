---
name: dev-task
description: "A developer takes one Azure Boards task from claim to an open pull request: start the task's worktree, write the failing test, code inside the task's paths, verify, write the report, commit, finish. Use when a developer says 'bring me my tasks', 'what is on me', 'هات التاسكات اللي عليّ', 'start task N', 'work on N' or 'finish N'."
---

# dev-task — one task, from claim to pull request

**Read first:** `.claude/rules/code-rules.md`, whole, before the first code file, spec or diff: the code sections of the rules this work is held to. A session loads them by itself only once it reads a code file.

**Who runs it:** the developer the task is assigned to, on their own PC, from their clone of the product repository.
**Input:** the task id, or none («bring me my tasks»). **Output:** a pull request linked to the task, its description the report and the evidence.

## Where the work runs

In this session, the one the developer is talking to (the desktop app or the CLI): spec and argue here; the `coder` is a
sub-agent of this session; verify, report, commit and finish are commands this session runs against the worktree (`-C <worktree>`,
`--worktree <worktree>` or a `cd` into it). Never a terminal, and never another claude process. In the desktop app you may
offer, as a choice after step 1, to open it as its own session in the sidebar (a new session told «كمل التاسك <id>»); the default,
and the answer when the developer does not choose, is this session.

The guard finds the task by the path a write lands in: inside `<clone>-work\<pc>\wt\<id>\` it is judged by task <id>'s
paths and code gate; while this session works on a task, nothing else in the clone is written. One task per session.

## How

0. **No id given** («bring me my tasks», «هات التاسكات اللي عليّ»): run `factory inbox --repo <my clone>` and
   show its list as it is: tasks to start, tasks the lead sent back with a note, your pull requests with review comments or a
   vote, tasks that wait for another task to land. A task that waits is never started: say what it waits for. Then take the
   first `start` line: its command is step 1, then steps 2–8 (a `returned` or `review` line is step 9 on that task). Nothing
   listed: say so and stop.
1. **Start.** `factory start <id> --repo <my clone>` (fetch first: `git -C <my clone> fetch origin`), run by this session.
   It claims the task, prepares a worktree on `<kind>/<id>-<slug>` (`task/`, `bug/`, `story/`, `enhancement/`) from the
   sprint's branch `origin/sprint/NN`, its PR's target, with its binding, and makes the task this session's own. It prints
   the worktree, the branch, the base sha and the paths: keep them for the steps below. Refused while a task it waits for has
   not landed: say which, and stop. Steps 2–8 run in this session, with no terminal and no command typed by the developer.
2. **Read the task.** `factory show` (no id: this session's task and its parent story, read by this session itself, never
   asked of the developer): its acceptance and paths, and the parent item's spec (its acceptance field): the `AC-n` this task
   covers are the definition of done. Read the code the paths name before writing.
2b. **Spec, argue, gate.** Write the task's lane spec at `specs/<feature>/tasks/<id>/SPEC.md` (`spec-feature`, from the
   scout's `SCOUT.md`) until `factory spec-check <SPEC.md> --kind lane --root <worktree>` passes; argue it (`factory argue`,
   `argue-plan`; a task tagged `small` skips it) and answer each finding in the spec. If it prints `stopped: …` (the
   reviewer is missing or signed out on this PC), stop there: tell the developer that line as it is, the setup step to
   finish (the PC setup's «reviewer» step: `pc-setup`, then `codex login`), and run `factory argue` again once they say it
   is done. Never skip the argue and never argue it with another model of the same family. Then `factory code-gate` in the session:
   until it passes, the guard refuses every source write, and a spec changed afterwards closes the gate until you run it again.
   No plan goes to the lead: he reviews the pull request. The task's split leaves nothing to guess; a point it truly leaves
   open goes to the lead as one question on the task (`factory note`), never a guess. Something you add beyond the task is
   allowed: list it under SCOPE in the report.
3. **Test first.** For each criterion, write the test that fails today; run it and see it fail.
4. **Code** until those tests pass: the `coder` sub-agent (model `opus`, described «Lane <id> Opus …») writes the tests
   and the code, by the worktree's absolute paths; its brief names the worktree, the paths, the spec and the base sha. A schema change: restore once in the new worktree (`dotnet restore`), then generate the
   migration with the repository's own command (its rules file names it, e.g. `dotnet ef migrations add <Name> …`), never by hand,
   and add its manifest entry (its hashes as the migration guard computes them: the file's UTF-8 text without its BOM, LF line
   ends — check the formula against an existing entry first). Stay inside the task's paths (the guard refuses a write outside them). Reuse before adding:
   search for an existing service, query, component, label or error before writing a new one. Delete what your change leaves unused.
5. **Verify.** `factory verify --base <the base sha the start printed> --worktree <worktree>` (a command worker runs it): conflict markers, the solution's test
   inventory, the build, the type check, the lint ratchet, the selected tests, the client build and the vulnerable-package check,
   in that order; the first red step skips the rest. Fix until it passes. A Bug adds `--at-base tests`: its new tests must fail
   on the base (the fail-first proof). A red you think was there before: `--at-base plain`. Never edit `.verify/evidence.json` by hand.
6. **Report.** Write `.verify/report.md` with these lines: `RESULT:` what now works · `SCOPE:` the files · `REUSE:` what you searched
   and reused · `CLEANUP:` what you deleted · `TESTS: regenerated from the evidence.`, then one line per test you added or changed,
   «<test> — <file>:<line>», so the verifier opens each without searching · `MODELS:` who wrote what · `UNVERIFIED:` what
   you could not check, or none · `RISKS:` or none. The report becomes the PR's description with the tests added, and Azure takes
   4000 characters at most: keep the report near 2500 (short sentences; name files by group, not one by one).
7. **Commit** the files by name (`git -C <worktree> add <file> …`, never `-A`), message `AB#<id> <what it does>`
   (`git -C <worktree> commit -m …`).
8. **Finish** — this session runs `factory finish <id>`: verify again, push, open the PR. Refused without the report or
   with a failing verify. Tell the developer the PR number to send the lead. The session is then free of the task.
9. **Review comments:** `factory resume <id>` (any session; the `resume` skill), fix in the same worktree, commit, and
   `factory finish <id>` again (the same PR is refreshed).

## Never

- Push, merge or approve by hand; force-push; skip a hook; work on someone else's task.
- Change a file outside the task's paths, a migration by hand, or the contract file outside a task that lists it.
