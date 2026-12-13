# Copilot instructions

Follow the engineering rules of this repository: [`AGENTS.md`](../AGENTS.md), then [`CLAUDE.md`](../CLAUDE.md),
[`.claude/rules/code-rules.md`](../.claude/rules/code-rules.md) and the area files listed in
[`.factory/rules-details/code/README.md`](../.factory/rules-details/code/README.md). For a business feature, copy the reference slice
Sales → Customers (`backend/Services/Sales`, `frontend/src/modules/sales/features/customers`); other kinds of work have
their own reference in Code rules Article 1.1 (Workflow integration: Recipe L). Endpoint protection by caller:
Code rule 6.1; stale edits (`409`, or `If-Match` → `412` / `428` in Integration): 7.2; idempotency decisions and the
one-time-secret exception: 7.3. Code, comments and docs in English.
