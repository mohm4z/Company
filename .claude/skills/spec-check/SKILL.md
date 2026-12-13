---
name: spec-check
description: "the factory CLI lints the claimed lane's specs/<feature>/tasks/<item-id>/SPEC.md, its fixed sections (numbered, measurable requirements, the coverage table, done-when with its proof) before any argue. Used at step 11 (Spec and argue in the developer's session)."
---

# spec-check

the factory CLI lints the claimed lane's specs/<feature>/tasks/<item-id>/SPEC.md, its fixed sections (numbered, measurable requirements, the coverage table, done-when with its proof) before any argue

## Who

developers

## Used at

- Step 11 · Spec and argue in the developer's session (Developer 3 + spec-writer + critic)

## How

- factory spec-check specs/<feature>/tasks/<item>/SPEC.md [--kind defect]
- A lane's plan (the template `.claude/skills/spec-feature/SPEC_TEMPLATE.md`, marker `<!-- spec-template: 3 -->`): factory spec-check <SPEC.md> --kind lane --root <the task's worktree>. The excerpts under CONTEXT «Current code» are read from that worktree, cut from the fetched base, never from the main tree; exit 0 passes, 1 lists each failure with its code (S1–S20), 2 means the file or the root cannot be read.
- Fix every problem it lists before any code.
