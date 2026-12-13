---
name: spec-feature
description: "the lane spec: what changes, where, the tests, what is untouched. Used at step 11 (Spec and argue in the developer's session); step 21 (Bugfix: the short loop back, then the walkthrough passes); step 26 (The prerelease fix on release/1.8 makes v1.8-rc.2)."
---

# spec-feature

the lane spec: what changes, where, the tests, what is untouched

## Who

developers

## Used at

- Step 11 · Spec and argue in the developer's session (Developer 3 + spec-writer + critic)
- Step 21 · Bugfix: the short loop back, then the walkthrough passes (Developer 3 → critic (the hunt) → pr-reviewer (refutes) → PR → Team Lead + the blind pr-reviewer → Test → the walkthrough again)
- Step 26 · The prerelease fix on release/1.8 makes v1.8-rc.2 (Team Lead → Developer 2 → PR into release/1.8 → rc.2; forward-port to main)

## How

- Work only inside the session's binding (the item, its paths, its profile); the guard refuses the rest.
- Write the lane's plan from `SPEC_TEMPLATE.md` beside this file (template 3): STORY with its date and AC lines, CLARIFICATIONS, GOAL, typed FILES, CONTEXT (eight subheadings; «Current code» excerpts byte for byte from the worktree), numbered REQUIREMENTS (slices with a checkpoint above six numbers), COVERAGE with its Tests table and the tagged edge cases, REUSE, DELETED, DONE WHEN (Proof P-ids, Gate checks, Baseline), RULES, and AMENDMENTS after the argue. No adjective stands for a number; no Assert cell says «works», «correct» or the like.
- Copy the scout's `SCOUT.md` into CONTEXT as it stands (the excerpts unchanged), then check by hand every point it left unsettled.
- A small finding met while writing the spec or in the hunt becomes a numbered requirement with its file and test; one left standing goes to the fix round.
- Run `factory spec-check <SPEC.md> --kind lane --root <worktree>` until it passes, before the argue.
- Mark every open point [NEEDS CLARIFICATION: ...]; a guess never stands in for a person's answer.
- A hand-off to people uses the evidence shape: RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS.
