---
name: deploy-gate
description: "one deployment at a time per environment, the artifact by digest, its owner named. Used at step 16 (The lead merges; the pipeline deploys the sprint build to Test); step 23 (Freeze: release/1.8 and the first candidate; Sprint 08 starts)."
---

# deploy-gate

one deployment at a time per environment, the artifact by digest, its owner named; its protected, fail-closed manifest check, before a candidate's first deployment and at every promotion, resolves the trusted run id, the PASS, the candidate tree and the suite identity from the build manifest (one schema for every candidate, each field with its authority: the source commit and Git tree from the protected tag, the build from the protected build, the artifact and SBOM digests from the registry, the items and merges from their recorded merge turns, the suite receipt from the protected runner), and in production compares the deployment envelope's target, flags, configuration, window and change record with their own sources; its protected rollback mode, under the recorded rollback authorization (the change record's inside the health window, the PM's new one after it) and its own rollback envelope, passes the known-good build manifest

## Who

Team Lead · the platform delegate · lead-assistant

## Used at

- Step 16 · The lead merges; the pipeline deploys the sprint build to Test (Team Lead + lead-assistant → Pipelines → Test (Developer 5 as platform delegate))
- Step 23 · Freeze: release/1.8 and the first candidate; Sprint 08 starts (Team Lead → Repos → Pipelines → SIT/QA environment)

## How

- factory deploy-gate <build-manifest.json> --env <test|sit|qa|uat|preprod|prod> --receipts <dir> --artifacts <dir> [--change-record <id>]
- At cutover: factory deploy-gate <manifest> --env <env> --receipts <dir> --receipt
- Rollback: --mode rollback --authorization <file with by, role (lead or platform-delegate), reason, checkpoint>
