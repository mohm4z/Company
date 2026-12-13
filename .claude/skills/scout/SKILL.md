---
name: scout
description: "a Sonnet pass first writes SCOUT.md: the item and its story quoted with their date, code excerpts proved against the files, the touch list and a baseline table. Used at step 11 (Spec and argue in the developer's session)."
---

# scout

a Sonnet pass first writes SCOUT.md: the item and its story quoted with their date, code excerpts proved against the files, the touch list and a baseline table

## Who

developers

## Used at

- Step 11 · Spec and argue in the developer's session (Developer 3 + spec-writer + critic)

## How

- Work only inside the session's binding (the item, its paths, its profile); the guard refuses the rest.
- Mark every open point [NEEDS CLARIFICATION: ...]; a guess never stands in for a person's answer.
- A hand-off to people uses the evidence shape: RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS.
- The scout follows `PROMPT_SCOUT.md` beside this file, on the cheaper worker model at medium effort (a sub-agent takes no effort flag, so the effort is written in its brief), read-only on the repository. The brief gives four inputs: the row's id, its text, its GOAL and the candidate files.
- It writes `SCOUT.md` beside the spec: the story read with its date, the seven CONTEXT subheadings (excerpts copied byte for byte), the Baseline table, the Touch list and the tests to extend, ending «files read: <k>».
- The Baseline counts need a command the spec-writer profile cannot run (no Bash); the main agent runs them with a scratch work folder, or has the command-runner run them, and fills the table.
