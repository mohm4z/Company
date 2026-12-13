---
name: migration-gate
description: "at every DB-bearing deployment: schema check, backup and restore readiness, apply under the pipeline identity, data check, smoke. Used at step 16 (The lead merges; the pipeline deploys the sprint build to Test); step 23 (Freeze: release/1.8 and the first candidate; Sprint 08 starts); step 24 (SIT: engineering tests the pinned candidate); step 28 (Pre-production: regression, the performance result, the rehearsal); step 31 (Production release)."
---

# migration-gate

at every DB-bearing deployment: schema check, backup and restore readiness, apply under the pipeline identity, data check, smoke

## Who

Team Lead · the platform delegate · lead-assistant

## Used at

- Step 16 · The lead merges; the pipeline deploys the sprint build to Test (Team Lead + lead-assistant → Pipelines → Test (Developer 5 as platform delegate))
- Step 23 · Freeze: release/1.8 and the first candidate; Sprint 08 starts (Team Lead → Repos → Pipelines → SIT/QA environment)
- Step 24 · SIT: engineering tests the pinned candidate (Team Lead + Developers 4 and 5 + qa-verifier)
- Step 28 · Pre-production: regression, the performance result, the rehearsal (Team Lead + QA Engineer + Developer 5 + lead-assistant)
- Step 31 · Production release (Team Lead → Pipelines → Production)

## How

- factory migration-gate --base <base>
- A model change needs its migration and snapshot from the launcher's pinned generator, and a manifest entry (kind expand/contract/data, reversible, applies_to).
