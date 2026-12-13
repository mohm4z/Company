---
name: code-hunt
description: "after the coder, on every task the launcher does not classify small, the critic hunts defects in the task's real files, never with the coder's model family. Used at step 13 (Sync, verify and self-review); step 21 (Bugfix: the short loop back, then the walkthrough passes)."
---

# code-hunt

**Read first:** `.claude/rules/code-rules.md`, whole, before the first code file, spec or diff: the code sections of the rules this work is held to. A session loads them by itself only once it reads a code file.

after the coder, on every task the launcher does not classify small, the critic hunts defects in the task's real files, never with the coder's model family; small means every path in the diff matches the decision table's small patterns (labels, wording and documents outside contracts/, release and rules), published with fixtures, and any risk-path pattern overrides it

## Who

pr-reviewer · qa-verifier · security-reviewer · critic

## Used at

- Step 13 · Sync, verify and self-review (Developer 3 + critic (the hunt) + pr-reviewer + qa-verifier)
- Step 21 · Bugfix: the short loop back, then the walkthrough passes (Developer 3 → critic (the hunt) → pr-reviewer (refutes) → PR → Team Lead + the blind pr-reviewer → Test → the walkthrough again)

## How

- Work only inside the session's binding (the item, its paths, its profile); the guard refuses the rest.
- Mark every open point [NEEDS CLARIFICATION: ...]; a guess never stands in for a person's answer.
- A hand-off to people uses the evidence shape: RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS.
- The hunter reads `PROMPT_HUNT.md` beside this file: the classes of defect to hunt, at most five findings each with `<file>:<line>` and the replacement code (or `NO FIX — <why>`), nothing on an ellipsis or a redaction mark, `CLEAN — no defects found.` when clean. Its findings go to `HUNT.md`, never only to stdout.
- In a task's session the hunt is one command: `factory hunt`. It sends the diff against the launch commit (every secret file left out, their count named) with the spec and `PROMPT_HUNT.md`, writes `HUNT-codex.md` in the task's folder and prints one `SEAT hunt …` line, recorded in the journal. A small task (the tag `small`) skips the hunt and the refute.
- If every asked hunter is silent, the last resort hunts the real files and the run records it (`.factory/rules-details/pipeline-and-workers.md`).
