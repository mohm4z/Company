# Copilot instructions

Follow the engineering rules of this repository: [`AGENTS.md`](../AGENTS.md), then
[`docs/knowledge-base/00-CONSTITUTION.md`](../docs/knowledge-base/00-CONSTITUTION.md) and the layer files listed in
[`docs/knowledge-base/README.md`](../docs/knowledge-base/README.md). For a business feature, copy the reference slice
Sales → Customers (`backend/Services/Sales`, `frontend/src/modules/sales/features/customers`); other kinds of work have
their own reference in Constitution Article 1.1 (Workflow integration: Recipe L). Endpoint protection by caller:
Constitution 6.1; stale edits (`409`, or `If-Match` → `412` / `428` in Integration): 7.2; idempotency decisions and the
one-time-secret exception: 7.3. Code, comments and docs in English.
