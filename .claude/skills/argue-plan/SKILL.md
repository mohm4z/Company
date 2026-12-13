---
name: argue-plan
description: "routes the artifact to the other model family, at one revision. Used at step 6 (Argue the design: a blind critic of the other family); step 11 (Spec and argue in the developer's session)."
---

# argue-plan

routes the artifact to the other model family, at one revision

## Who

SA

## Used at

- Step 6 · Argue the design: a blind critic of the other family (critic (Codex) ↔ Solution Architect)
- Step 11 · Spec and argue in the developer's session (Developer 3 + spec-writer + critic)

## How

- Work only inside the session's binding (the item, its paths, its profile); the guard refuses the rest.
- Mark every open point [NEEDS CLARIFICATION: ...]; a guess never stands in for a person's answer.
- A hand-off to people uses the evidence shape: RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS.
- In a task's session the argue is one command: `factory argue`. It checks the reviewer first: missing or not signed in, it stops before the spec is argued with one line, `stopped: … finish the PC setup's «reviewer» step: …`, records the seat as not-asked and leaves the code gate closed; never argue it with the same family instead, and never skip it. Then it runs the lane spec check (a failing spec asks no model), calls Codex as `codex.md` says with the model and effort of `factory.json` «reviewer», writes `ARGUE-codex.md` in the task's folder on the PC and prints one closing line `SEAT argue codex=<answered|silent|not-asked|refused> asked=<n> answered=<n>`, recorded in the journal. A refusal (balance, quota) is not asked again in that run. Elsewhere the arguer reads `PROMPT_ARGUE.md` beside this file.
- Silent or refused: say so and record it (`.factory/rules-details/pipeline-and-workers.md`); never let the same family argue in its place unnamed.
- After the argue, the main agent rules on each finding and records it under the spec's AMENDMENTS («- A<n> R<k>: … weighed: … checked: `<path>:<line>`»). A finding that adds something a user sees, or costs a table, a column or a new mechanism, goes to the lead; the plan sent to the lead says what the argue changed.
