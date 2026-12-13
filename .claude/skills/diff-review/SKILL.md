---
name: diff-review
description: "the diff against the spec, at one revision. Used at step 13 (Sync, verify and self-review); step 15 (Review: the lead, with Codex in the independent slot)."
---

# diff-review

**Read first:** `.claude/rules/code-rules.md`, whole, before the first code file, spec or diff: the code sections of the rules this work is held to. A session loads them by itself only once it reads a code file.

the diff against the spec, at one revision

## Who

pr-reviewer · qa-verifier · security-reviewer · critic

## Used at

- Step 13 · Sync, verify and self-review (Developer 3 + critic (the hunt) + pr-reviewer + qa-verifier)
- Step 15 · Review: the lead, with Codex in the independent slot (Team Lead + critic (Codex))

## How

- Work only inside the session's binding (the item, its paths, its profile); the guard refuses the rest.
- Mark every open point [NEEDS CLARIFICATION: ...]; a guess never stands in for a person's answer.
- A hand-off to people uses the evidence shape: RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS.
- Search the changed client files for content hidden instead of removed (`hidden`, `display: none`, `visibility: hidden`, `aria-hidden` on markup the change made dead): each is a finding, and the fix deletes it.
