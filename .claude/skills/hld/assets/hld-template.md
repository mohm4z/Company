<!--
the project HLD — internal variant. Copy this file to the output path and fill it; delete each authoring comment as its section
is filled — but keep the «Template» line under the title, which is the licence's attribution, not guidance.
Every table ends with a Source column. A section that does not apply says «Not applicable — <why>» and stays.
Every diagram has a visible caption line under it: *Figure <n> — <title>. Key: <shapes, line styles>.*
-->
# <Scope> — High Level Design

*Template: section structure adapted from the arc42 template by Gernot Starke and Peter Hruschka (https://arc42.org),
licensed CC BY-SA 4.0 (https://arc42.org/license); the template adaptation is under the same licence. The design content
in this document is the project's own.*

| | |
|---|---|
| Version | v<N> — <YYYY-MM-DD> |
| Scope | <platform / system / module — Azure <row>> |
| Tense | <as-built at commit <short sha>; the paths read clean / with uncommitted changes under <paths>> or <target, as of <date>> |
| Author | <name>, with Claude |
| Reviewers | <names, and Codex if it argued> |
| Status | Draft / Reviewed / Accepted |

**Change log**

| Version | Date | Change |
|---|---|---|

## 1. Purpose, scope and readers
<!-- Two or three sentences: what this scope is for, in the business's words. Then what is inside and what is outside. -->

| Reader | Their concern | Answered in |
|---|---|---|

**Goals** · **Non-goals** <!-- what this design deliberately does not do, so nobody reads it as an omission -->

## 2. Quality goals
<!-- The three to five that shape this scope, ranked, each as a scenario (arc42 §10 style). An objective nobody approved
is written «not set» and listed in §13 — never guessed. -->

| # | Quality goal | Scenario: stimulus · environment (load, data, which environment) | Response measure (threshold) | Mechanism | Evidence (test / measurement, date) | Status (in force / approved, not yet measured / not set) | Owner | Source |
|---|---|---|---|---|---|---|---|---|

## 3. Constraints
<!-- What the design may not choose: the stack, Oracle only, nothing reaches the internet, the old system untouched, one
central deployment… Cite the CLAUDE.md section by name; do not restate the rule's text. -->

| Constraint | Consequence for this scope | Source |
|---|---|---|

## 4. Context
<!-- C4 level 1: the people (roles) and the outside systems around this scope, and what crosses each line. -->

```mermaid
flowchart LR
```

*Figure 1 — <Scope> in its context. Key: rounded box = person or role; box = the project; hexagon = outside system; arrow = what crosses, with its technology.*

| Neighbour | Kind | What crosses (direction, technology) | Failure behaviour | Source |
|---|---|---|---|---|

## 5. Solution strategy
<!-- The few choices that explain everything after: modular monolith, modules by contract, data ownership, the workflow
engine, the outbox, the cache… Each with the quality goal it serves and its decision row. -->

| Choice | Serves | Decision (date, Azure row) |
|---|---|---|

## 6. Building blocks
<!-- One abstraction per diagram (C4). 6.1 containers: what runs or stores data separately — the API (which also serves the
client's files), the browser client, the Oracle schemas this scope owns, Redis, Kafka, the mock… 6.2 (module scope) a
component diagram of the API container only: the module's components, the contracts of the modules it calls, and arrows
out to the stores of 6.1. A schema or a tool is never a component. Source layout (projects) is a table, not a box. -->

### 6.1 Containers

```mermaid
flowchart TB
```

*Figure 2 — <Scope>: containers. Key: …*

| Container | Technology | Responsibility | Talks to (verb, technology) | Status (built / approved, not built / proposed) | Source |
|---|---|---|---|---|---|

### 6.2 Components of the API container

```mermaid
flowchart TB
```

*Figure 3 — <Scope>: components inside the API. Key: …*

| Component | Project (source layout) | Responsibility | Depends on (through which contract) | Never holds | Status | Source |
|---|---|---|---|---|---|---|

### 6.3 Edges: built, approved, transitional

| Edge | Built (inventory) | Approved (decision) | Transitional exception — owner row, retirement condition | Held by (test) | Source |
|---|---|---|---|---|---|

## 7. Runtime view
<!-- Two to four journeys that matter most, each a sequence diagram and three lines of prose. Include one failure path
(an outside system down, a duplicate request, a concurrency loss). -->

```mermaid
sequenceDiagram
```

*Figure 4 — <journey>. Key: solid arrow = call, dashed = answer, `alt` = failure path.*

## 8. Data view
<!-- Ownership, not columns: which schema and tables this scope owns, which ids it receives from other modules, how a
delete or a missing id is handled, retention. Columns belong to the LLD. -->

| Data | Owner (schema) | Others reach it through | Retention | Source |
|---|---|---|---|---|

## 9. Integration view
<!-- Every outside system this scope touches: the port (contract interface), the adapter, the channel, the mock, the
failure state the movement keeps. -->

| Outside system | Port | Channel and technology | Timeout / retry / idempotency | When it is down | Source |
|---|---|---|---|---|---|

## 10. Deployment view
<!-- Where it runs: the environments, the Kubernetes objects, the stores and tools it needs. Names only — never a host
address, connection string or secret. -->

```mermaid
flowchart TB
```

*Figure 5 — <Scope>: deployment. Key: …*

| Environment | What runs | Differs by | Source |
|---|---|---|---|

### 10.1 Continuity
<!-- For each failure that matters: what keeps working, who restores it (the project, or which team — the rules' «What the project owns
in operations», `.factory/rules-details/`), how anyone knows it recovered, and the recovery objective only where one was approved. -->

| Failure | Degraded behaviour | Restored by | Recovery seen by | Objective (approved / not set) | Source |
|---|---|---|---|---|---|

## 11. Cross-cutting concepts
<!-- One short paragraph or a row each, only where this scope does something specific: authentication and permissions,
errors and the API envelope, audit and technical logs, caching and its clearing, concurrency and idempotency, offline,
background work, realtime, configuration and settings, Arabic/RTL. Point to the CLAUDE.md section for the rule. -->

| Concept | What this scope does | Rule (CLAUDE.md section) | Source |
|---|---|---|---|

## 12. Decisions

| Decision | Date | By | Azure row | Consequence | ADR |
|---|---|---|---|---|---|

**Proposed decisions — waiting for the lead's word** <!-- empty is fine -->

## 13. Risks, technical debt and open items

| Item | Kind (risk / debt / open question / stale document) | Impact | Owner | Source |
|---|---|---|---|---|

## 14. Glossary
<!-- the project's words as CLAUDE.md «Words» spells them, and every abbreviation the document uses. -->

| Term | Meaning |
|---|---|

## 15. Verification
<!-- Filled last, each check on its own: -->

| Check | Scope | Result |
|---|---|---|
| Reference lint (`check_refs.py`; `--final` when Accepted), run after the last edit | every cited name, path, route, `path:line` | <its summary line> |
| Claim review | <n> consequential claims | <n> confirmed, <n> corrected, <n> open |
| Reader test | 5 questions | <n> answered from the document, <n> correct against the code |
| Second opinion | <Codex, if the lead asked> | <verdict> |

**Claim ledger**

| # | Claim (section) | Evidence (`path:line`, test, decision) | Verdict (confirmed / corrected / open) |
|---|---|---|---|

<!-- Then every UNVERIFIED line in the one format. -->
