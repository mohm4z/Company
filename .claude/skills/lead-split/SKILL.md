---
name: lead-split
description: "The team lead splits a clarified request (the parent item lead-intake filed) into tasks on Azure Boards — each with its acceptance, the files it may touch, what it waits for and who does it — and publishes them in the sprint. Use after lead-intake, or when the lead says 'split it' or 'make the tasks'."
---

# lead-split — the spec becomes assigned tasks on Boards

**Who runs it:** the team lead, same session as lead-intake.
**Input:** the parent item id and its `SPEC.md`; the sprint (an Azure iteration path) and the developers' Azure sign-in names.
The sprint's iteration and its branch `sprint/NN` exist first (`factory sprint-start NN`, `.factory/FACTORY.md` «Each sprint»): a task starts from that
branch and its pull request goes back to it.
**Output:** `split.json` beside the spec, and one Task per piece of work under the parent, Ready, in the sprint, assigned.

## Where to cut

- **A small story is one task.** Do not split for its own sake.
- **One task = one pull request a developer finishes in 1–3 days that leaves the integration branch working when merged alone.**
- **Cut by feature: each task is a vertical slice** a user can see and its developer can try alone, from the table to the screen
  (its schema change, its server logic and endpoint, its screen, their tests). Example: «a user can set and see warehouse notes»,
  then «a user can search by note». The developer sees why the server decides what it does and ships something a user sees.
- **A layer cut (data / server / screen) only when** one slice is too big for 1–3 days, or the team has separate server and
  screen developers. Then each task's `description` says what the whole feature is and what the other half does (who builds it,
  its key), so neither developer works on a half they cannot understand.
- **Every `AC-n` is covered by at least one task**, named in that task's acceptance ("covers AC-1, AC-3"), plus the task's own checks (its tests, its migration, its contract entry).
- **Precise enough to code from without asking.** No plan comes back to the lead before the pull request: the developer's agent
  codes from this split. Each task's acceptance is observable, its paths complete, every decision taken, its developer named
  (`assigned_to`). `factory publish` refuses an acceptance naming no `AC-n`, an open point (TBD, «etc.», «if needed»,
  «appropriately», a question mark), a path that is the whole repository, and a task assigned to no one.
- **Paths do not overlap** between tasks unless one waits for the other (`order`): two developers never edit the same file at once. The guard refuses any write outside a task's paths, so list everything it needs (tests and fixtures included; for a screen task,
  the styles folder too; for a server task, the files its guards regenerate — the contract and the client's generated constants).
- **Check what your own guards pin.** A guard folder is yours alone: if a guard calls a class the task must change (a constructor,
  a method's signature), change the guard first in a task of your own, or tell the developer the signature stays.
- **What a task waits for** (`dependency_kind`, with `depends_on` naming the keys):
  - `none` — starts now.
  - `data` — needs another task's schema merged first.
  - `code` — needs another task's code merged first.
  - `contract` — builds against the contract now, merges after the provider.
  - `order` — no technical link, but must merge after.
  `factory start` refuses a `data`, `code` or `order` task until what it waits for has landed.

## How

1. Draft the tasks and show them to the lead as a short table (key, title, covers, paths, waits for, who). Ask with AskUserQuestion only where the lead must choose (who takes which task, a cut that could go two ways).
2. Write `split.json`:
   ```json
   {"feature": <parent id>, "iteration": "<Project>\\Sprint NN", "state": "Ready", "assigned_to": "<default developer>",
    "tasks": [{"key": "DB", "title": "…", "acceptance": "Covers AC-…: …", "paths": ["…"], "dependency_kind": "none",
               "depends_on": [], "assigned_to": "<developer>", "description": "…"}]}
   ```
   Keys are short and stable (`NOTES`, `NOTE-SEARCH`; `DB`, `API`, `UI` for a layer cut): they are how a republish recognises
   a task.
3. `factory publish split.json --dry-run` — read the plan (create / reuse / retire / STOP).
4. `factory publish split.json` — then run it once more: every task must say `reused` (nothing duplicated).
5. Tell each developer their item id and what it waits for. Done.

## Changing a published split

Edit `split.json` and publish again. A task whose fields changed on Boards since, or that already has a claim, a PR or landed work, is a STOP: reconcile it by hand with the developer, never by overwriting.
