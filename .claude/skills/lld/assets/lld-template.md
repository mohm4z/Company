<!--
the project LLD. Copy to the output path and fill it; delete each comment as its section is filled. A section that does not
apply says «Not applicable — <why>» and stays, so a reader knows it was considered. Every table ends with a Source column
(`path:line`, Azure row, test name). Names of the code in backticks; a name not in the code yet is followed by (new) —
its approval is recorded in the tables — another product's by (external), a removed one by (historical).
Every diagram has a visible caption line under it: *Figure <n> — <title>. Key: … .*
Viewpoints after IEEE 1016-2009 (composition, dependency, information, interface, interaction, state, algorithm, resource).
-->
# <Piece> — Low Level Design

| | |
|---|---|
| Version | v<N> — <YYYY-MM-DD> |
| Piece | <VERB /api/... / feature / job / screen> in the <Module> module |
| Tense | <as-built at commit <short sha>, worktree clean / with changes under …> or <to-be for Azure <row>> |
| Story | <Azure story id, its state, read on <date>> or «none — the rows that shaped it: <ids, from the register or the code's comments>» |
| Refines | <HLD file and section> or «no approved HLD — nearest design source: …» |
| Author | <name>, with Claude |
| Status | Draft / Reviewed / Accepted |

**Change log**

| Version | Date | Change |
|---|---|---|

## 1. Scope and trace
<!-- What the piece does in two sentences, in the business's words. Goals and non-goals. -->

| Requirement (story criterion, row, rule) | Scenario | Design element (section) | Test | Source |
|---|---|---|---|---|

## 2. Components
<!-- One container at a time. 2.1 the API container's components this piece uses (controller, contract interface,
service, repositories, ports, job) with arrows out to the stores and outside systems. 2.2 the browser client's (route,
page, hook, endpoint function) when the piece has a screen. Types and their members belong to §6 and §4, not here. -->

### 2.1 In the API

```mermaid
flowchart LR
```

*Figure 1 — <Piece>: components in the API. Key: …*

| Component | Project / folder | Responsibility | Registered by | Approval | Implementation | Source |
|---|---|---|---|---|---|---|

### 2.2 In the client

| Component | File | Responsibility | Source |
|---|---|---|---|

## 3. API contract
<!-- One block per endpoint. -->

| | |
|---|---|
| Route and verb | `VERB /api/...` |
| Permission | `PermissionCodes.X` (or anonymous — and why) |
| Page port scope | None / Optional / Required |
| Idempotency | key or «none — why» |
| Concurrency token | name or «none — why» |
| Paging | ceiling or «not paged» |
| Existing callers | the client functions and screens that call it — what a change would break |

**Request**

| Field | Bound from (route / query / body / header / form) | Type | Nullable | Required | Default | Rule (range, format) | Enforced in | Source |
|---|---|---|---|---|---|---|---|---|

**Outcomes** — every status the caller can see, the ones produced before the action included

| Status | When | Produced by (middleware / action / framework) | Media type | Body (envelope `data` / `errors`, empty, file stream + headers) | Catalogue error | Scenario | Source |
|---|---|---|---|---|---|---|---|

**Answer fields** (the success body)

| Field | Type | Nullable | Meaning | Source |
|---|---|---|---|---|

## 4. Scenarios
<!-- One sequence diagram per scenario, S1 the happy path, then at least one failure. Participants are the real classes. -->

### S1 — <name>

```mermaid
sequenceDiagram
```

*Figure 2 — S1 <name>. Key: solid arrow = call, dashed = answer, `alt` = failure path.*

### S2 — <a failure> <!-- one heading and one diagram per scenario; a failure that differs from S1 by one step may be an
`alt` block inside S1 instead, named there -->

**What runs together and what waits** <!-- the groups started together, the order a rule or a transaction forces, the bound -->

## 5. State
<!-- Only where a status changes. A state the workflow engine owns cites the definition and its version. -->

```mermaid
stateDiagram-v2
```

*Figure 3 — <entity> states. Key: …*

| From | To | Trigger | Guard evaluated (`path:line`) | Who may | Commits in the same transaction | Side effects | Refused outcome | On retry | Scenario | Test |
|---|---|---|---|---|---|---|---|---|---|---|

## 6. Rules and algorithms
<!-- Each business rule: the one place it is enforced, how the screen learns of it (a flag), its test. A decision table
or pseudocode where the logic branches. -->

| Rule | Enforced in | Screen learns by | Scenario | Test | Source |
|---|---|---|---|---|---|

## 7. Data
<!-- From DATA-DICTIONARY: the tables and columns read and written, the repository methods, the query shapes, the indexes
they rely on, the transaction owner, the seed rows, what a delete does across modules. -->

| Table.Column | Read / write | Repository method | Index / constraint | Source |
|---|---|---|---|---|

## 8. Asynchronous work and integration
<!-- Jobs (arguments are ids), outbox entries, events, outside ports: timeout, retry, idempotency key, the failure state,
the calls log, the mock's cases. -->

| Step | Mechanism | On failure | Scenario | Source |
|---|---|---|---|---|

## 9. Security and audit

| Concern | How this piece handles it | Source |
|---|---|---|
| who may call | | |
| which rows the caller may see | | |
| input validation (server) | | |
| sensitive fields, logging and masking | | |
| uploads and downloads (size, type, content, the type served back) | | |
| audit lines written | | |

## 10. Caching, configuration and performance

| Item | Detail | Source |
|---|---|---|
| cache keys, lifetime class, what clears them | | |
| settings read (keys only) | | |
| queries per request, N+1 risk, payload size | | |
| budget (from «The numbers») and how it is measured | | |

## 11. Client
<!-- The endpoints.ts function, the hook and its query key, the answer type file, the screens that use it and their
loading / empty / error / success states, the ar.ts keys, what is invalidated after a write, offline behaviour. -->

| Item | Name | Source |
|---|---|---|

## 12. Tests

| Test (project / class / method) | Layer | Proves | Scenario | Exists / to write (fails first) | Source |
|---|---|---|---|---|---|

## 13. Reuse, cleanup and findings

| Kind (reused / to delete / finding) | Item | Why | Row |
|---|---|---|---|

## 14. Open questions, answers and proposals
<!-- [NEEDS CLARIFICATION: …] lines while open (a blocking one keeps the document from Accepted); each answer as a dated
«Q → A» line, applied where it belongs; conflicts found; and anything beyond the story that waits for the lead's word,
with its cost (a schema change, a new table or mechanism said in its own text) and its approval status. -->

## 15. Verification

| Check | Scope | Result |
|---|---|---|
| Reference lint (`check_refs.py`; `--final` when Accepted), run after the last edit | every cited name, path, route, `path:line` | <its summary line> |
| Claim review | outcomes, rule locations, guards, tests, the trace | <n> confirmed, <n> corrected, <n> open |
| Reader test | 5 questions | <n> answered from the document, <n> correct against the code; failed ones re-asked after the fix |
| Second opinion | <Codex, if the lead asked> | <verdict> |

**Claim ledger**

| # | Claim (section) | Evidence (`path:line`, test) | Verdict (confirmed / corrected / open) |
|---|---|---|---|

<!-- Then every UNVERIFIED line in the one format. -->
