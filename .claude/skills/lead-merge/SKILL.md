---
name: lead-merge
description: "The lead's AI reviews each task's pull request on the lead's PC and merges it, returns it or escalates it with no click from the lead (factory review-pr); the release pull request into the main branches stays the lead's own approval. Use when the watch loop or the inbox lists a PR ready for review, when the lead says 'review PR N', 'merge N' or a developer reports a PR, and for the sprint's release."
---

# lead-merge — the auto review of task PRs, and the lead's release

**Read first:** `.claude/rules/code-rules.md`, whole, before the first code file, spec or diff: the code sections of the rules this work is held to. A session loads them by itself only once it reads a code file.

**Who runs it:** the lead's agent, on the lead's PC, with the lead's token: under the lead's standing word it merges task pull
requests into the integration branch on its own. **Input:** the PR number (the watch loop and `factory inbox` give it).
**Output:** one line of `review-log.jsonl`: the PR merged (squash) and its task landed, returned to the developer, held, or
escalated to the lead. The release pull requests into the main branches are never this loop's: they stay the lead's own hand.

## The auto loop: one task PR

1. **`factory review-pr <pr>`.** It refuses a PR that is not a task's (into a main branch, or not into the
   integration branch). It reads the PR, its one task's acceptance and the story's acceptance, opens a worktree at the PR's
   head, runs the Codex hunt over the PR's diff (`SEAT hunt …`), and checks what only the lead decides. It writes
   `packet.json` in `<clone>-work/<this PC>/.factory/reviews/<pr>/`: the files, the worktree, the hunt's answer file, the acceptance, the
   escalations found so far. Nothing in Azure changes. This is the first time anyone sees the task's work: no plan came before.
2. **Your review** in the packet's worktree, the diff against the acceptance, line by line:
   - every `AC-n` the task covers has a test that proves it, and the PR's evidence shows those tests ran and passed;
   - nothing outside the task's paths; no file left unused; no copy of something that already exists;
   - every addition beyond the task: it must be listed under SCOPE in the report; name each one under `additions`, listed
     or not, with its paths;
   - refusals answer with the right status and code; the screen shows loading, empty, error and success;
   - no secret, no personal value in code, tests or logs; a contract change is additive;
   - before reading changed `.cs` files, run `.claude/skills/analyzing-dotnet-performance/SKILL.md` and
     `.claude/skills/optimizing-ef-core-queries/SKILL.md` over them;
   - no client content hidden instead of removed (markup kept behind `hidden`, `display: none` or `aria-hidden`).
3. **The refute** (`.claude/skills/refute-findings/SKILL.md`) over your findings and every finding in Codex's answer: each is
   confirmed, refuted with its why, or disputed. A disputed one is argued again with Codex, up to the argue rounds (Project
   values: Round and time limits; `factory.json` `review.argue_rounds`, 2 by default); `rounds` counts them.
4. **Write `findings.json`** beside the packet:
   `{"artifact_type": "pr-review", "schema_version": 1, "pr": <n>, "head": <the packet's head>, "acceptance": "checked",
   "refute": "done", "findings": [{"title", "file", "line", "what", "fix", "source": "claude" | "codex", "verdict":
   "confirmed" | "refuted" | "disputed", "rounds", "why", "severity"}], "additions": [{"what", "paths": [...]}], "outcome":
   null | "back" | "bug" | "task"}`. A confirmed finding needs an outcome: **back** to the developer when the task is not done
   as asked; a **bug** (with a Severity) or a **task** for what can land later, assigned to the developer and linked to the PR.
   Never fix the developer's code yourself.
5. **`factory review-pr <pr> --apply`** acts on it, in this order:
   - **escalated** — a change beyond the task touching schema, API contract, permissions or exposure; a protected path; a
     conflict between tasks (another open PR into the same branch changes the same file, or the merge conflicts); a
     disagreement still disputed after the argue rounds. The PR is left open with a comment saying why: the lead decides it.
   - **returned** — any confirmed finding: never merged. One PR comment per finding, then the outcome (`factory activate` and
     `factory note` for back; `factory add` rows with `"assigned"` and `"pr"` for a bug or a task).
   - **held** — the hunt did not answer, the PR's own facts refuse it, or CHECK on its head is red: left open, with a comment.
   - **merged** — all green: a comment «approved by the lead's AI: review + Codex + CHECK on tree <id>», then the same path
     as `factory merge`: CHECK again on the head in a fresh worktree, the lead's vote, a squash of exactly that head, the
     task marked landed.
   A disputed finding inside the rounds is refused: argue again first. The same head is never returned or escalated twice.
6. Tell the developers whose tasks waited for a merged one that they can start.

## The lead's day

`factory review-pr --summary [--since <YYYY-MM-DD>]` prints what was merged, returned, held and escalated,
one line of why each. An escalated PR is the lead's: the lead merges it by hand with `factory merge <pr>` once it is ruled on,
or sends it back with `factory activate` and `factory note`.

## The release: the lead's own hand

At the sprint's end, CHECK whole on the integration branch (`factory verify --full`), then `factory release-prs`: one pull
request per main branch, never completed by a command. The lead reviews and approves each one by hand in Azure.

## Several tasks together: the gate

To check tasks together before merging their pull requests: `factory gate <name> --repo <repo> --base origin/<integration>`
cuts a gate worktree; `factory gate-merge <name> --ref origin/<task branch>` merges one at a time (the commit
before each is recorded in `<name>.json`); then CHECK once in the gate. To bring the main branch
into the integration branch: a pull request from it, completed with «Basic merge (no fast-forward)»; on a conflict,
`factory sync --worktree <wt>` on a branch made from the integration branch, then that branch's pull request
(`.factory/FACTORY.md` «Each sprint»).

## Never

- Merge with a confirmed finding, a failing check or by overriding a policy; approve a PR you have not read.
- Decide an escalated PR, or complete a release pull request into a main branch: both are the lead's.
