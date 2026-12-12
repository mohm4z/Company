# Workflow service — design pack and implementation plan

Branch `feature/workflow` · service folder `backend/Platform/Workflow` · revision 3.1 (2026-12-11, after three design reviews).

The Workflow service is a generic business workflow engine for the whole platform: it moves **cases** through
**steps** that a versioned **definition** describes, gives **tasks** to people, runs **timers**, hands **jobs** to
other services and tells everyone what happened through Kafka. It knows nothing about any business system:
their words reach it only as data (definitions, variables, commands).

The design follows the *business-workflow-engine* method (design pack §§ 1–11, then the plan § 12). Where the
method and the platform's frozen conventions disagree, the platform wins and the difference is recorded in § 6.8.
Coverage is claimed only by tests: each invariant has a named test (§ 9) and each checklist row a verdict
(`backend/Platform/Workflow/docs/CHECKLIST-COVERAGE.md`, filled at close).

This document is binding for every implementer. A deviation is reported, never made silently.

## 0. The service in one page

| Thing | Value |
|---|---|
| Deploy name / Kafka client id / KafkaUser | `workflow-api` |
| Short name (observability, gateway) | `workflow` → gateway `/api/workflow/**` |
| Permission service prefix | `Workflow` |
| Local port | 5067 |
| Oracle schema / connection string | user `WORKFLOW` · `ConnectionStrings:WorkflowDb` |
| Projects | `Workflow.Domain`, `Workflow.Contracts`, `Workflow.Application`, `Workflow.Infrastructure`, `Workflow.Api`, `Platform.Workflow.Client` |
| Test projects | `Workflow.Domain.Tests`, `Workflow.Application.Tests`, `Workflow.IntegrationTests`, `Workflow.ArchitectureTests`, `Platform.Workflow.Client.Tests`, `Workflow.Conformance`, and the support library `Workflow.TestSupport` |
| Topics out | `workflow.cases.v1`, `workflow.tasks.v1`, `workflow.jobs.v1` (12 partitions each), `workflow.definitions.v1` (3) |
| Topic in | `workflow.commands.v1` (12) and its dead-letter twin `workflow.commands.v1.dlq` (1 partition, 14 days) |
| Inbox consumer group | `workflow-service` (`Kafka:ConsumerGroupId`) |
| Meter | `Company.Workflow` |
| Configuration section | `Workflow` (§ 6.7) |

Boundary — the only doors:

```
 browser ──HTTP (user token)──► Web.Bff ──/api/workflow/v1/**──►┐
 any service ──Kafka workflow.commands.v1 (from its outbox)────►│  Workflow.Api (N pods, stateless)
                                                                │   ├ one pipeline → one transition function
 any service ◄──Kafka workflow.cases/tasks/jobs/definitions.v1──┤   ├ workers: timers · jobs · distribution · absence · messages · migration · retention
 Audit ◄── audit.entries.v1 (configuration changes only) ───────┤   └ Oracle schema WORKFLOW (only this service reads or writes it)
 Notification ◄── realtime topic workflow.tasks ────────────────┘
```

No service calls the engine's database, and the engine calls no service: it never makes an outbound HTTP call.
Work another system must do is a **job** it picks up from `workflow.jobs.v1` (or pulls over HTTP) and completes
with a command.

## 1. Assumptions and open questions

Each assumption is written so it can be shown wrong.

| # | Assumption | Who answers if wrong |
|---|---|---|
| A1 | One organisation; no tenant dimension. A second organisation gets its own deployment and schema (platform decision D13, confirmed 2026-12-09). | Platform owner |
| A2 | Callers over HTTP are **people** with the platform's user token (no roles in it). No machine identity exists, so services reach the engine through Kafka; the pull job API is usable only with a user token until Identity issues client-credential tokens. | Identity owner |
| A3 | "Who may act" comes from three sources only: a platform **permission code** written in the definition (tested on the caller), **explicit people** (ids in the definition or in case variables), and **groups / managers / availability** from a directory that client systems push into the engine, each under its own source. | Each client system |
| A4 | Whoever may write to `workflow.commands.v1` (Kafka ACL) is a registered client system. A command names its client; the engine applies it only to definitions, cases and jobs that client owns (§ 6.5). The client name is asserted, not proven, until service tokens exist. | Platform owner |
| A5 | Volumes: 5,000 concurrent users, tens of thousands of open cases, hundreds of timers due per minute. One Oracle schema and row-claimed workers are enough; no partitioning. | Platform owner |
| A6 | Processes are authored as JSON documents (by developers now, by a designer screen later) and change more often than code. | Process owners |
| A7 | Cases may live for months, so moving running cases to a new version is in scope from the first release. | Process owners |
| A8 | The default calendar is configuration (`Workflow:Calendars:Default`); the code default is every day, all day, UTC. The platform's Helm values set the organisation's week. | Platform owner |
| A9 | History is kept 10 years from case close unless a client system states a legal floor. | Compliance |
| A10 | A person's subject is the platform user id: a GUID, stored and compared as lower-case `D` text. | Identity owner |

Open questions (none blocks the build): **Q1** client-credential tokens for services (A2, A4) — Identity owner.
**Q2** whether Workflow should consume `identity.users.v1` to deactivate a disabled user (today an administrator
does it through the directory API) — Identity owner with the platform owner. **Q3** the Oracle session budget for
one more schema (pool 20 per pod) — platform owner.

## 2. Model choice

*State machine with forks*, for every process (decision-tables § Modelling style: business case handling read
and changed by business designers; § Execution model: persist at each wait, one transaction per trigger,
revision check). Steps are where a case waits or is routed; transitions are the only way it moves; a fork runs
child branches that join on the parent; a multi-person step is one step with several tasks and a completion
rule; a called process is a child case on another definition. Not a flow graph with tokens (harder to validate
and migrate), not durable code (designers could not change a process without a release).

The **case tree** (a root case and its open children) is the consistency unit: one writer at a time, on every
database (§ 5.1).

## 3. Metamodel

### 3.0 Scope

A scope is an opaque code `^[A-Z0-9][A-Z0-9_.-]{0,59}$` chosen by the client system (a branch, a unit), or `*`
for every scope. A case gets its scope at start (default `*`); branches and called cases inherit it. Lookups
fall back from the case's scope to `*`: the published definition and a setting. A setting is read as (the
definition's owner, key, the case's scope) → (owner, key, `*`) → (`*`, key, the case's scope) → (`*`, key, `*`).
A calendar has no scope: it is found by (the definition's owner, code), then (`*`, code), and the calendar
`default` then falls back to `Workflow:Calendars:Default`. A definition version has a scope of its own, given
when it is imported (5.9), never written in the document. An actor rule with `scoped: true` matches a group
membership at the case's scope or at `*`; without it any membership matches. `access.start` is evaluated for
the requested scope. Reading follows `access.read` the same way; `Workflow.Cases.ReadAll` ignores scope.

### 3.1 The definition document (`schemaVersion` 1)

One JSON document per version. Every reference is by `code`; codes are `^[A-Z][A-Z0-9_]{0,59}$`; variable keys
are `^[a-z][A-Za-z0-9]{0,39}$`; message names are `^[a-z][a-z0-9.-]{1,59}$`. Names are bilingual
`{ "en": "...", "ar": "..." }` (both required).

```jsonc
{
  "schemaVersion": 1,
  "key": "buying.purchase-approval",      // <owner>.<name>, ^[a-z][a-z0-9-]{1,29}\.[a-z][a-z0-9-]{1,29}$
  "owner": "buying",                      // the client system that owns the process
  "name": { "en": "Purchase approval", "ar": "اعتماد الشراء" },
  "caseTitle": { "en": "Purchase {vars.reference}", "ar": "شراء {vars.reference}" },   // optional
  "calendar": "default",
  "access": {                              // each optional
    "start": { "groups": ["REQUESTERS"] },       // absent = every caller who passes the endpoint
    "read":  { "groups": ["AUDITORS"] },         // may read every case of this definition; absent = nobody beyond § 6.1
    "administer": { "groups": ["BUYING_ADMINS"] }, // narrows Workflow.Tasks.Administer; absent = every holder of it
    "clients": ["reporting"]                     // other client systems allowed to send commands for this definition
  },
  "variables": {                           // the case's declared data — nothing else is stored
    "reference": { "type": "string", "required": true, "maxLength": 40 },
    "amount":    { "type": "number", "required": true, "min": 0 },
    "managerId": { "type": "string" },
    "iban":      { "type": "string", "sensitive": true }
  },
  "queues": [ { "code": "FINANCE", "name": { "en": "Finance", "ar": "المالية" },
                "audience": { "groups": ["FINANCE"] },
                "distribution": "shortestQueue",        // pull | roundRobin | shortestQueue
                "capacityPerPerson": 15, "returnAfterAbsence": "PT30M" } ],
  "reasonLists": { "REJECT_REASONS": [ { "code": "BUDGET", "name": { "en": "No budget", "ar": "لا توجد ميزانية" } } ] },
  "decisions": [ { "code": "LEVEL", "hitPolicy": "first",   // first | unique
                   "rules": [ { "when": { "field": "vars.amount", "op": "gt", "value": 100000 },
                                "then": { "route": "DIRECTOR", "sla": "P1D" } } ],
                   "default": { "route": "MANAGER", "sla": "P2D" } } ],
  "messages": [ { "name": "purchase-withdrawn",
                  "payload": { "reason": { "type": "string", "maxLength": 200 } },   // same grammar as variables
                  "whenNotAwaited": "refuse" } ],      // keep | refuse (default refuse)
                  // with keep only: "keepFor": "P7D" (default Workflow:Messages:KeepFor)
                  // optional: "starts": { "variables": { "<variable>": { "$": "message.<field>" } } } — shown in people.leave-request
  "steps": [ /* 3.2 */ ],
  "transitions": [ /* 3.4 */ ],
  "layout": { }                            // designer coordinates; never semantic, ignored by diff and hash
}
```

`owner` is a namespace: the import refuses a `key` that does not start with `<owner>.`, and publish refuses a
job `type` that does not (WF001). A new version of an existing key must carry the same `owner` (409
`Workflow.Definition.OwnerMismatch`).
What a case is about is its business key; its readable label is `caseTitle`, rendered at start and after every
variable write (placeholders: declared non-sensitive variables and `case.businessKey`).

The document carries no scope: the import sets it (`POST /definitions`, default `*`) and a new version keeps the
scope of the version it copies. Version numbers count per (key, scope); a pinned number (`StartCase.Version`,
`call.version`) is looked up at the case's scope, then at `*`, among Published and Retired versions only.

Variable types: `string`, `number`, `boolean`, `date`, `datetime`, `array`, `object`; constraints `required`,
`min`, `max`, `maxLength`, `enum`, `sensitive` (masked in history, never logged, never sent in an event).
Reserved roots that a form or an effect may never write: `case`, `actor`, `now`, `settings`, `message`, `job`,
`branches`, `calls`, `step`.

A **queue** belongs to its definition key: two definitions never share a queue, a ledger or a capacity (work
shared across definitions names the same directory group in both audiences). At publish each queue becomes a
row of `QUEUES` keyed by (definition key, definition scope, code) and shared by every version of that key;
`distribution`, `capacityPerPerson` and `returnAfterAbsence` are those of the live version, and a row is never
deleted. The engine reads the row, never the pinned document, to choose between distributing and offering: a
task of a push queue is distributed and a task of a pull queue is offered, whatever the pinned step wrote. The
audience is read from the pinned version when a task is created. `distribution` omitted = `pull`.
`capacityPerPerson` omitted = no limit (a push queue — `roundRobin`, `shortestQueue` — requires one, WF016);
`returnAfterAbsence` omitted = a held task is never returned for absence; it is a literal or a setting, resolved
once, at publish, at the definition's scope.

A **message** is declared once per definition. `payload` types `message.*`; a delivered payload is validated
against it. `whenNotAwaited` says what happens when no step waits for it; `keepFor` is written only with
`keep` and is a literal or a setting (one that does not resolve falls back to `Workflow:Messages:KeepFor`).
`starts` (optional): a delivery for a (definition key, business key) with no open case starts one and
writes the mapped variables — the mapping reads only declared payload fields and writes every required variable.

### 3.2 Steps

`{ "code", "name", "kind", "onEnter": Effect[], "onExit": Effect[], … }` — `kind` says what entering creates:

| Kind | On entry | Leaves by |
|---|---|---|
| `start` | nothing (exactly one per definition) | `automatic` |
| `route` | nothing; must leave at once | `automatic` (ordered; the last one unconditional) |
| `task` | one or more human tasks (`task` object below) | `manual`, `timer`, `message`, conditional `automatic` (re-evaluated), `deadlock` (multi only) |
| `wait` | nothing | `timer`, `message`, conditional `automatic` (re-evaluated), `manual` case actions |
| `job` | one job for a client system (`job` object) | `jobCompleted`, `jobFailed`, `timer`, `message`, `manual` case actions |
| `fork` | one child branch per entry of `branches` | `joined`, `timer`, `message`, `manual` case actions |
| `call` | one child case on another definition (`call` object) | `joined`, `timer`, `message`, `manual` case actions |
| `end` | closes the case with `outcome` | — |

Every kind arms, on entry, one timer per `timer` transition of the step that has a `wait`.

```jsonc
// kind: task
"task": {
  "title": { "en": "Approve purchase", "ar": "اعتماد الشراء" },
  "queue": "FINANCE",                      // optional; lists and distribution
  "actors": { "groups": ["FINANCE"] },     // actor rule (3.3); when absent, the queue's audience
  "assignment": "distribute",              // offer | distribute | direct | starter | retain   (§ 8)
  "retainFrom": "REVIEW",                  // with retain: the step whose last performer gets the task; omitted = the last performer in the case tree
  "holderOnly": true,                      // a candidate must claim the task before acting on it; false: a candidate may also complete it while it is Ready (§ 8)
  "multi": { "mode": "parallel",           // parallel | sequential — one task per resolved person
             "completion": { "APPROVE": { "count": 2 }, "REJECT": "any" } },   // per manual task transition: any | all | { "count": n }
  "sla": "P2D",                            // Duration (below)
  "slaFrom": "stepEntry",                  // stepEntry | caseStart
  "businessTime": true,
  "escalation": [ { "after": "-PT4H", "action": "notify",   "to": { "holder": true },         "template": "task-due-soon" },
                  { "after": "PT0S",  "action": "notify",   "to": { "managerOf": "holder" },  "template": "task-overdue" },
                  { "after": "P1D",   "action": "reassign", "to": { "groups": ["SUPERVISORS"] } },
                  { "after": "P2D",   "action": "move",     "transition": "ESCALATE" } ],
  "fallback": { "groups": ["BUYING_ADMINS"] }   // used when the task would have no candidate and no holder
}
// kind: job
"job": { "type": "buying.record-approval", "input": { "reference": { "$": "vars.reference" } },
         "resultInto": "record", "retries": 3, "backoff": "PT1M", "timeout": "PT15M" }
// kind: fork
"branches": [ { "code": "FINANCE", "start": "FIN_REVIEW", "outputs": ["finNote"] },
              { "code": "LEGAL",   "start": "LEGAL_REVIEW" } ],
"join": "all",                             // all | any | { "count": n } | none
"endEarlyOn": ["REJECTED"]                 // optional, with all or count: a branch ending with one of these outcomes fires the join at once
// kind: call
"call": { "definition": "buying.vendor-check", "version": "latest",     // latest | a number
          "input": { "vendorId": { "$": "vars.vendorId" } }, "outputs": ["score"] }
// kind: end
"outcome": "APPROVED"
```

The `task` object above lists every property and is not one valid step: `multi` excludes `assignment`, `queue`
and `holderOnly` (WF015), and `retainFrom` is read only with `"assignment": "retain"`.

Defaults: `assignment` — `distribute` when the step's queue is a push queue, else `offer` · `holderOnly` false ·
`slaFrom` `stepEntry` · `businessTime` false (task and timer transition) · job `retries`, `backoff`, `timeout`
from `Workflow:Jobs:*`. A transition's `name` is required only when it is `manual`.

**Duration** — used by `sla`, a timer transition's `wait`, an escalation's `after`, `backoff`, `timeout`,
`keepFor`, `returnAfterAbsence`: an ISO-8601 literal, `{ "setting": "key" }`, or `{ "$": "<field>" }` whose
value is an ISO-8601 duration string (a decision table can set it by priority). Only an escalation's `after`
may be zero or negative (between −366 and +366 days): it is an offset from the due time. `keepFor` and
`returnAfterAbsence` are read where no case exists, so they are a literal or a setting, never a `$`. At run
time a duration that resolves to nothing or to a non-duration (an `after` included), or to zero or less (an
`after` excepted), is a data error (5.2b); it never arms a timer at "now" (TM-06).

**Multi-person steps.** `multi` makes one task per participant. The participants are fixed once, at entry, and
kept in order on the case (`CASES.PARTICIPANTS`): the people the `actors` rule resolves who are in the
directory, active and not excluded owners (§ 8) — an away person stays, the people left out are named in
history, and nothing changes the list afterwards (5.2). `parallel` creates every task at entry; `sequential`
creates the first and, after each vote that neither decides nor deadlocks, the next participant's — in list
order: `users` in document order (a `$` that holds an array expands in array order), then `managerOf`, then
`starter`; duplicates keep the first place; groups are not allowed. Each task is created `Reserved` for its
participant, who is its only candidate. `completion` lists every manual task transition of the step with its
rule; `all` means every participant of the visit. The step has exactly one `deadlock` transition when a
deadlock can happen — two or more rules are not `any`, or a rule is a count (fewer participants than it asks
may resolve) — and none otherwise: one `all` beside `any` rules always decides. The engine takes it when no
rule can be met any more.

**Escalation.** `to` is always an actor rule. Two parts exist only in an escalation entry, where they mean the
holder of the entry's task, and in a `notify` effect of a task action, where they mean the person who
completes the task: `"holder": true` and `"managerOf": "holder"`; in any other effect they are a publish error
(WF013). With no holder, `holder` means the task's candidates and `managerOf: holder` yields nobody (the entry
is recorded as skipped). `after` is measured from the task's due
time on the same clock as the `sla`: with `businessTime`, hours and minutes are working time and `PnD` is n
working days at the same time of day, moved to the next opening when that falls outside working hours.
The same holds for the `sla` itself and for a timer transition's `wait`: `P1D` and `PT24H` are different periods on
a calendar (on a week of eight-hour days the first is the next working day, the second three of them). The days
are counted first, from the moment itself or, outside working hours, from the next opening; the hours, minutes and
seconds are counted from where the days end. A negative `after` is counted back the same way, with the last
closing in place of the next opening. Without `businessTime` a day is 24 hours on the clock.
`reassign` replaces the task's candidates with the rule and clears the holder (`Ready`, waiting time kept); a
rule that yields exactly one available person makes that person the holder, through the queue's admission when
the task has a queue. `move` names a `timer` transition of the step that has no `wait`.

**Children.** A branch is the set of steps reachable from its `start`; it ends at any `end` step it reaches,
which closes the **branch**, never the parent. Branch regions are disjoint from the main flow and from each
other (validated). A child case belongs to its root's tree (`ROOT_CASE_ID`). It inherits the business key,
scope, priority, starter, client and trace; it never holds the open slot. A branch child gets a copy of the
parent's whole data (`vars`, `branches`, `calls`) as it stands when the fork is entered; a called child gets
only `call.input`, validated against the called definition's variables, and starts with empty `branches` and
`calls`. On arrival the child's outcome and declared `outputs` are written into the parent as
`branches.<CODE>.outcome` and one `branches.<CODE>.<output key>` per output (a call: `calls.<STEP>.outcome`,
`calls.<STEP>.<output key>`), so two branches never overwrite each other, and nothing else of a child reaches
its parent. A branch output is a declared variable of the definition; a call output is a well-formed variable
key of the called definition, written as absent when the child does not hold it; neither is named `outcome`.
Everything that asks "who" reads the tree: `case.starter`, `starter`, `managerOf: starter` and `notStarter`
mean the root's starter; `notActorOf` and `retainFrom` search the tree's actor ledger (§ 4 `STEP_ACTORS`).

### 3.3 Actor rules, conditions, values

**Actor rule** — used by `access`, queue `audience`, task `actors`, `fallback`, `rights.allow`, escalation `to`,
`notify`:

```jsonc
{ "users": ["3f2b…-guid", { "$": "vars.managerId" }],   // explicit people (A10); a $ may hold one id or an array
  "groups": ["FINANCE", "hr:LINE_MANAGERS"], "scoped": true,   // directory groups; a bare code is read in the source = the definition's owner
  "permission": "Workflow.Tasks.Administer",            // a platform permission code the caller must hold
  "managerOf": "starter",                               // "starter" | { "of": "starter" | { "$": "vars.x" }, "relation": "line", "source": "hr" }
  "starter": true }                                     // the person who started the root case
```

`scoped: true` holds on every path that reads the rule: a task candidate row carries the scope of the case
(`TASK_CANDIDATES.SCOPE`), so the task list, the case list, a claim, a read and the people a group is expanded
to (ballots, `notify`, a push queue) all take a membership at the scope of the case or at `*` only.
`managerOf` with `{ "$": … }` names a person through the data of the case: the service loads the manager links
of the people that data names before the rule is judged; when the command itself wrote the data (a form field,
a message, a job result), it loads them and runs the command again on the case as it was stored.

A rule is the **union** of its parts. `permission` can only test a caller (it cannot list people). A rule is
**enumerable** when it has at least one of `users`, `groups`, `managerOf`, `starter` — or, in an escalation
`to` and in a `notify` effect of a task action, `holder`. A push queue's audience, the `actors` of a `multi` step and of a
`distribute` task, an escalation `to` and a `notify` `to` must be enumerable (WF013, WF015, WF016, WF020).
`managerOf` reads `PERSON_MANAGERS` in the source of the definition's owner, relation `line`, unless written
out.

**Condition** — a JSON rule, closed operator set, no code:

```jsonc
{ "all": [ { "field": "vars.amount", "op": "gt", "value": 1000 },
           { "any": [ { "field": "vars.category", "op": "in", "value": ["GOODS"] },
                      { "not": { "field": "actor.groups", "op": "contains", "value": "FINANCE" } } ] } ] }
```

Operators: `eq ne gt gte lt lte in nin contains startsWith exists empty`. The right side is `value` (a literal)
or `valueOf` (another field). The exact context (CD-02) — any other use is a publish error (WF011):

| Root | Fields | Readable in |
|---|---|---|
| `vars` | declared variables; below a `decide … into` variable the table's output keys; below a job `resultInto` variable any path | everywhere |
| `case` | `id`, `businessKey`, `scope`, `priority`, `starter`, `startedAt` (of the case that runs the main flow: a fork does not restart it, § 8) | everywhere |
| `now`, `settings.<key>`, `step.enteredAt` | | everywhere |
| `branches.<CODE>.outcome`, `branches.<CODE>.<output>`, `calls.<STEP>.outcome`, `calls.<STEP>.<output>` | what the case itself holds: written by its own forks and calls; a branch child also holds what its parent held when the fork was entered; a called child starts with none | everywhere |
| `actor` | `id`, `kind`, `onBehalfOf`, `groups` — the caller's group codes as an actor rule writes them (a bare code for the source of the definition's owner, `<source>:<CODE>` for any other source), from the memberships at the case's scope and at `*` | condition and effects of a `manual` transition only |
| `message` | the declared payload | condition and effects of that `message` transition; a `starts` mapping |
| `job` | `result.*`, `errorCode` | condition and effects of `jobCompleted` / `jobFailed` transitions |
| `step.votes.<TRANSITION>` | number | effects of the deciding manual transition and of the `deadlock` transition |

Inside a branch, `branches.*` and `calls.*` are the parent's values as copied at the fork, then the branch's
own. Rules of evaluation. (1) An absent or null field: `exists` → false, `empty` → true, `ne` and `nin` → true,
every other operator → false. A literal whose type does not fit the declared field is a publish error; on the
three untyped places (a call output, a path below a job `resultInto` variable, `job.result.*`) the literal is
not checked, and an operator that meets a value of a type it cannot compare answers as for an absent field —
it never throws. A condition never writes and never opens an incident. (2) The condition of a manual transition is evaluated on the stored
data; the validated inputs are merged after the condition and before the exit effects, so the offered list and
the acceptance agree. (3) Evaluation is pure and uses the injected clock.

**Value** — a literal, `{ "$": "<field>" }` or `{ "$now": true }`. Used by effects, job input, call input,
message mappings. A Value that yields nothing: in `users` / `managerOf` it adds nobody; in `setVariables` it
clears the variable (a data error, 5.2b, when the variable is required); in a job or call input the key is
omitted.

### 3.4 Transitions and effects

```jsonc
{ "code": "APPROVE", "from": "FIN_REVIEW", "to": "FIN_OK", "trigger": "manual", "order": 1,
  "name": { "en": "Approve", "ar": "اعتماد" },
  "on": "task",                             // manual only: task (default) | case
  "condition": { },                         // optional
  "rights": { "allow": { "permission": "Workflow.Tasks.Work" },   // optional actor rule that narrows who may take it
              "notStarter": true, "notActorOf": ["MANAGER_REVIEW"] },   // separation of duties — nobody is exempt
  "form": [ { "key": "finNote", "label": { "en": "Note", "ar": "ملاحظة" }, "type": "textarea", "maxLength": 500 } ],
  "requiresComment": false, "requiresReason": false, "reasonList": "REJECT_REASONS",
  "effects": [ { "do": "setVariables", "set": { "approvedAt": { "$now": true } } } ],
  // trigger timer:     "wait": Duration, "businessTime": false   (or no wait: fired by an escalation "move")
  // trigger message:   "message": "purchase-withdrawn"
  // trigger jobFailed: "errorCode": "DUPLICATE"   (optional filter)
}
```

Triggers: `manual`, `automatic`, `timer`, `message`, `jobCompleted`, `jobFailed`, `joined`, `deadlock`.
`(from, code)` is unique. Evaluation order is `order`, then `code` (EX-15).

- A **task action** (`manual`, `on: task`) is taken only by completing a task (`POST /tasks/{id}/complete`);
  `rights.allow` narrows "may work the task".
- A **case action** (`manual`, `on: case`) needs no task: `rights.allow` is required and is the whole rule of
  who may take it (the requester withdrawing a request). It may leave a `task`, `wait`, `job`, `fork` or `call`
  step, is never a vote, and closes the step's leftovers like any move (`POST /cases/{id}/actions/{code}`).
- A form field writes the declared variable of the same `key` (types `text textarea number boolean date
  datetime select multiselect`, with `required min max maxLength options`). A `message`, `joined` or `deadlock`
  transition has no form and no rights; a `joined` and a `deadlock` transition have no condition.
- An `automatic` transition without a condition is allowed only from `start` and `route`.

**Effects** — a closed catalogue, validated at publish:

| `do` | Parameters | What it does |
|---|---|---|
| `setVariables` | `set: { key: Value }` | writes declared variables |
| `increment` | `variable`, `by` (default 1) | adds to a declared number variable; absent counts as 0 |
| `decide` | `decision`, `into` | runs a decision table, writes its outputs under `into` |
| `setPriority` | `value: Value` | sets the case priority (0–9; a root starts at 5, a child takes its parent's). A task takes and follows its case's priority; a higher number is served first |
| `raiseSignal` | `type`, `payload: { key: Value }` | emits `CaseSignalRaised` — how a process tells client systems something in *their* words |
| `notify` | `to` (actor rule), `template` | emits `TaskNotificationRequested`; delivery is the client system's business |

A loop bounded by a number is written with `increment` and a condition; an approval chain whose length is
chosen by amount is written unrolled to its maximum, with a `route` after each level.

### 3.5 Validation before publish (DV-06, DV-07)

Errors refuse the publish; warnings are reported and allowed. Every finding has a stable code and a JSON path.
`DefinitionValidator.Validate(document, catalog)` is pure: the catalog (calendar codes, setting keys with their
values per scope, published definition keys, group codes with members) is loaded by the caller.

| Code | Rule |
|---|---|
| WF001 | Schema version supported; `key` is `<owner>.<name>`; codes, keys and names well-formed; no duplicate code within one list (steps; queues; decisions; reason lists; the reasons of one list; message names; variable keys), a branch code unique in the whole definition (it is the key of `branches.<CODE>`) — one code may name a queue, a branch and a group at once; every queue has a `name` and an `audience`; every job `type` starts with `<owner>.` |
| WF002 | Exactly one `start` step |
| WF003 | At least one `end` step in the main flow and in every branch region |
| WF004 | *Warning*: a step not reachable from `start` or from its branch start |
| WF005 | An `end` reachable from every non-end step |
| WF006 | No cycle made only of unconditional `automatic` transitions and of `joined` transitions of join-`none` forks; an unconditional automatic chain longer than `Engine:MaxAutomaticSteps` |
| WF007 | Every reference known: step, queue, transition, decision, reason list, variable, message, setting, calendar, called definition; every `permission` is a well-formed platform code (`Module.Resource.Action`); every user literal is a GUID |
| WF008 | No duplicate `(from, code)`; the trigger is allowed for the step's kind (3.2); a task action only from a `task` step; a case action carries `rights.allow`; `on`, `name`, `form`, `rights`, `requiresComment`, `requiresReason` only on a `manual` transition; `requiresReason` needs a `reasonList`; a `joined` and a `deadlock` transition have no `condition` |
| WF009 | Each `timer` transition has exactly one source: its own `wait`, or one escalation `move` (which names a `timer` transition of the same step that has no `wait`); a literal duration other than an escalation `after` is positive and at most 366 days; an escalation `after` lies between −366 and +366 days; a setting-based duration resolves to such a duration at scope `*` and at every scope that overrides it |
| WF010 | Each form valid: keys are declared variables, types compatible, not reserved; a title placeholder names a declared non-sensitive variable or `case.businessKey` |
| WF011 | Each condition, value and duration parses against the exact context of its place (3.3) |
| WF012 | No step strands a case (CD-04): `start` and `route` have at least one `automatic` transition and the last by (`order`, `code`) has no condition; an unconditional `automatic` only from `start` and `route`; a `task` step has `actors` or a `queue`, and a `fallback` when its rule has only run-time parts (`managerOf`, `starter`, `$` references) |
| WF013 | Effects known and well-typed; a `notify` effect has a `template` and an enumerable `to`; `holder` and `managerOf: holder` only in an escalation entry and in a `notify` effect of a task action; no `sensitive` variable in a job input, a signal payload or a title |
| WF014 | Fork: ≥ 2 branches, regions disjoint, a `count` between 1 and the number of branches, exactly one `joined` transition, `endEarlyOn` only with `all` or a count; a branch output is a declared variable. Call: exactly one `joined` transition; the called key is the document's own key or has a published version at any scope, and a `call.version` given as a number is a Published or Retired version of that key at some scope; a call output is a well-formed variable key. No output is named `outcome` |
| WF015 | `multi`: `completion` lists every manual task transition of the step and nothing else; a count ≥ 1; exactly one `deadlock` transition when two or more rules are not `any` or a rule is a count, none otherwise and none without `multi`; actors enumerable; no groups with `sequential`; no `assignment`, `queue` or `holderOnly` beside `multi` |
| WF016 | `assignment: distribute` needs a queue whose distribution is not `pull`, and `assignment: offer` a step with no queue or a `pull` queue (every `Ready` task of a push queue is distributed); the `actors` of a `distribute` task and the audience of a push queue are enumerable; a push queue has a capacity > 0; `retainFrom` names a `task` step |
| WF017 | Decision tables: every `then` and the `default` have the same keys with the same JSON types; `default` is required; under `unique` two rules with equal `when` are an error |
| WF018 | Job: at least one `jobCompleted` transition and the last by (`order`, `code`) has no condition; at most one `jobFailed` transition without `errorCode` |
| WF019 | Messages: every `message` transition names a declared message; payload grammar valid; `keepFor` only with `keep`, and a literal or a setting (as a queue's `returnAfterAbsence`); a `starts` mapping reads declared payload fields only and writes every required variable |
| WF020 | Escalation: needs `sla`; offsets strictly increase; every `notify` has a `template`; every `to` is enumerable; at most one `move`, and it is last |
| WF021 | *Warnings*: an automatic chain longer than `Definitions:ChainWarningSteps`; the chain analysis stopped at `Definitions:ChainAnalysisBudget` paths (result incomplete); a `wait` step with no way out but `message`; a `task` step with no manual transition; a step whose only exits are conditional timer transitions; a `call` to the definition's own key; a group with no member at publish time |

### 3.6 Complete examples

Three golden documents (TS-04) live in `backend/Platform/Workflow/tests/Definitions/` and are loaded by every
test project through `Workflow.TestSupport`: `buying.purchase-approval.json`, `people.leave-request.json` and
`people.balance-check.json`, the process the second one calls — variables `days` and `balance` (number,
required, both given by `call.input`); `START` → the route `CHECK`, which ends at `ENOUGH` (outcome `ENOUGH`)
when `{ "field": "vars.days", "op": "lte", "valueOf": "vars.balance" }` and else at `SHORT` (outcome `SHORT`);
the caller declares `"outputs": ["balance"]`. Their owners (`buying`, `people`) are invented on purpose: no
file under `src/` or `tests/` names a real business service (§ 9 row 10). `Workflow.TestSupport` also holds
the catalog they are validated with (`GoldenCatalog`): the calendar `default`, one member in every group the
three name, and the three keys as published. With that catalog all three pass the validator clean — no error
and no warning — and every transition of the three is exercised by a scenario test (TS-05).

`buying.purchase-approval` — the header is the document of 3.1 with the additions noted below; its flow:

```jsonc
"steps": [
  { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
  { "code": "CLASSIFY", "kind": "route", "name": { "en": "Classify", "ar": "تصنيف" },
    "onEnter": [ { "do": "decide", "decision": "LEVEL", "into": "level" } ] },
  { "code": "MANAGER_REVIEW", "kind": "task", "name": { "en": "Manager review", "ar": "مراجعة المدير" },
    "task": { "title": { "en": "Approve purchase", "ar": "اعتماد الشراء" },
              "actors": { "users": [ { "$": "vars.managerId" } ] }, "assignment": "direct", "holderOnly": true,
              "sla": { "$": "vars.level.sla" }, "businessTime": true,
              "escalation": [ /* the four entries of 3.2 */ ], "fallback": { "groups": ["BUYING_ADMINS"] } } },
  { "code": "DIRECTOR_REVIEW", "kind": "task", "name": { "en": "Director review", "ar": "مراجعة المدير العام" },
    "task": { "title": { "en": "Approve large purchase", "ar": "اعتماد شراء كبير" },
              "actors": { "groups": ["DIRECTORS"] }, "assignment": "offer", "sla": "P1D", "businessTime": true } },
  { "code": "REVIEWS", "kind": "fork", "name": { "en": "Reviews", "ar": "المراجعات" },
    "branches": [ { "code": "FINANCE", "start": "FIN_REVIEW", "outputs": ["finNote"] },
                  { "code": "LEGAL", "start": "LEGAL_REVIEW", "outputs": ["legalNote"] } ],
    "join": "all", "endEarlyOn": ["REJECTED"] },
  { "code": "FIN_REVIEW", "kind": "task", "name": { "en": "Finance review", "ar": "مراجعة المالية" },
    "task": { "title": { "en": "Review budget", "ar": "مراجعة الميزانية" }, "queue": "FINANCE",
              "assignment": "distribute", "sla": "P2D", "businessTime": true } },
  { "code": "FIN_OK", "kind": "end", "outcome": "APPROVED", "name": { "en": "Finance approved", "ar": "اعتمدت المالية" } },
  { "code": "FIN_NO", "kind": "end", "outcome": "REJECTED", "name": { "en": "Finance rejected", "ar": "رفضت المالية" } },
  { "code": "LEGAL_REVIEW", "kind": "task", "name": { "en": "Legal review", "ar": "المراجعة القانونية" },
    "task": { "title": { "en": "Review terms", "ar": "مراجعة الشروط" }, "queue": "LEGAL", "assignment": "offer" } },
  { "code": "LEGAL_OK", "kind": "end", "outcome": "APPROVED", "name": { "en": "Legal approved", "ar": "اعتمد القانوني" } },
  { "code": "LEGAL_NO", "kind": "end", "outcome": "REJECTED", "name": { "en": "Legal rejected", "ar": "رفض القانوني" } },
  { "code": "AFTER_REVIEWS", "kind": "route", "name": { "en": "After reviews", "ar": "بعد المراجعات" } },
  { "code": "RECORD", "kind": "job", "name": { "en": "Record approval", "ar": "تسجيل الاعتماد" },
    "job": { "type": "buying.record-approval",
             "input": { "reference": { "$": "vars.reference" }, "amount": { "$": "vars.amount" } },
             "resultInto": "record", "retries": 3, "backoff": "PT1M", "timeout": "PT15M" } },
  { "code": "APPROVED", "kind": "end", "outcome": "APPROVED", "name": { "en": "Approved", "ar": "معتمد" } },
  { "code": "REJECTED", "kind": "end", "outcome": "REJECTED", "name": { "en": "Rejected", "ar": "مرفوض" } },
  { "code": "WITHDRAWN", "kind": "end", "outcome": "WITHDRAWN", "name": { "en": "Withdrawn", "ar": "مسحوب" } },
  { "code": "EXPIRED", "kind": "end", "outcome": "EXPIRED", "name": { "en": "Expired", "ar": "منتهي" } },
  { "code": "NOT_RECORDED", "kind": "end", "outcome": "NOT_RECORDED", "name": { "en": "Not recorded", "ar": "لم يسجل" } }
],
"transitions": [
  { "code": "BEGIN", "from": "START", "to": "CLASSIFY", "trigger": "automatic", "order": 1 },
  { "code": "TO_DIRECTOR", "from": "CLASSIFY", "to": "DIRECTOR_REVIEW", "trigger": "automatic", "order": 1,
    "condition": { "field": "vars.level.route", "op": "eq", "value": "DIRECTOR" } },
  { "code": "TO_MANAGER", "from": "CLASSIFY", "to": "MANAGER_REVIEW", "trigger": "automatic", "order": 2 },
  { "code": "APPROVE", "from": "MANAGER_REVIEW", "to": "REVIEWS", "trigger": "manual", "order": 1,
    "name": { "en": "Approve", "ar": "اعتماد" }, "rights": { "notStarter": true },
    "form": [ { "key": "managerNote", "label": { "en": "Note", "ar": "ملاحظة" }, "type": "textarea", "maxLength": 500 } ] },
  { "code": "REJECT", "from": "MANAGER_REVIEW", "to": "REJECTED", "trigger": "manual", "order": 2,
    "name": { "en": "Reject", "ar": "رفض" }, "requiresReason": true, "reasonList": "REJECT_REASONS" },
  { "code": "WITHDRAW", "from": "MANAGER_REVIEW", "to": "WITHDRAWN", "trigger": "manual", "on": "case", "order": 3,
    "name": { "en": "Withdraw", "ar": "سحب" }, "rights": { "allow": { "starter": true } }, "requiresComment": true },
  { "code": "ESCALATE", "from": "MANAGER_REVIEW", "to": "DIRECTOR_REVIEW", "trigger": "timer", "order": 4 },
  { "code": "APPROVE", "from": "DIRECTOR_REVIEW", "to": "REVIEWS", "trigger": "manual", "order": 1,
    "name": { "en": "Approve", "ar": "اعتماد" }, "rights": { "notStarter": true } },
  { "code": "REJECT", "from": "DIRECTOR_REVIEW", "to": "REJECTED", "trigger": "manual", "order": 2,
    "name": { "en": "Reject", "ar": "رفض" }, "requiresReason": true, "reasonList": "REJECT_REASONS" },
  { "code": "GIVE_UP", "from": "DIRECTOR_REVIEW", "to": "EXPIRED", "trigger": "timer", "order": 3, "wait": "P10D" },
  { "code": "HOST_WITHDREW", "from": "DIRECTOR_REVIEW", "to": "WITHDRAWN", "trigger": "message", "order": 4,
    "message": "purchase-withdrawn" },
  { "code": "APPROVE", "from": "FIN_REVIEW", "to": "FIN_OK", "trigger": "manual", "order": 1,
    "name": { "en": "Approve", "ar": "اعتماد" },
    "rights": { "notStarter": true, "notActorOf": ["MANAGER_REVIEW", "DIRECTOR_REVIEW"] },
    "form": [ { "key": "finNote", "label": { "en": "Note", "ar": "ملاحظة" }, "type": "textarea", "maxLength": 500 } ] },
  { "code": "REJECT", "from": "FIN_REVIEW", "to": "FIN_NO", "trigger": "manual", "order": 2,
    "name": { "en": "Reject", "ar": "رفض" }, "requiresReason": true, "reasonList": "REJECT_REASONS",
    "rights": { "notStarter": true, "notActorOf": ["MANAGER_REVIEW", "DIRECTOR_REVIEW"] } },
  { "code": "APPROVE", "from": "LEGAL_REVIEW", "to": "LEGAL_OK", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" },
    "form": [ { "key": "legalNote", "label": { "en": "Note", "ar": "ملاحظة" }, "type": "textarea", "maxLength": 500 } ] },
  { "code": "REJECT", "from": "LEGAL_REVIEW", "to": "LEGAL_NO", "trigger": "manual", "order": 2, "name": { "en": "Reject", "ar": "رفض" } },
  { "code": "JOINED", "from": "REVIEWS", "to": "AFTER_REVIEWS", "trigger": "joined", "order": 1 },
  { "code": "STALLED", "from": "REVIEWS", "to": "EXPIRED", "trigger": "timer", "order": 2, "wait": "P14D" },
  { "code": "ANY_REJECTED", "from": "AFTER_REVIEWS", "to": "REJECTED", "trigger": "automatic", "order": 1,
    "condition": { "any": [ { "field": "branches.FINANCE.outcome", "op": "eq", "value": "REJECTED" },
                            { "field": "branches.LEGAL.outcome", "op": "eq", "value": "REJECTED" } ] } },
  { "code": "ALL_APPROVED", "from": "AFTER_REVIEWS", "to": "RECORD", "trigger": "automatic", "order": 2 },
  { "code": "RECORDED", "from": "RECORD", "to": "APPROVED", "trigger": "jobCompleted", "order": 1 },
  { "code": "REFUSED", "from": "RECORD", "to": "NOT_RECORDED", "trigger": "jobFailed", "order": 2, "errorCode": "DUPLICATE" }
]
```

(The golden file's header is the document of 3.1 plus the variables `"level": { "type": "object" }`,
`"record": { "type": "object" }` and `"managerNote"`, `"finNote"`, `"legalNote"`, each
`{ "type": "string", "maxLength": 500 }`, and plus the queue `{ "code": "LEGAL", "name": { "en": "Legal",
"ar": "الشؤون القانونية" }, "audience": { "groups": ["LEGAL"] }, "distribution": "pull" }`.)

`people.leave-request` covers what the first does not: a `multi` committee read from the array variable
`committee` (`APPROVE: { "count": 2 }`, `REJECT: any`, a `deadlock` transition to a task step for an
administrator — three members in the main scenario; the scenario that takes the deadlock transition starts
with one member, whose approval can no longer reach the count), `sequential` approval over the array variable
`approvers` (`APPROVE: all`, `REJECT: any`, hence no `deadlock` transition), a `wait` step that leaves by the
message `leave-confirmed` (declared `keep`) or by a timer, a `call` to `people.balance-check`, the message
`leave-requested` with `starts`, `increment` on a resubmission counter with a `retain` task for the first
reviewer, and a `fork` with `join: any`.

## 4. Schema

Oracle schema `WORKFLOW`; platform conventions: `UPPER_SNAKE` names, ids `RAW(16)` (client-generated GUIDs),
`TIMESTAMP(7)` UTC, `ROW_VERSION NUMBER(19)` concurrency token, JSON in `CLOB`. `''` is never used as a key part
(Oracle reads it as NULL): the default scope is the literal `*`, and every column that is part of a unique key
is `NOT NULL`.

| Table | Key columns and constraints | Indexes |
|---|---|---|
| `DEFINITIONS` | `ID` PK · `DEF_KEY`, `VERSION`, `SCOPE` (`*` = default; given at import) · `OWNER` · `STATUS` (Draft/Published/Retired) · `LIVE_SLOT` (`DEF_KEY|SCOPE` while published, else NULL) · `NAME_EN`, `NAME_AR` · `USES_STARTER` · `DOCUMENT` CLOB, `DOCUMENT_HASH` (of the document without `layout`) · created/published/retired by+at · `ROW_VERSION` | **UQ (`DEF_KEY`,`VERSION`,`SCOPE`)** · **UQ (`LIVE_SLOT`)** — one published version per key and scope (DV-04) |
| `CASES` | `ID` PK · `DEFINITION_ID` FK (the pin, EX-01) · `DEF_KEY`, `DEF_VERSION`, `OWNER` · `BUSINESS_KEY` NVARCHAR2(128) · `OPEN_SLOT` (`DEF_KEY|SCOPE|BUSINESS_KEY` while open, a root and started with a business key; else NULL) · `SCOPE` · `STATUS` (Running/Suspended/Faulted/Completed/Cancelled) · `STEP`, `PREVIOUS_STEP`, `STEP_VISIT`, `STEP_ENTERED_AT` · `PARTICIPANTS` CLOB (the ordered people of the current multi-person visit; else NULL) · `OUTCOME`, `PRIORITY` · `TITLE_EN`, `TITLE_AR` · `DATA` CLOB (`vars`, `branches`, `calls`) · `STEP_ACTORS` CLOB (root only) · `STARTED_BY` (a person or NULL), `STARTED_BY_CLIENT`, `STARTED_AT`, `CLOSED_AT`, `SUSPENDED_AT` · `ROOT_CASE_ID`, `PARENT_CASE_ID`, `PARENT_STEP`, `PARENT_STEP_VISIT`, `BRANCH_CODE`, `DETACHED`, `DEPTH` · `JOIN_EXPECTED`, `JOIN_ARRIVED`, `JOIN_FIRED_AT` · `LAST_SEQ`, `EVENT_SEQ`, `TASK_EVENT_SEQ`, `JOB_EVENT_SEQ` · `OPEN_INCIDENTS` · `TRACE_PARENT` VARCHAR2(55) · `REVISION` · `ROW_VERSION` | **UQ (`OPEN_SLOT`)** (EX-02) · (`STATUS`,`DEF_KEY`,`STEP`) · (`DEF_KEY`,`SCOPE`,`BUSINESS_KEY`) · (`ROOT_CASE_ID`,`STATUS`) · (`PARENT_CASE_ID`,`PARENT_STEP_VISIT`) · (`STARTED_BY`,`STATUS`) · (`STATUS`,`CLOSED_AT`) |
| `TASKS` | `ID` PK · `CASE_ID` FK, `ROOT_CASE_ID` · `DEF_KEY`, `STEP`, `STEP_VISIT` · `TITLE_EN`, `TITLE_AR` · `QUEUE_ID`, `QUEUE_CODE` · `STATUS` (Ready/Reserved/Completed/Cancelled/Suspended), `RESUME_STATUS` · `ASSIGNEE`, `ASSIGNED_AT`, `DELEGATED_FROM` · `PARTICIPANT`, `ORDINAL` (multi) · `OUTCOME`, `COMPLETED_BY`, `COMPLETED_AT`, `ON_BEHALF_OF`, `INPUTS` CLOB (a vote's inputs) · `DUE_AT`, `OVERDUE_AT`, `BUSINESS_TIME`, `REMAINING_SECONDS` · `PRIORITY`, `SCOPE` · `CREATED_AT` (waiting time; kept on release and return) · `ROW_VERSION` | (`STATUS`,`QUEUE_ID`,`PRIORITY`,`CREATED_AT`) · (`ASSIGNEE`,`STATUS`) · (`CASE_ID`,`STEP_VISIT`) · (`ROOT_CASE_ID`) · (`STATUS`,`DUE_AT`) |
| `TASK_CANDIDATES` | `TASK_ID` FK · `KIND` (User/Group/Permission) · `VALUE` (subject, `<source>:<GROUP>`, permission code) · `SCOPE` — the case's scope when the rule is `scoped` (a membership matches at that scope or at `*`); the literal `~` (outside the scope grammar) when it is not (every membership matches) | PK (`TASK_ID`,`KIND`,`VALUE`,`SCOPE`) · (`KIND`,`VALUE`,`SCOPE`,`TASK_ID`) |
| `TIMERS` | `ID` PK · `CASE_ID` FK, `ROOT_CASE_ID` · `TASK_ID` · `JOB_ID` · `KIND` (Transition/TaskDue/Escalation/JobTimeout/Continue) · `REF` VARCHAR2(120) NOT NULL · `STEP_VISIT` · `DUE_AT` · `BUSINESS_TIME`, `REMAINING_SECONDS` · `STATUS` (Pending/Held/Fired/Cancelled/Failed) · `ATTEMPTS`, `LAST_ERROR` · `LEASE_OWNER`, `LEASE_UNTIL` · `CREATED_AT` · `ROW_VERSION` | **UQ (`CASE_ID`,`STEP_VISIT`,`KIND`,`REF`)** — each timer and each escalation entry once · (`STATUS`,`DUE_AT`) |
| `JOBS` | `ID` PK (the job key) · `CASE_ID` FK, `ROOT_CASE_ID` · `STEP`, `STEP_VISIT` · `JOB_TYPE` · `INPUT` CLOB · `STATUS` (Ready/Waiting/Leased/Completed/Failed/Incident/Cancelled) · `ATTEMPT`, `OFFERED_ATTEMPT`, `RETRIES_LEFT`, `NEXT_ATTEMPT_AT` · `LEASE_TOKEN`, `LEASE_OWNER`, `LEASE_UNTIL` · `RESULT` CLOB, `ERROR_CODE`, `LAST_ERROR` · `OUTCOME_PENDING` (None/Completed/FailedRetry/FailedFinal — an outcome parked while the case is held) · `CREATED_AT`, `COMPLETED_AT` · `ROW_VERSION` | **UQ (`CASE_ID`,`STEP_VISIT`)** — a retried step never makes a second job · (`JOB_TYPE`,`STATUS`,`NEXT_ATTEMPT_AT`) · (`STATUS`,`NEXT_ATTEMPT_AT`) |
| `HISTORY` | `ID` PK · `CASE_ID` FK, `ROOT_CASE_ID` · `SEQ` · `KIND` · `TRANSITION`, `FROM_STEP`, `TO_STEP`, `TRIGGER_KIND` · `ACTOR_ID`, `ACTOR_KIND` (User/Service/System), `CLIENT`, `ON_BEHALF_OF`, `ACTED_AS` (Candidate/Holder/Deputy/Administrator/Operator/Starter/Service/System), `AUTHORITY` (the rule part that matched) · `TASK_ID` · `REF_ID` RAW(16) (the other row the line is about) · `SUBJECT` VARCHAR2(36) (the other person of the line) · `COMMENT_TEXT`, `REASON_CODE` · `INPUTS` CLOB (sensitive masked), `EFFECTS` CLOB, `DETAILS` CLOB (the kind's own values, one flat JSON object) · `DEFINITION_ID`, `DEF_VERSION` · `TRACE_PARENT` · `AT` · `DWELL_SECONDS` | **UQ (`CASE_ID`,`SEQ`)** — order by `SEQ`, never by time (AO-01) · (`ROOT_CASE_ID`,`AT`) · (`AT`) |
| `INCIDENTS` | `ID` PK · `CASE_ID`, `ROOT_CASE_ID` · `KIND`, `CAUSE` · `STEP`, `STEP_VISIT`, `TRANSITION` · `TRIGGER_KIND` (what was being applied) · `MESSAGE`, `DETAILS` CLOB (the case, step, transition and value where the error occurred) · `REF_ID` (timer, job or task; part of the open incident's key, 5.2b) · `OCCURRENCES`, `LAST_SEEN_AT` · `OPENED_AT`, `RESOLVED_AT`, `RESOLVED_BY`, `RESOLUTION` | (`RESOLVED_AT`,`OPENED_AT`) · (`CASE_ID`) |
| `PENDING_MESSAGES` | `ID` PK · `MESSAGE_ID` · `PARKED_FOR` RAW(16) NOT NULL (the case a parked row waits for; the all-zero id for a kept row) · `NAME` · `ROOT_CASE_ID` (NULL before a case exists) · `DEF_KEY`, `SCOPE`, `BUSINESS_KEY` · `PAYLOAD` CLOB · `RECEIVED_AT`, `EXPIRES_AT` (NULL for a parked row) | **UQ (`MESSAGE_ID`,`PARKED_FOR`)** · (`ROOT_CASE_ID`,`NAME`) · (`PARKED_FOR`) · (`DEF_KEY`,`SCOPE`,`BUSINESS_KEY`) |
| `APPLIED_REQUESTS` | `REQUEST_KEY` PK VARCHAR2(150) (`cmd:<Client>:<CommandId>`, `msg:<MessageId>` or `http:<hash>`, 6.1) · `APPLIED_AT` · `CASE_ID` RAW(16) NULL (the case an HTTP request was applied to) — written by every attempt that saved something for a Kafka command, for a message (from either door) or for an HTTP request with an `Idempotency-Key`, and was not refused; purged after `Retention:MessagingDays` | — |
| `PEOPLE` | `SUBJECT` PK VARCHAR2(36) · `DISPLAY_NAME` · `ACTIVE` · `AWAY_FROM`, `AWAY_UNTIL`, `DEPUTY` · `UPDATED_AT` · `ROW_VERSION` | — |
| `PERSON_GROUPS` | PK (`SOURCE`,`SUBJECT`,`GROUP_CODE`,`SCOPE`) — `SOURCE` = the client that wrote the row | (`SOURCE`,`GROUP_CODE`,`SCOPE`) · (`SUBJECT`) |
| `PERSON_MANAGERS` | PK (`SOURCE`,`SUBJECT`,`RELATION`) · `MANAGER` | (`SOURCE`,`MANAGER`) |
| `QUEUES` | `ID` PK · `DEF_KEY`, `SCOPE`, `CODE` · `NAME_EN`, `NAME_AR` · `DISTRIBUTION`, `CAPACITY_PER_PERSON` (NULL = no limit), `ABSENCE_GRACE_SECONDS` (NULL = never returned) · `ROW_VERSION` — written from the document in the publish transaction and never deleted; the engine reads this row, never the pinned document, for a queue's distribution, capacity and grace | **UQ (`DEF_KEY`,`SCOPE`,`CODE`)** |
| `QUEUE_LEDGER` | PK (`QUEUE_ID`,`PERSON`) · `LAST_ALLOCATED_AT`, `ALLOCATED_COUNT` · `ROW_VERSION` — the fairness ledger and the per-person admission guard (QD-03, QD-06) | — |
| `CALENDARS`, `CALENDAR_DAYS` | PK (`OWNER`,`CODE`) · `TIME_ZONE` · `WEEK` CLOB (working intervals per weekday) · `ROW_VERSION` ‖ PK (`OWNER`,`CALENDAR_CODE`,`DAY`) · `KIND` (Holiday/Working) · `INTERVALS` — `OWNER` is a client code or `*`; a calendar has no scope | — |
| `SETTINGS` | PK (`OWNER`,`SETTING_KEY`,`SCOPE`) · `VALUE` · `ROW_VERSION` — `OWNER` is a client code or `*` | — |
| `MIGRATION_PLANS`, `MIGRATION_ITEMS` | plan: `ID` PK · from/to definition · `MAPPING` CLOB · `STATUS` (Planned/Running/Done/Stopped) · counts · `CREATED_BY`+at, `EXECUTED_BY`+at · `LEASE_OWNER`, `LEASE_UNTIL` · `ROW_VERSION` ‖ item: PK (`PLAN_ID`,`ROOT_CASE_ID`) · `STATUS` (Pending/Moved/Skipped/Failed; the item's concurrency token) · `DETAIL` | (`PLAN_ID`,`STATUS`) |
| platform tables | `OUTBOX_MESSAGES`, `OUTBOX_LOCK`, `INBOX_MESSAGES`, `IDEMPOTENCY_KEYS`, `JOB_LOCK` (seeded with the row `retention`, the constant `WorkflowJobs.Retention`) — from the building blocks, unchanged | — |

Notes that bind the engine and the stores:

- **`TIMERS.REF`** by kind — Transition: the timer transition's code · TaskDue: the task id · Escalation:
  `<task id>:<index of the entry>` · JobTimeout: `<job id>:<attempt>` · Continue: a new id (a case has at most
  one Pending or Held Continue timer: the engine reuses it, 5.2a). A held or shifted timer keeps its row. A
  timer is `Pending` only while its case is Running.
- **`HISTORY.KIND`** is the closed enum `HistoryKind`, stored as text: `CaseOpened`, `StepChanged`,
  `VoteRecorded`, `VariablesChanged`, `TaskClaimed`, `TaskAllocated`, `TaskReleased`, `TaskReturned`,
  `TaskReassigned`, `TaskDelegated`, `TaskEscalated`, `TaskOverdue`, `MessageApplied`, `MessageKept`,
  `JobAttemptFailed`, `JobOutcomeDeferred`, `ArrivalCounted`, `ArrivalDiscarded`, `ChildCancelled`,
  `TimerSkipped`, `IncidentOpened`, `IncidentResolved`, `CaseSuspended`, `CaseResumed`, `CaseCancelled`,
  `CaseClosed`, `OperatorMoved`, `VersionChanged`. Every line is a kind plus columns; no sentence is composed
  in engine code. History is append-only: no code path updates or deletes a line except retention.
- **History references.** A line names what it is about in columns, never in text.
  `REF_ID` — the job (`JobAttemptFailed`, `JobOutcomeDeferred`), the timer (`TimerSkipped`), the incident
  (`IncidentOpened`, `IncidentResolved`), the child case (`ArrivalCounted`, written on the parent;
  `ChildCancelled`), the migration plan (`VersionChanged`); NULL for every other kind.
  `SUBJECT` — the new holder (`TaskClaimed`, `TaskAllocated`, `TaskDelegated`, `TaskReassigned`; NULL when a
  reassignment leaves the task `Ready`) or the previous holder (`TaskReleased`, `TaskReturned`).
  `DETAILS` — `MessageApplied`, `MessageKept` { name, messageId } · `JobAttemptFailed`, `JobOutcomeDeferred`
  { attempt, errorCode, outcome } · `TaskEscalated` { entry, action } · `TimerSkipped` { kind, ref } ·
  `ArrivalCounted` { branch, outcome } · `IncidentOpened`, `IncidentResolved` { kind, cause, resolution } ·
  `VersionChanged` { fromVersion, toVersion } (its `FROM_STEP` and `TO_STEP` are the step before and after, its
  `DEF_VERSION` the new version) · `StepChanged` { leftOut } when a multi step leaves resolved people out ·
  `CaseClosed` { outcome }; NULL for every other kind.
  A reason a person typed (cancel, suspend, resume, move, reassign) is `COMMENT_TEXT`; `REASON_CODE` holds a code
  of a reason list or one of the engine's own words (`ParentLeft`, `JoinFired`, the reason of an assignment
  fallback).
- **`INCIDENTS.KIND`** is `IncidentKind` (`MoveFailed`, `NobodyResolved`, `JobRetriesExhausted`, `TimerFailing`);
  **`CAUSE`** is `IncidentCause`, the closed list of data errors of 5.2b (NULL for the other kinds);
  **`RESOLUTION`** is `Resolved`, `StepLeft`, `CaseClosed` or `Repaired`.
- **`STEP_ACTORS`** (on the root row): per `<definition key>/<step code>`, the ordered list of people who took a
  manual action there in this tree — the person an action was taken for (a delegated task), then the person who
  took it; the last 50 per step — and under `~last` the last person who took any. Written on every manual
  action, from whatever case of the tree; read by `notActorOf`, `retain` and `retainFrom` from the root, so the
  work done in a branch that is finished still counts. History is never loaded to decide.
- **Versions.** `CASES.ROW_VERSION` grows on every engine write to the row; the root's grows on every attempt
  that writes anything in its tree (§ 5.1) — it is the engine's guard and no person's form depends on it.
  `CASES.REVISION` is what a person saw: it grows when the step, status, variables or priority of that case
  change, and it is the `version` of case commands. `TASKS.ROW_VERSION` is the `version` of task commands: it
  grows when status, holder, delegation or outcome change; an overdue mark, a moved due time, a candidate
  refresh and an escalation notify do not grow it (platform rule B-01). `JOBS`, `TIMERS` and `QUEUE_LEDGER`
  grow on every write.
- **Audited by the platform** (`IsAuditable`): `Definition` (header columns; `DOCUMENT` and `DOCUMENT_HASH` are
  `IsNotAudited()`), `Calendar` with its days, `Setting`, `MigrationPlan`. Never audited: cases, tasks,
  candidates, timers, jobs, history, incidents, messages, people, queues and the ledger — `HISTORY` is their
  record, and auditing them would copy variable values to the audit topic.

Every unique key above is a database constraint, not a check-then-write in code. The same model runs on SQLite
in the integration tests and on Oracle when `COMPANY_ORACLE_TEST_CONNECTION` is set (§ 9.1).

## 5. Algorithms

`engine` is the one transition function (`CaseEngine`); time comes from `TimeProvider`. Every algorithm names
what a lost race produces. Error codes are written in their short form; on the wire each is `Workflow.` + that
form, except the platform's own `Concurrency.Conflict` and `Concurrency.VersionRequired` (§ 6.1).

### 5.1 The pipeline — the one write path (every door)

`ICasePipeline.RunAsync(target, trigger, principal, requestKey?, expectedVersion?, ct) : Result<Receipt>` —
interface in `Workflow.Application/Abstractions`, `CasePipeline` in `Workflow.Infrastructure`. It is the only
code that changes `CASES`, `TASKS`, `TASK_CANDIDATES`, `HISTORY`, `INCIDENTS`, `QUEUE_LEDGER`,
`PENDING_MESSAGES`, `APPLIED_REQUESTS`, `TIMERS` and `JOBS`. HTTP handlers, workers and the Kafka consumer call
it and never save case data themselves. Three statements write outside it; each is a conditional `UPDATE` or
`DELETE` of single rows that moves no case: the timer claim, release and failure penalty (`LEASE_OWNER`,
`LEASE_UNTIL`, `ATTEMPTS`, `DUE_AT`, `LAST_ERROR` — 5.4), the job `activate` and `extend` (`STATUS` Ready →
Leased, `LEASE_TOKEN`, `LEASE_OWNER`, `LEASE_UNTIL` — 5.7), and the deletion of expired kept messages (5.8).

`Receipt` = `{ CaseId, RootCaseId, Version (the target's new REVISION, or task ROW_VERSION), Kind: Applied |
NoChange | Existing | Duplicate | Deferred, Detail? (a claim: Claimed | AlreadyHolder; a message: Applied |
Kept | Started) }`. Over HTTP every kind answers 200 (a new case 201); over Kafka none of them emits
`CommandRejected`.

```
triggers
  commands  Start · Act · CaseAct · Claim · Release · Delegate · Reassign · SetVariables
            · Cancel · Suspend · Resume · Move · Migrate · ResolveIncident
  facts     TimerFired · TimerFailed · DeliverMessage · OfferKept · JobCompleted · JobFailed · JobRetry
            · Allocate · ReturnAbsent
  (a branch arrival, a join and a re-evaluation are not triggers: they happen inside the trigger that causes them)

run: up to 1 + Workflow:Engine:CommandRetries attempts (default 1 + 3)
  one attempt = a fresh DI scope (its own WorkflowDbContext, IOutbox, IRealtimeNotifier)
    Oracle : BEGIN an explicit transaction · SQLite : none — the single SaveChanges is the transaction
    requestKey given and APPLIED_REQUESTS has it → Receipt Duplicate (nothing written) — checked first, before any
             case is looked for
    root = the root of the target, an unlocked indexed read on both databases: the id of a case, task, job, timer
             or incident → its ROOT_CASE_ID; (definition key, scope, business key) → the case that holds that
             OPEN_SLOT. None: a Start starts (no lock), a delivery goes on without a tree (5.8), anything else is
             refused — Case.NotFound, or Task.NotFound, Job.NotFound, Incident.NotFound for those ids
    Oracle : SELECT ID FROM CASES WHERE ID = :root FOR UPDATE WAIT :Engine:RootLockWaitSeconds   -- raw command on the context's connection
    tree = load the CaseTree of the root (12.2)                       -- always after the lock
    outcome = engine.Apply(tree, target, trigger, principal, now)     -- 5.2; works on the loaded tree, in memory
        Refused(error)    nothing is written; the error is the answer
        Fault(dataError)  nothing of this run is kept: the change tracker is cleared and the tree is loaded again in
                          the same transaction (its root version must be the one read before, else lost race), then
                          outcome = engine.RecordFault(tree, target, trigger, principal, dataError, now)   -- 5.2b
        Applied(facts, receipt)
    expectedVersion given and ≠ the target's version as loaded → Concurrency.Conflict, nothing written, no retry.
        A Refused outcome is answered first: a specific refusal wins over staleness.
    nothing changed (no row added or modified, no fact) → nothing is written, Receipt NoChange — a repeated
        Cancel or Suspend, a claim by the holder, an Allocate that found nobody, a CompleteJob of a finished job
    write: the root row with ROW_VERSION + 1 WHERE ROW_VERSION = the value read — in every attempt that writes
           anything, also when it changed only a child, a task or a kept message; every other changed row on its
           own version; history lines; APPLIED_REQUESTS(requestKey) — never when the answer is a refusal (a
           command's recorded fault saves its incident and no key, 5.2b); for a Migrate that moved its tree, that
           tree's MIGRATION_ITEMS row (5.10); facts → FactPublisher → IOutbox (6.2); IRealtimeNotifier.Changed
           (§ 8) — all before the save
    ONE SaveChangesAsync → (Oracle) COMMIT → OutboxSignal.Notify()
  lost race = DbUpdateConcurrencyException · unique violation · deadlock (ORA-00060) · lock wait expired
              (ORA-30006) · SQLite busy/locked, as told by IConflictClassifier (Oracle ORA-00001; SQLite error 19
              with extended codes 2067 and 1555) → the transaction rolls back whole, the scope is disposed and the
              next attempt starts in a new scope: nothing the failed attempt computed or tracked survives (CI-05).
  still in conflict after the last attempt: a person gets 409 Concurrency.Conflict; a worker leaves its row as it
              was (lease released, ATTEMPTS unchanged — a conflict is not a failure); the Kafka consumer throws
              and the platform redelivers.
```

Why it holds on both databases: the tree is the consistency unit. Every attempt that writes rewrites the root
row on its version, so two attempts on one tree can never both commit from the same read, with or without a
lock. The Oracle row lock only makes the second one wait instead of retrying. The principal and the command
are the only things carried from one attempt to the next; ids, sequence numbers and `now` are computed again.

A client's own staleness is separate from a race: task commands carry the task's `version`, case commands the
case's `REVISION`; a different current value answers `Concurrency.Conflict` (409) without retry — unless the
fresh state already refuses the command with its own code (two claims with the same version: one `Claimed`,
one `Task.ClaimedByOther`).

Locks: the root case row first, and never a second root in one attempt; then `QUEUE_LEDGER` rows in the order
the admissions are asked (5.6). Two attempts of different trees that cross on two ledger rows end in ORA-00060
for one of them — a lost race, retried. A timer claim that meets ORA-00060 has claimed nothing; the next poll
claims again. A second writer of the same request key loses on the primary key of `APPLIED_REQUESTS` and finds
the key at its next attempt.

### 5.2 `engine.Apply` — the order inside one trigger (EX-04)

```
0 status      the table of 5.2a decides: apply · refuse · defer
1 transition  manual: the transition the command names, of the case's current step (a task action: of the open task's
              step visit; a case action: of the step visit the request names, which must be the case's own — an
              action sent from an old screen is never taken by a later step that offers the same code)
              → gone: Action.StepMoved (the case left that step) | Action.NotOffered (no such action here);
              the case-action endpoint naming a task action → Action.TaskRequired; `complete` naming a case action →
              Action.NotOffered
              any other trigger: the step's transitions of that trigger that match the event (message: same name;
              timer: the transition the timer row names; jobFailed: per 5.7), in (order, code); the first whose
              condition holds. None holds → message: as if not awaited (5.8) · timer: the row closes as Fired,
              history TimerSkipped, no re-arm · jobCompleted, joined, deadlock: data error NoEligibleTransition (5.2b)
2 rights      manual only: lines 1–3 of mayAct / mayActOnCase (§ 8) — the same function lists the offered actions (SA-02)
3 inputs      form validated, comment / reason required, declared keys only (EX-13, HT-08) → Action.InputsInvalid
4 condition   manual: line 4 of the same function, evaluated on the stored data → Action.ConditionFalse
5 vote        multi steps only (below) — may end the trigger here
6 move        a task action completes its task first (Completed, OUTCOME = the transition code, COMPLETED_BY,
              ON_BEHALF_OF; TaskCompleted) → merge the inputs → exit effects (step.onExit) → transition effects
              → PreviousStep, Step, StepVisit + 1, StepEnteredAt; REVISION + 1; PARTICIPANTS cleared;
              a joined move sets JoinFiredAt = now
7 leftovers   of the visit that was left, whatever the transition: the other open tasks → Cancelled (their timers
              too), every Pending and Held timer → Cancelled, the open job → Cancelled (JobCancelled), every open
              child of that visit that is not detached → Cancelled depth-first with its own leftovers (history
              ChildCancelled, reason ParentLeft | JoinFired), the open incidents of that visit → resolved (StepLeft),
              the rows parked for the case (5.8) → deleted
8 enter       entry effects (step.onEnter) → enter(step) by kind. enter never moves the case: it creates rows and
              queues consequences on the work list.
                every kind  one Transition timer per timer transition of the step that has a wait; a kept row (never
                            a parked one) whose name matches a message transition of the step is queued
                task   resolve actors → create task(s) + candidates → assignment (§ 8) → due time → TaskDue and
                       Escalation timers. A multi step: the participants (below), their tasks, then the deadlock
                       test — a deadlock found here is queued on the work list
                wait   nothing more
                job    insert the job (Ready, attempt 1) + JobCreated + its JobTimeout timer (5.7)
                fork   set the join counters, clear this fork's branches.<CODE>, create every child, then enter each (5.5)
                call   resolve the called definition (the live version, read in this transaction, or the pinned
                       number, looked up as in 5.3 at the case's scope; none → data error CalledDefinitionNotLive),
                       create the one child with call.input, enter it (5.5)
                end    close: status Completed, outcome, CLOSED_AT, OPEN_SLOT = NULL; every open descendant, detached
                       included → Cancelled with its leftovers; its open incidents → resolved (CaseClosed); a root
                       deletes the kept messages under it; a child queues its arrival on the parent (5.5)
9 record      history line (SEQ = LastSeq + 1); facts, each taking the next number of its topic's counter (6.2)
10 work list  until it is empty: queued arrivals and join checks (5.5) → a deadlock found at entry (its deadlock
              transition, as System) → queued kept messages → the automatic chain: the first eligible automatic
              transition by (order, code), applied from step 6.
              One counter per trigger, shared by the whole tree, counts every move made without waiting (automatic
              transitions, a joined transition, a deadlock transition, every child entered). At Workflow:Engine:MaxAutomaticSteps
              (default 64) → data error AutoCapReached. A child is never created at
              DEPTH ≥ Workflow:Engine:MaxTreeDepth (default 8) → data error TreeTooDeep.
A data error at any step ends the run with Fault: nothing of the trigger is kept (5.2b).
```

**Participants and votes (step 5).** The participants of a `multi` step are fixed at entry and stored in order
(`CASES.PARTICIPANTS`): the people the rule resolves who are in the directory, active and not excluded owners
(§ 8); an away person stays (the deputy acts for him). The people left out are named on the entry's history
line. Nobody at all → `fallback` as one ordinary task, whose completion is no vote: it takes its transition.
Nothing changes the list afterwards: a reassignment or a delegation changes the task only, never to another
participant of the visit (`Task.NotCandidate`), and an escalation `reassign` leaves the participants out of
its candidates.

A vote completes the person's task with `OUTCOME` = the transition code; its validated inputs are stored on
the task (`INPUTS`), its comment and reason on the history line; the task's timers are cancelled. The rule of
that transition is met → merge the inputs of this deciding vote and continue with the move (step 6). Otherwise
the vote is recorded (history `VoteRecorded`, facts) and the deadlock test runs: for every listed transition
T, `votes(T) + remaining < needed(T)`, where remaining = the open tasks of the visit plus, for `sequential`,
the participants who have no task yet; needed = 1 for `any`, n for a count, the number of participants for
`all` (unreachable once another transition has a vote). True for every T → the `deadlock` transition, a move
of its own made as System from step 6. Else `sequential` creates the task of the next participant, and the
trigger ends. The same test runs at entry (fewer participants than a count asks): a deadlock found there is
taken from the work list (step 10).

### 5.2a Status × trigger

| Trigger | Running | Suspended | Faulted | Completed / Cancelled |
|---|---|---|---|---|
| Act, CaseAct, Claim, Release, Delegate, Reassign | apply | refuse `Case.Suspended` | refuse `Case.Faulted` | refuse `Case.Closed` |
| Allocate, ReturnAbsent, JobRetry, OfferKept | apply | nothing | nothing | nothing (a kept row of a closed tree is deleted) |
| TimerFired | apply | not claimed: its timers are `Held` | not claimed: `Held` | timer → Cancelled |
| TimerFailed | apply | apply | apply | timer → Cancelled |
| JobCompleted / JobFailed | apply (5.7) | **defer**: the outcome is parked on the job row (5.7), history `JobOutcomeDeferred`; no move | defer | accepted, nothing applied |
| DeliverMessage | apply (5.8) | **defer**: parked in `PENDING_MESSAGES` (5.8) | defer | 5.8 (start, keep or refuse) |
| SetVariables | apply, then the work list | apply (no work list) | apply (no work list) | refuse `Case.Closed` |
| Suspend | → Suspended | NoChange | refuse `Case.Faulted` | refuse `Case.Closed` |
| Resume | refuse `Case.NotSuspended` | → Running | refuse `Case.NotSuspended` | refuse `Case.Closed` |
| Cancel | apply | apply | apply | NoChange |
| Move | apply | refuse `Case.Suspended` | apply — a repair | refuse `Case.Closed` |
| Migrate | apply | skipped, reported | skipped, reported | skipped |
| ResolveIncident | apply | refuse `Case.Suspended` | apply (5.2b) | NoChange |

A deferred trigger is a fact: it is never refused for status and never answered with `CommandRejected`. A
command on a case whose **root** is Suspended is judged as on a Suspended case, whatever the case's own status
(a Faulted branch of a suspended tree is repaired after the Resume).

```
hold(case)        its open tasks → Suspended (RESUME_STATUS remembers); its Pending timers → Held with the lease cleared
                  and REMAINING_SECONDS = the time left to DUE_AT — working seconds on the case's calendar when the timer
                  runs in business time, else wall seconds; negative when past due.
release(case)     its tasks back to RESUME_STATUS; its Held timers → Pending with DUE_AT = calendar.add(now, remaining)
                  (or now + remaining; due now when nothing is left); a task's DUE_AT moves with its TaskDue timer;
                  and the case is given its Continue timer.
Continue timer    a case has at most one Pending or Held Continue timer. Giving a case its Continue timer returns a
                  Held one to Pending (due now), leaves a Pending one alone, and otherwise creates one, due now.
Continue          the fire of a Continue timer (5.4) — a fact. In order: the outcome parked on the case's job, through
                  5.7 → the join check (5.5) → the rows parked for the case, oldest first, then the kept rows that
                  match its step (5.8) → the work list (step 10). Nothing to do → the timer is Fired and nothing else
                  changes.
Cancel(reason)    root only (a child id → 409 Case.NotRoot). Depth-first over the tree: open tasks → Cancelled, timers →
                  Cancelled, open jobs → Cancelled (JobCancelled), kept messages deleted, open incidents resolved
                  (CaseClosed); every open case → Cancelled, CLOSED_AT = now, OPEN_SLOT = NULL. No effects, no arrival,
                  no join. History CaseCancelled with the reason on each case; one CaseCancelled event, for the root,
                  and ChildCaseCancelled for each child.
Suspend(reason)   root only, and the root is Running; every Running case of the tree → Suspended, SUSPENDED_AT = now,
                  hold. A Faulted case of the tree stays Faulted: it is held already.
Resume            root only; every Suspended case → Running, release. Faulted cases stay held. The handler then claims
                  and fires the Continue timers at once, root first, then children in creation order; the timer worker
                  fires whatever a crash left. Each Continue is its own trigger: one that faults holds only its case.
Move(to, reason)  an operator's repair; `to` is a step of the pinned version inside the case's own region (the main flow
                  for a root, its branch for a child). Closes the leftovers of the current visit (step 7) — the held
                  tasks and timers of a Faulted case are leftovers too, and its open incidents are resolved; no exit or
                  transition effects; a Faulted case → Running; then entry effects, enter(to) and the work list.
                  History OperatorMoved (from, to, reason).
SetVariables      declared keys only, validated; written to the addressed case and, for the same keys, to its open
                  branch children (called children are not touched); titles rendered again; then the work list on each
                  of them that is Running.
```

Suspend, Resume, Cancel and Move require `reason`. Suspend and Resume write `CaseSuspended` / `CaseResumed` and
emit the event of the same name on every case whose status they change, never on the root alone.

### 5.2b Data errors and incidents (ER-01)

A **data error** is something a definition or a case's data makes impossible. `IncidentCause` is the closed
list: a Value that yields nothing where one is required (`ValueMissing`), a `unique` decision with more than
one match (`DecisionNotUnique`), a duration that does not resolve to a positive bounded time
(`DeadlineUnresolved`), a call input the called definition refuses (`CallInputInvalid`), a called definition
with no live version (`CalledDefinitionNotLive`) or one that uses the starter in a tree that has none
(`StarterMissing`), a value an effect writes that does not fit the type or a constraint of its declared
variable (`ValueInvalid`), a write that leaves `DATA` larger than `Engine:MaxDataBytes`, or data for an event
(a job input, a signal payload) larger than `Engine:MaxEventDataBytes` as the event carries it (`DataTooLarge`),
`AutoCapReached`, `TreeTooDeep`, `NoEligibleTransition`. The engine never throws for these and never drops them.

- **A trigger is applied whole or not at all.** A data error anywhere in its run — its first move, a later move
  of the chain, a branch it enters, a join it causes — ends the run with `Fault`, and nothing of the run is
  saved (5.1): no timer is consumed, no job completed, no arrival counted and no message applied by a run that
  failed. The engine needs no undo.
- The pipeline then records the fault on the freshly loaded tree, in the same attempt and the same save
  (`RecordFault`). The **faulted case** is the case the trigger was being applied to: the case of the command,
  of the timer, of the job, of the task — and, for a message (DeliverMessage, OfferKept), the receiving case in
  whose run the error arose (`Fault` carries its id). The error itself may lie further on, in a child or a
  parent that the run reached: `DETAILS` says where.
  - a **command**: answered 409 `Action.DataError` with the cause. The incident `MoveFailed` is written on the
    faulted case; that case keeps its status and step, so another action (a reject instead of an approve) still
    works and the person acts again after the repair. The save holds the incident, its history line and its
    event, and no `APPLIED_REQUESTS` row: over Kafka it is a refusal like any other (`CommandRejected`), and a
    redelivery is judged again, adding only to `OCCURRENCES`. A Start has no case yet: it is refused, nothing
    is written, the refusal is logged and counted.
  - a **fact**: accepted. The faulted case becomes Faulted and is held (5.2a). The fact is parked so that
    nothing is lost — a job outcome on the job row (5.7), a message as parked rows (5.8); a timer simply stays,
    held with the rest — and `APPLIED_REQUESTS` gets the request key. Other cases of the tree go on.
  - both write the incident (`KIND MoveFailed`, `CAUSE`, the faulted case's step and visit, `TRIGGER_KIND`,
    and in `DETAILS` the case, step, transition and value where the error occurred), `OPEN_INCIDENTS + 1`,
    history `IncidentOpened` and `CaseIncidentRaised`.
- One open incident per (case, step visit, kind, cause, transition, `REF_ID`): a repeat only adds to
  `OCCURRENCES` and `LAST_SEEN_AT`.
- The engine closes an open incident in the transaction that removes its cause: its step visit is left (5.2
  step 7, `StepLeft`), its case closes or is cancelled (`CaseClosed`), its task is claimed or reassigned
  (`NobodyResolved` → `Repaired`), its job is completed late (`JobRetriesExhausted` → `Repaired`) — with history
  `IncidentResolved`, `CaseIncidentResolved` and `OPEN_INCIDENTS − 1`.

| Kind | Raised when | Case afterwards | Repaired by |
|---|---|---|---|
| `MoveFailed` | a data error, as above | Faulted and held when a fact raised it; unchanged when a command did | the operator fixes the data (variables, a setting, a calendar, the directory), then `resolve`; or `move` to a step that waits (for a defect of the definition itself: move, then migrate to the corrected version); or `cancel` |
| `NobodyResolved` | a task step and its `fallback` resolve nobody | Running; the task is `Ready` with no candidate, visible to administrators | `resolve` resolves the actors again: somebody found → the candidates are written, the assignment of § 8 is applied and the incident closes; still nobody → nothing is written, 409 `Incident.StillFailing`. Or `reassign` |
| `JobRetriesExhausted` | 5.7 | Running; the job is `Incident` | `resolve`: `RETRIES_LEFT` = the step's retries, `ATTEMPT + 1`, `Waiting`, `NEXT_ATTEMPT_AT` = now — the watchdog offers it (5.7); or a late `CompleteJob` |
| `TimerFailing` | 5.4, after `MaxTimerAttempts` technical failures | unchanged; the timer is `Failed` | `resolve`: `ATTEMPTS` = 0 and the timer → Pending — or, when its case is Suspended or Faulted, → Held with `REMAINING_SECONDS` as hold computes it, so that it returns with the case's release |

`POST /incidents/{id}/resolve` runs trigger `ResolveIncident` through 5.1 and never only sets a flag. For a
`MoveFailed` that a fact raised (its case is Faulted): the incident closes (`RESOLVED_AT`, `RESOLVED_BY`,
`Resolved`), the case returns to Running and is released (5.2a). The handler then claims and fires, each as
its own trigger, the case's `Continue` timer and after it the case's timers that are then due, in `DUE_AT`
order: what was parked and whatever is now eligible is applied. If one of these runs faults again, the case
is Faulted again with a new incident and the call answers 409 `Incident.StillFailing` naming it; otherwise
200 — also when a worker claimed a timer first or a run ended in conflict (the worker's run then decides). For
a `MoveFailed` that a command raised, `resolve` only closes the incident. A resolved incident answers 200
unchanged. Exceptions mean bugs; they roll the transaction back.

### 5.3 Start

```
start(definitionKey, businessKey?, scope = '*', variables, version?, starter?):
  def = when a version is asked: (key, scope, version) ?? (key, '*', version), Published or Retired only — a
        Draft is never found (it was not validated and can still change) — none → Definition.NotFound;
        else the live version of (key, scope) ?? (key, '*'), none → Definition.NotFound
        -- read by LIVE_SLOT inside the attempt on every start; the pointer is never cached (DV-05, DV-08, DV-09)
  rights: a person must match definition.access.start for the scope (Case.StartNotPermitted); a Service principal
          passes by ownership (6.5). def.USES_STARTER and no person → Case.StarterRequired
  variables validated against the declared schema (Case.VariablesInvalid); business key ≤ 128 characters;
          over Kafka a missing business key → Case.BusinessKeyRequired
  an open case holds OPEN_SLOT = key|scope|businessKey → return it (Receipt Existing)
  insert the case (Running, STEP = start, OPEN_SLOT, PRIORITY 5) → history CaseOpened → kept messages for
  (key, scope, businessKey) move under its root → enter(start) → work list
  -- priority: a child takes its parent's at creation; a task takes its case's and follows it when setPriority
  -- changes it; a higher number is served first
  a data error in this run → refused Action.DataError; nothing is created (5.2b)
  lost race: two starts of one business key → the unique OPEN_SLOT refuses the second; its attempt restarts clean,
             finds the open case and returns it; none (it closed meanwhile) → it starts.
```

The business key deduplicates a start only while the first case is open; a case that ends inside its start
transaction never holds the slot. A repeat after the close is stopped by the door: `APPLIED_REQUESTS` for
`StartCase`, the `Idempotency-Key` for `POST /cases`.

### 5.4 Timers

```
every Workflow:Workers:TimerPollSeconds on every pod (no leader):
  claim — provider SQL, one statement; :claim = '<machine name>:<a new GUID per round>':
     UPDATE TIMERS t SET LEASE_OWNER = :claim, LEASE_UNTIL = :until, ROW_VERSION = ROW_VERSION + 1
      WHERE t.ID IN (SELECT ID FROM TIMERS WHERE STATUS = 'Pending' AND DUE_AT <= :now
                       AND (LEASE_UNTIL IS NULL OR LEASE_UNTIL < :now) ORDER BY DUE_AT FETCH FIRST :batch ROWS ONLY)
        AND t.STATUS = 'Pending' AND t.DUE_AT <= :now AND (t.LEASE_UNTIL IS NULL OR t.LEASE_UNTIL < :now)
     the eligibility is repeated on the outer row so that a claimer that waited takes other rows or none;
     the round then reads its rows back WHERE LEASE_OWNER = :claim
     (a handler that fires one timer at once — Resume, resolve — claims that one row the same way)
  for each claimed timer, within Workers:RoundBudgetSeconds, each through 5.1 (TimerFired):
     under the tree's guard the timer row is read again. A row that is not Pending, or whose lease is not ours, is
     left alone. A Pending row of ours fires only if the case stands at the timer's STEP_VISIT, its task (TASK_ID) is
     open and its job attempt is the current one; otherwise it is set Cancelled (TM-03).
     Transition: the timer transition (5.2) · TaskDue: OVERDUE_AT + TaskOverdue · JobTimeout: 5.7 · Continue: 5.2a
     · Escalation: notify | reassign | move — every entry that fires writes history TaskEscalated and emits
       TaskEscalated; notify also emits TaskNotificationRequested; reassign also writes TaskReassigned; an entry
       whose `to` yields nobody writes TimerSkipped instead.
     A fired timer is set Fired in the same transaction.
  a technical failure (an exception): UPDATE … SET ATTEMPTS + 1, DUE_AT = now + backoff, lease cleared
     WHERE ID = :id AND LEASE_OWNER = :claim AND STATUS = 'Pending' — backoff = Workers:TimerBackoffSeconds doubled
     per attempt, at most Workers:TimerMaxBackoffSeconds. After Workers:MaxTimerAttempts the worker runs trigger
     TimerFailed through 5.1: the timer → Failed, incident TimerFailing (REF_ID = the timer), history IncidentOpened,
     CaseIncidentRaised; the case keeps its status and the other timers of the batch still fire (TM-04).
     A data error is not a failure: nothing of the run is kept, the case is Faulted and held, the timer with it (5.2b).
  release at the end of a round and on shutdown: the same conditional UPDATE without the penalty.
  every round (timers, messages, distribution, migrations, retention) has the budget Workers:RoundBudgetSeconds: it
     asks between two items and takes no new one when the budget is spent, and it answers how it ended -
     Completed | Partial (items left for the next round) | Deferred (another pod runs it now or ran it a moment
     ago). The worker of a pod runs each round on its own loop, so a slow round keeps no other round waiting;
     POST /v1/operations/rounds/{name}/run answers the same outcome to a scheduler outside the service.
lost race: a person and a timer at the same moment → whichever commits first; the other finds the step visit changed
           and does nothing. Two pods → the claim gives each row to one. After downtime a timer fires once (TM-05).
```

### 5.5 Fork, call and join

```
enter fork: 1 JoinExpected = all → n | any → 1 | count → k | none → 0; JoinArrived = 0; JoinFiredAt = null;
              branches.<CODE> cleared for this fork's branches
            2 insert every child (PARENT_STEP, PARENT_STEP_VISIT = the parent's new StepVisit, DEPTH + 1, the root's
              starter, the parent's priority, a copy of the parent's whole DATA — vars, branches, calls — as it
              stands after step 1; a join-none fork marks them DETACHED)
            3 enter the children in document order; a child that reaches an end during its entry queues its arrival
            4 after the parent's history line: the queued arrivals, then one join check
enter call: the same with one child: JoinExpected = 1; results under calls.<STEP>; the child's DATA holds only
            call.input as vars (branches and calls empty). The called definition has USES_STARTER and the root
            has no starter → data error StarterMissing; no child is created.

arrival (a child entered an end; same transaction, from the work list):
  the child closes with its outcome in any case
  counted only if the child is not detached, the parent is open, stands at the child's PARENT_STEP and
  parent.StepVisit = child.PARENT_STEP_VISIT and JoinFiredAt is null
      → parent.JoinArrived + 1; write branches.<CODE>.outcome and one branches.<CODE>.<key> per declared output
        (a call: calls.<STEP>.outcome, calls.<STEP>.<key>; an output the child does not hold is written as
        absent); history ArrivalCounted on the parent
  otherwise → history ArrivalDiscarded on the child; nothing is written on the parent
join check (after an arrival, once after entry, and in the parent's Continue):
  parent Suspended or Faulted → nothing now (its Continue checks again)
  JoinFiredAt is null and (JoinArrived >= JoinExpected, or a counted arrival of this visit has an outcome in
  endEarlyOn — read from branches.<CODE>.outcome)
      → the joined transition on the parent (step 6 sets JoinFiredAt; its leftovers cancel the children of this visit
        still open, reason JoinFired — PL-03)
join none: the joined transition fires in the join check after entry; its children are detached: they never report,
           and they are cancelled when the case that forked them closes (step 8 `end`).
lost race: two branches finishing together are two attempts on one tree; the second sees the first's arrival
           (it waited on the lock, or it retried on the root's version) — the parent moves once (PL-02).
```

### 5.6 Claim, allocate, admission

```
claim, release, delegate, reassign, allocate and absence return are triggers of 5.1; under the tree's guard the task
is read again and the answer comes from the fresh state.
claim(task, person, version)      results: Claimed · AlreadyHolder · ClaimedByOther · CapacityReached · NotCandidate
                                  · TaskClosed. A task with a queue: admission(queue, person) before the holder is
                                  set; refused → CapacityReached.
allocate(task)                    candidates = the available people among the task's candidate rows (the step's actors
                                  rule when it has one, else the queue's audience): active, not away, in the group at
                                  the scope — minus excluded owners (§ 8), minus those at capacity;
                                  chosen = strategy(candidates, ledger, loads) — a pure function:
                                    roundRobin     longest since last allocated → never allocated first → lowest subject
                                    shortestQueue  fewest held in the queue → never allocated → oldest last allocated →
                                                   lowest subject
                                  then admission(queue, chosen); refused → the next candidate;
                                  nobody → the task stays Ready and waits for the distribution pass
admission(queue, person)          read the QUEUE_LEDGER row (insert it when missing; a unique violation restarts the
                                  attempt), with FOR UPDATE on Oracle → count the person's Reserved tasks of this
                                  QUEUE_ID, stored plus those this attempt has already given him (the same for the
                                  loads the strategy reads) → at capacity? refuse → write LAST_ALLOCATED_AT = now,
                                  ALLOCATED_COUNT + 1 WHERE ROW_VERSION = the value read, in the same save as the
                                  assignment (QD-03, QD-06). The conditional write admits one of two on every database.
lost race: two claims → one Claimed, one ClaimedByOther (5.1: the specific refusal is answered before staleness);
           two allocations at capacity − 1 (two trees) → one admitted, the other restarts and sees the count.
```

### 5.7 Jobs

```
A job has one attempt counter and one place that offers an attempt.
create (enter)   ATTEMPT = 1, OFFERED_ATTEMPT = 1, Ready, RETRIES_LEFT = retries, NEXT_ATTEMPT_AT = now;
                 JobCreated(attempt 1, deadline); timer JobTimeout REF <jobId>:1 at now + timeout
complete(jobId, attempt?, leaseToken?, result)   under the tree's guard:
                 Completed already → NoChange (idempotent); Cancelled or Failed (its step was left) → accepted,
                 nothing applied; an unknown job → Job.NotFound; a result that is not a JSON object → Job.ResultInvalid;
                 a token, when given, must equal the lease as it stands (else Job.LeaseLost); over the pull API a
                 Leased job is reported with its token and by nobody else (no token → Job.LeaseLost), also after
                 LEASE_UNTIL while no other worker took it; over Kafka the owning client system reports without one;
                 accepted from any attempt while the job is Ready, Waiting, Leased or Incident (work done is work done)
                 → Completed, result under vars.<resultInto>, timers cancelled, an open JobRetriesExhausted incident
                 repaired → the jobCompleted transition (5.2)
fail(jobId, attempt, leaseToken?, errorCode, message, retry)   under the tree's guard:
                 a finished or unknown job: as complete; a token, when given, must equal the lease as it stands, and
                 over the pull API a Leased job is failed only with its token and while LEASE_UNTIL >= now (else
                 Job.LeaseLost: the attempt is free for another worker); attempt ≠ ATTEMPT → refuse Job.StaleAttempt.
                 A refusal writes nothing.
                 1 a jobFailed transition whose errorCode equals the reported code and whose condition holds → take it
                   (job → Failed), whatever `retry` says
                 2 else retry asked and RETRIES_LEFT > 0 → Waiting, RETRIES_LEFT − 1, ATTEMPT + 1, lease cleared,
                   NEXT_ATTEMPT_AT = now + backoff · 2^(the failed attempt − 1) capped at Jobs:MaxBackoff, plus jitter
                   from an injected random source; the failed attempt's timeout timer Cancelled; history
                   JobAttemptFailed; nothing is emitted now
                 3 else the jobFailed transition without errorCode whose condition holds → take it (job → Failed,
                   job.errorCode set)
                 4 else status Incident, incident JobRetriesExhausted; the case waits visibly (SP-07)
parked outcome   on a Suspended or Faulted case (5.2a), and when the outcome's own run faults (5.2b): the checks that
                 need no move answer first (a finished job, the lease token, a stale attempt); then
                 OUTCOME_PENDING = Completed | FailedRetry | FailedFinal with RESULT / ERROR_CODE / LAST_ERROR, the
                 attempt's JobTimeout timer Cancelled, history JobOutcomeDeferred. One outcome is parked at most:
                 with Completed parked every later outcome is NoChange; a parked failure is replaced by a complete
                 and left alone by another fail. activate and the watchdog skip a job with a parked outcome. The
                 case's Continue applies the parked outcome by the rules above and clears it.
JobTimeout(n)    n ≠ ATTEMPT, the job is not open, or an outcome is parked on it → the timer is Cancelled; else
                 fail(retry = true, "Timeout"). `timeout` counts from the moment an attempt is offered, on both paths.
watchdog         every Jobs:WatchdogSeconds on every pod, each job through 5.1 (JobRetry):
                 Waiting with NEXT_ATTEMPT_AT <= now → Ready, OFFERED_ATTEMPT = ATTEMPT, JobCreated(ATTEMPT), timer
                 JobTimeout <jobId>:<ATTEMPT> — the only emitter of a retry (a second pod finds the job Ready and does
                 nothing); Leased with LEASE_UNTIL < now → Ready, same attempt (the attempt's timeout bounds a worker
                 that keeps dying)
activate(types, max, lease, worker)   the pull path: one conditional UPDATE per job, like the timer claim: Ready rows
                 of the asked types with NEXT_ATTEMPT_AT <= now and no parked outcome, whose case is Running (a
                 suspended tree gives out no new work) → Leased, a new LEASE_TOKEN, LEASE_UNTIL = the time of that
                 UPDATE + lease, ROW_VERSION + 1; ATTEMPT does not change. Only a row that still carries the token this
                 call wrote is answered. extend moves LEASE_UNTIL for the token of a lease that still runs
                 (LEASE_UNTIL >= now, else Job.LeaseLost), also with ROW_VERSION + 1 (a watchdog that read the old
                 lease then restarts).
lost race: two completions → the second finds Completed. Completion against JobTimeout → whichever commits first; the
           other finds the attempt closed. activate against fail → the pipeline's save meets the job's new ROW_VERSION
           and restarts.
```

### 5.8 Messages

```
deliver(messageId, name, target = caseId | (definitionKey, businessKey, scope = '*'), payload, person?):
  a message never correlates on a business key alone: the definition key is required with it
  attempt (5.1; requestKey = msg:<messageId>, so one business message is applied once whatever the door — IN-03):
    tree found (by the id of any of its cases, or by OPEN_SLOT), read under its guard:
        each open case reads the message of this name from its own pinned definition (a called child has its own
        declarations); no open case's definition declares it → Message.Unknown
        the payload is validated against a case's declaration before that case receives it; refused by every
        declaring case → Message.PayloadInvalid
        receivers = the declaring cases that stand at a step with a message transition of this name
            a Running receiver takes its first eligible transition (history MessageApplied), root first, then
            children in creation order; one with no eligible transition is no receiver
            a Suspended or Faulted receiver gets a parked row: PARKED_FOR = that case, EXPIRES_AT NULL (history
            MessageKept on that case)
        nobody took it and nothing was parked → whenNotAwaited — of the root's declaration, or of the first
            declaring case in creation order: keep (a kept row under the root, EXPIRES_AT = now + keepFor; history
            MessageKept on the root) | refuse (Message.NotAwaited)
        a data error while a receiver takes it (5.2b): nothing of the run is kept; RecordFault parks one row for
            every receiver, the Running ones included; the receiver whose run faulted becomes Faulted and is held;
            every other Running receiver is given its Continue timer (5.2a)
    no open tree: declaration = the message of this name in the live version of definitionKey (unknown definition →
        Definition.NotFound; unknown name → Message.Unknown); the payload is validated;
        the declaration has `starts` → start (5.3) with the business key, the mapped variables and the delivery's
        person as starter (HTTP: the caller, who must match access.start; Kafka: ActingUserId, 6.5); a start that
        finds the slot held by an open case is, for a delivery, a lost race: the attempt restarts and delivers to
        that tree
        else keep (a kept row by definition key, scope and business key) | refuse
rows (PENDING_MESSAGES)
    writing a row writes APPLIED_REQUESTS(msg:<id>): a redelivery is a Duplicate. A refusal writes nothing, so a
    refused message can be sent again with the same id.
    a kept row (PARKED_FOR = the all-zero id) belongs to its tree, or to a key while no tree exists. It is offered
    again without a request key: when a step with a matching message transition is entered (5.2 step 8), when a
    case starts for its key (5.3: the row moves under the new root), when the variables of a case are set
    (SetVariables: a condition may hold now), by a Continue (5.2a) and by the pending pass (OfferKept). An offer
    reads the row as a delivery does: a case takes it only when its own pinned definition declares the name and
    accepts the payload, so a called child that declares the same name with another payload never takes a message
    kept for the root. The run that applies it deletes it; an offer nobody takes leaves it; it expires at
    EXPIRES_AT.
    A kept row whose own offer faults (OfferKept) is replaced by parked rows, as a delivery's would be.
    a parked row belongs to one case and never expires. Only that case's Continue offers it: the case takes its
    first eligible message transition of that name and the row is deleted; with no eligible transition the row
    follows its declaration: keep → it becomes a kept row of the tree with EXPIRES_AT = now + keepFor (it is
    deleted instead when the tree already keeps that message); refuse → deleted, counted with the expired. A
    parked row is deleted with the leftovers of its case's step visit (5.2 step 7) and when its case closes.
    when a root closes (end or Cancel) every row under it is deleted.
pending pass   every Messages:PendingPassSeconds on every pod: each kept row that has not expired is offered through
               5.1 (OfferKept) to its tree. A row kept by key goes to the open tree whose OPEN_SLOT is its
               key|scope|businessKey: that attempt writes the root's id on the row whether or not a case takes it —
               the row belongs to that tree from then on. For a row already under its root nothing is written when
               nobody takes it. The trees that hold kept rows are taken a page a pass (Workers:TimerBatch), the
               longest kept first, and the next pass goes on with the next page: an offer a step entry could not
               make — a condition on `now` or on a setting that came to hold without a move — is made within one
               turn of the pages. Expired rows are deleted outside the pipeline, one statement per row:
               DELETE … WHERE ID = :id AND EXPIRES_AT <= :now (a metric counts them).
lost race: a move that enters the waiting step and a delivery are two attempts on one tree: the move sees the kept
           row, or the delivery sees the new step. A delivery that arrives while the start is still open is kept by
           key and found by the start or by the pending pass.
```

### 5.9 Publish

```
import(document, scope = '*'):   POST /definitions, body { document, scope? }. Checks in this order: the document
                    parses (400 Definition.Invalid); the key already has versions whose OWNER differs from the
                    document's owner → 409 Definition.OwnerMismatch; `key` does not start with `<owner>.` → 400
                    Definition.Invalid (WF001; a job type of another owner is refused at publish, by the same
                    rule). The hash of the document equals DOCUMENT_HASH of the live version of
                    that key and scope → 200 with that version, nothing created; so does the hash of its
                    newest version while that one is still a Draft (a pipeline that imports twice has one draft);
                    else a Draft with the next version number of (key, scope). A document that breaks a rule
                    of the validator is still kept as a Draft, with its findings in the answer.
publish(definitionId, expectedVersion):   `expectedVersion` is the query parameter of that name, the `rowVersion`
  the caller read; given and not the row's → 409 Concurrency.Conflict (the same for retire)
  must be Draft (else 409 Definition.NotDraft); report = Validate(document, catalog); errors → 400
  Definition.Invalid with the findings
  TX: the scope's live version → Retired, LIVE_SLOT = NULL, DefinitionRetired; this one → Published,
      LIVE_SLOT = key|scope, USES_STARTER; QUEUES rows upserted from the document; DefinitionPublished; the platform
      audit records who and when
  nothing is invalidated: compiled graphs are cached by definition id, for Published and Retired versions only —
  a published document never changes; a draft is compiled on each validate and never cached; the live pointer is
  never cached
  lost race: DbUpdateConcurrencyException on the retired row, or a unique violation on LIVE_SLOT → 409
             Definition.PublishConflict
retire(definitionId, expectedVersion):   must be Published (else 409 Definition.NotPublished) → Retired,
  LIVE_SLOT = NULL, DefinitionRetired. Running cases keep their pin; a start that then finds no live version at the
  scope or at `*` answers 404 Definition.NotFound.
```

Published and retired versions are immutable; `new-version` copies the document of the addressed version into
a draft with the next number of its key and scope; only a draft that was never published can be deleted.

### 5.10 Migrating running cases (OP-02)

```
plan(from, to, mapping { steps: {OLD: NEW}, variables: {rename, defaults} }):       -- writes nothing but the plan
  identity mapping for equal step codes, overridden by mapping.steps
  one item per ROOT case on `from`; its problems are those of the root and of every open branch child: no target
  step | target is an end | an open fork whose branches differ | a required variable missing without a default.
  Cases started by `call` run their own definition and are not touched.
  → the plan + its items = the dry-run report: ok → an item Pending; refused → an item Skipped with the reasons
    in DETAIL
execute(plan):
  POST /migrations/{id}/execute sets Planned → Running and EXECUTED_BY = the caller in one conditional update
  (0 rows → 409 Migration.AlreadyRunning). A pod claims the plan by lease (as 5.4), renews it per batch and releases
  it on shutdown; a pass on every pod (Workers:MigrationPassSeconds) continues Running plans whose lease expired.
  each tree in its own attempt through 5.1 (Migrate): re-check on the fresh tree. A tree with a Suspended or Faulted
  case → Skipped (the reason says which). The root and its open branch children move together or not at all: pin to
  `to`; apply the variable mapping; then per case
     same step code and kind: the case keeps its step visit, tasks, holders and timer rows with their DUE_AT;
        candidates are resolved again from the new version; a Transition timer whose transition no longer has a wait
        is Cancelled, and a timer transition new in `to` is armed from STEP_ENTERED_AT
     otherwise: leftovers (step 7), StepVisit + 1, entry effects, enter(target) and the work list, as Move
  history VersionChanged (vN → vM, step A → B) with ACTOR_ID = EXECUTED_BY, ACTED_AS Operator and the plan id;
  CaseVersionChanged. A tree that moved: the pipeline saves its item as Moved in the same SaveChanges (the
  item's STATUS is its concurrency token). A tree that did not: the runner writes Skipped(reason) or
  Failed(error — a data error in the run: nothing of it is kept) afterwards, WHERE STATUS = 'Pending'
never on publish; a case with problems stays on its version and is reported.
lost race: a person's action or a timer commits first → the attempt restarts clean and re-checks; a tree no longer
           on `from`, or now at a step with problems → Skipped. Two pods → the plan lease and the item's condition
           move each tree once.
```

### 5.11 Background workers (any number of pods, no leader)

| Worker | Period | Does |
|---|---|---|
| timers | `Workers:TimerPollSeconds` 5 s | 5.4, `Continue` timers included |
| job watchdog | `Jobs:WatchdogSeconds` 30 s | 5.7: offers due retries, returns expired leases |
| distribution pass | `Distribution:PassSeconds` 15 s | `Allocate`, queue by queue: for each push queue its `Ready` tasks of Running cases by `PRIORITY`, then `CREATED_AT`, at most `Distribution:BatchPerQueue` per round, each round continuing after the last task it tried in that queue (wrapping) — a task that cannot be given hides neither another queue nor the tasks behind it. A task of a push queue that its holder releases, or that an administrator takes back, goes at once to another free person of the queue and otherwise waits for the round again (`AWAITS_ALLOCATION` is set again); a task an escalation reassigns is offered to the people the escalation names and is not distributed. Lost race: the task was claimed → nothing; admission refused → it stays `Ready` (QD-10) |
| absence return | `Distribution:AbsenceSeconds` 60 s | `ReturnAbsent`: a `Reserved` task of a queue with a grace whose holder is away or inactive longer than it → after the guard, still `Reserved` by the same holder who is still gone → `Ready`, `CREATED_AT` untouched; the holder acted first → nothing (QD-07). A task without a queue is not returned: the deputy rule and the escalation chain cover it |
| pending messages | `Messages:PendingPassSeconds` 30 s | 5.8 |
| migration runner | on demand + `Workers:MigrationPassSeconds` 60 s | 5.10 |
| retention | daily, under `IJobLock` (`retention`) | closed trees older than `Retention:HistoryDays` from `CLOSED_AT` with their history; technical rows by their own age (AO-07) |

The retention round works in bounded passes until nothing is left or its time is spent: a pass looks at 200 trees,
deletes what hangs on them (history first) in statements of 500 rows and about 5000 rows in all, and deletes the cases
themselves only when nothing hangs on them any more; technical rows and resolved incidents go the oldest first, about
5000 of each kind in a pass, on the index of their time (`IX_APPLIED_REQUESTS_APPLIED`, `IX_INBOX_MESSAGES_HANDLED`,
`IX_OUTBOX_MESSAGES_PENDING`, `IX_INCIDENTS_RESOLVED`; the trees by `IX_CASES_CLOSED`). A pass that is cut leaves a
closed tree with a shorter record, and the next pass takes it up.

Timers and migration plans are claimed by lease. The job watchdog, the distribution pass, the absence return
and the pending pass claim nothing: every pod reads the same candidates and applies each through 5.1, where the
tree's guard lets one pod win and the other find nothing left to do. Tasks are served highest `PRIORITY` first,
then oldest `CREATED_AT`.

Every worker is a class with `Task<int> RunOnceAsync(CancellationToken)`; the hosted loop only calls it, wrapped
in `BackgroundRun`, and reports lag metrics. Before a worker applies a trigger to a case it starts a child
`Activity` whose parent is the case's stored `TRACE_PARENT`, so events raised by timers continue the case's
trace. On shutdown workers stop claiming, finish the item in hand and release their leases.

## 6. Service contract

### 6.1 HTTP API (`/api/workflow` at the gateway; every path below starts with `/v1`)

Every endpoint chains exactly one `.RequirePermission(...)`; every POST chains `.WithIdempotency()` (the
platform's optional `Idempotency-Key`: replay of the first answer, 409 while in flight, 422 for another body).
A key is repeated only to resend a request whose answer never arrived; after any received answer, 2xx or 4xx,
the next attempt carries a new key (the filter would otherwise replay a refusal that is no longer true).

A text longer than the place it is stored in never reaches the database, over HTTP or over Kafka. A value a caller
gives (a comment, a reason, a code, a display name) refuses the whole command with 400 `Workflow.Value.TooLong`,
which names the field, and over Kafka with `CommandRejected`: the command pipeline asks the model for the lengths
before it saves, and nothing of the command is kept. A text the service makes itself (a task title rendered from the
data of the case, the words of a failure on a job, a timer or an incident) is cut to fit, with a mark. A save that
does not pass the pipeline meets the same check in the DbContext and fails there, on any database
(`ValueTooLongException`).

The kept answer is a shortcut, not the guarantee: a pod can be lost after the save and before the answer is
kept, and an answer over 64 KB is never kept. So a request that carries a key and changes a case also writes a
receipt, `http:<SHA-256 of caller, method, path and key>` with the case id, into `APPLIED_REQUESTS` in the save
that applies it. A repeat that finds the receipt runs no command: it is answered 200 with the case (or the
task) as it stands, so a start opens no second case and an action is never applied to the step after its own.
A refusal writes no receipt. A request that saves more than once (a resume, then each case going on) writes the
receipt with its first save and is not a repeat of itself. Two deliveries of one key at the same moment: the
second loses on the primary key, saves nothing, and its repeat is answered from the receipt.
Commands on an existing definition, case or task carry `version` in the body (§ 4 Versions). Lists are
`CursorPage<T>`, page size ≤ 200.

| Area | Operations | Permission |
|---|---|---|
| Definitions | `GET /definitions` · `GET /definitions/{id}` (document) · `GET /definitions/{id}/diff/{otherId}` | `Workflow.Definitions.Read` |
| | `POST /definitions` (import: body `{ document, scope? }`, 5.9) · `PUT /definitions/{id}` (save draft) · `POST …/{id}/validate` · `POST …/{id}/new-version` · `DELETE …/{id}` | `Workflow.Definitions.Manage` |
| | `POST …/{id}/publish` · `POST …/{id}/retire` | `Workflow.Definitions.Publish` |
| Cases | `POST /cases` (start) | `Workflow.Cases.Start` |
| | `GET /cases` · `GET /cases/{id}` (step, data, tasks, timers, incidents, **every action with a reason for each one withheld**) · `GET /cases/{id}/history?after=&take=` (a page: 200 lines when not said, 1000 at most, after the line whose `seq` is `after`) | `Workflow.Cases.Read` |
| | `POST /cases/{id}/actions/{code}` (case actions only; the body names `stepVisit` as `GET /cases/{id}` answered it: 400 `Action.StepVisitRequired` without it, 409 `Action.StepMoved` when the case has left that visit) | `Workflow.Cases.Act` |
| Case control | `POST /cases/{id}/cancel` · `/suspend` · `/resume` · `/move` · `/variables` | `Workflow.Cases.Operate` |
| Tasks | `GET /tasks?view=mine|available|queue|administer&queue=<queue id>&status=` · `GET /tasks/{id}` (form, actions, due, version, case id, business key, case title) · `POST /tasks/{id}/claim` · `/release` · `/delegate` · `/complete` · `GET /queues` (id, definition key, scope, code, name, counts — the caller's) · `PUT /directory/me/availability` | `Workflow.Tasks.Work` |
| Task administration | `POST /tasks/{id}/reassign` | `Workflow.Tasks.Administer` |
| Messages | `POST /messages` | `Workflow.Messages.Send` |
| Jobs | `POST /jobs/activate` · `POST /jobs/{id}/complete` · `/fail` · `/extend` | `Workflow.Jobs.Work` |
| Directory | `PUT /directory/{source}/people/{subject}` · `PUT /directory/people/{subject}/availability` · `GET /directory/people/{subject}` | `Workflow.Directory.Manage` |
| Calendars, settings | `PUT /calendars/{owner}/{code}` · `GET /calendars` · `PUT /settings/{owner}/{key}?scope=` (default `*`) · `GET /settings` — `owner` is a client code or `*` | `Workflow.Settings.Manage` |
| Operations | `GET /incidents` · `GET /migrations/{id}` · `GET /operations/status` (timer lag, outbox lag, job backlog, open incidents) | `Workflow.Operations.Read` |
| | `POST /incidents/{id}/resolve` · `POST /migrations` (plan + dry run) · `POST /migrations/{id}/execute` | `Workflow.Operations.Manage` |

Sixteen permission codes, each declared with English and Arabic name and description in
`WorkflowPermissions.Declare`: the fifteen above and `Workflow.Cases.ReadAll`, an authority code tested inside
the read rule (no endpoint requires it). An administrator of tasks holds `Workflow.Tasks.Work` and
`Workflow.Tasks.Administer`.

Two layers, both checked on the server for every call: the endpoint permission bounds what a caller may ever
ask; the definition's rules decide each case, task and action (§ 8). Case control, incidents, migrations,
`POST /messages` and the job endpoints have no second layer: the permission is the whole rule and history
records `ACTED_AS` Operator (one exception: a delivery that starts a case makes the caller its starter, who
must match `access.start`). What a caller may read (HT-13): a task
they hold, are a candidate of or completed; a case they started or have such a task in (anywhere in its
tree); every case of a definition whose `access.read` or `access.administer` they match at the case's scope;
everything with `Workflow.Cases.ReadAll`. Anything else answers 404 — lists apply the same rule in the query.
It is one set of grants (`CaseEngine.MayRead`) for a case, its history, its tasks and the case list: what the list
shows is what opens. A candidate has the grant while the task is open; once it is closed, only who completed it
keeps the case. Because the list asks `access.read` and `access.administer` of no one case, those two rules name
people by id, by group, by permission, as `starter` or as `managerOf: starter` only: a user or a manager named
through `$` there is refused at publish (WF011).

Errors are the platform's RFC 7807 problems with `codes[]`. The service's codes are constants of one class,
`Workflow.Domain/WorkflowErrors`; on the wire each is `Workflow.<Area>.<Name>`. The two platform codes are
BB.Domain's (`Concurrency.ConflictCode` = `Concurrency.Conflict`, `Concurrency.VersionRequiredCode` =
`Concurrency.VersionRequired`): they carry no prefix and are not in `WorkflowErrors`.

| Status | When | Codes (stable) |
|---|---|---|
| 400 | malformed, inputs invalid, comment or reason missing | `Action.InputsInvalid`, `Action.StepVisitRequired`, `Case.VariablesInvalid`, `Case.BusinessKeyRequired`, `Definition.Invalid`, `Message.PayloadInvalid`, `Message.Unknown`, `Job.ResultInvalid`, `Concurrency.VersionRequired` (platform) |
| 403 | a rule of the definition refuses this person | `Action.NotPermitted`, `Task.NotCandidate`, `Task.NotHolder`, `Case.StartNotPermitted` |
| 404 | unknown or not readable by this caller | `Case.NotFound`, `Task.NotFound`, `Definition.NotFound`, `Job.NotFound`, `Incident.NotFound`, `Migration.NotFound`, `Person.NotFound`, `Calendar.NotFound`, `Queue.NotFound` |
| 409 | conflict with the current state | `Concurrency.Conflict` (platform), `Action.StepMoved`, `Action.NotOffered`, `Action.ConditionFalse`, `Action.DataError`, `Action.TaskRequired`, `Case.Closed`, `Case.Suspended`, `Case.NotSuspended`, `Case.Faulted`, `Case.NotRoot`, `Case.StarterRequired`, `Task.ClaimedByOther`, `Task.CapacityReached`, `Task.OneVoteEach`, `Task.Closed`, `Definition.NotDraft`, `Definition.NotPublished`, `Definition.PublishConflict`, `Definition.OwnerMismatch`, `Job.LeaseLost`, `Job.StaleAttempt`, `Message.NotAwaited`, `Incident.StillFailing`, `Migration.AlreadyRunning` |
| — | Kafka only, answered by `CommandRejected` | `Client.Unknown`, `Client.NotOwner` |

`Action.DataError` is the one code of every data error (5.2b); the cause (`IncidentCause`) and the incident id
are in the problem's detail and on the incident. Every answer that is not a refusal is 200 (a new case 201),
whatever its `Receipt.Kind` (5.1).

The 403 row is produced by Workflow.Api alone: BB.Domain has no forbidden error type, so Application returns
those four codes as `Error.Conflict(code, …)` and `Workflow.Api/Problems/WorkflowProblems.ToWorkflowProblem(this Result)`
answers 403 in the platform's problem shape when the first error's code is in `WorkflowErrors.Forbidden`, and
calls `ToProblem()` for everything else. Every endpoint of this service maps failures with
`ToWorkflowProblem()`. A 403 without `codes` is the permission middleware's. BB.Domain and BB.Web are not changed.

The OpenAPI document is served at `/openapi/v1.json` and checked in under
`backend/Platform/Workflow/docs/contract/openapi.v1.json`; a test fails when the served document and the file
differ. The definition format is published beside it as `docs/contract/definition.schema.v1.json` (the JSON
Schema of §§ 3.1–3.4), and a test fails when the parser reads a property the schema does not declare.

### 6.2 Events out (Kafka, through the platform outbox, in the change's transaction)

Message key = the **root** case id for every case, task and job event (definition events: the definition key),
so a whole case tree keeps its order inside each topic. Headers per platform: `message-id`, `event-type`,
`traceparent`. Every case, task and job event carries `CaseId, RootCaseId, ParentCaseId?, BranchCode?,
DefinitionKey, DefinitionVersion, BusinessKey?, CommandKey, CaseSeq, OccurredAtUtc`.

- `CaseSeq` is gap-free per case **and topic**: the case row keeps `EVENT_SEQ`, `TASK_EVENT_SEQ` and
  `JOB_EVENT_SEQ`, and an event takes the next value of its own topic's counter (SP-06). A reader of one topic
  can therefore see a missing event. `CaseSeqGuard.Check(mark, caseSeq)` in the client package is a pure
  function: `Apply` (the number is the mark + 1), `Drop` (at or below the mark), `Gap` (further ahead: applied
  and reported — it never waits). The client system keeps the mark per case and topic on its own record and
  writes it in its consumer's single save. A record whose business key is used again follows one case at a
  time: `CaseSeqGuard.Follows` says when a `CaseStarted` makes its case the one followed, and
  `Check(followedCaseId, mark, caseId, caseSeq)` drops the events of any other case.
- `CommandKey` is what a client system uses as the Kafka key of its next command for this case tree (6.3):
  `WorkflowKeys.Case(definitionKey, businessKey)` of the **root**, on child events too; for a root started
  without a business key, `WorkflowKeys.Case(definitionKey, <the root case id, "D" format>)`. Never null or empty.
- Events are thin: ids and what changed. `JobCreated.InputJson` and `CaseSignalRaised.PayloadJson` are the only
  data; they hold what the definition names and never a `sensitive` variable (WF013).

| Topic | Events |
|---|---|
| `workflow.cases.v1` | root cases: `CaseStarted`, `CaseCompleted` (`Outcome`), `CaseCancelled` · child cases: `ChildCaseStarted`, `ChildCaseCompleted`, `ChildCaseCancelled` · every case: `CaseStepChanged`, `CaseSuspended`, `CaseResumed`, `CaseVersionChanged`, `CaseIncidentRaised`, `CaseIncidentResolved`, `CaseSignalRaised` · `CommandRejected` |
| `workflow.tasks.v1` | `TaskCreated`, `TaskAssigned` (holder set: claim, allocation, direct, delegation, reassignment), `TaskReleased` (holder cleared), `TaskCompleted`, `TaskCancelled`, `TaskOverdue`, `TaskEscalated`, `TaskNotificationRequested` |
| `workflow.jobs.v1` | `JobCreated` (`JobId`, `JobType`, `Attempt`, `InputJson`, `DeadlineUtc`), `JobCancelled` |
| `workflow.definitions.v1` | `DefinitionPublished`, `DefinitionRetired` |

Fields beside the common ones:

| Event | Fields |
|---|---|
| `CaseStarted`, `ChildCaseStarted` | `Scope`, `Step`, `StartedBy?`, `Client?` |
| `CaseCompleted`, `ChildCaseCompleted` | `Outcome` |
| `CaseCancelled`, `ChildCaseCancelled` | `Reason` |
| `CaseStepChanged` | `FromStep`, `ToStep`, `Transition?`, `Trigger` (a `TriggerKind` name of 5.1: `Act`, `TimerFired`, `Move`, …) |
| `CaseSuspended` · `CaseResumed` | `Reason` · none |
| `CaseVersionChanged` | `FromVersion`, `ToVersion`, `PlanId` |
| `CaseIncidentRaised` · `CaseIncidentResolved` | `IncidentId`, `Kind`, `Cause?` · `IncidentId`, `Resolution` |
| `CaseSignalRaised` | `Type`, `PayloadJson` |
| `TaskCreated` | `TaskId`, `Step`, `QueueCode?`, `DueAtUtc?` |
| `TaskAssigned` · `TaskReleased` | `TaskId`, `Assignee`, `OnBehalfOf?`, `Cause` · `TaskId`, `PreviousAssignee`, `Cause` |
| `TaskCompleted` · `TaskCancelled` | `TaskId`, `Outcome`, `CompletedBy`, `OnBehalfOf?` · `TaskId` |
| `TaskOverdue` · `TaskEscalated` | `TaskId`, `DueAtUtc` · `TaskId`, `Entry` (index), `Action` |
| `TaskNotificationRequested` | `TaskId?`, `Template`, `Recipients: NotificationRecipient[] { Subject }` |
| `JobCreated` · `JobCancelled` | `JobId`, `JobType`, `Attempt`, `InputJson`, `DeadlineUtc` · `JobId` |
| `DefinitionPublished`, `DefinitionRetired` | no case fields: `DefinitionId`, `DefinitionKey`, `Scope`, `Version`, `OccurredAtUtc` |

A branch or a called process never emits `CaseStarted` / `CaseCompleted` / `CaseCancelled`: a client system
that sets its record's status from `CaseCompleted.Outcome` cannot be fooled by a branch end. `CommandRejected`
(`CommandId`, `CommandType`, `CommandKey`, `Client`, `Codes[]`, `OccurredAtUtc`) is keyed by `CommandKey`; it
belongs to no case and carries no `CaseSeq`. It is not a `CaseFact` and never passes `FactPublisher`: the
commands consumer enqueues it (6.3).

Platform contract rules. (1) **Facts to events.** The engine returns `CaseFact` records
(`Workflow.Domain/Engine/Facts`: one sealed record per case, task and job event of this section, named
`<Event>Fact`, each already holding its `CaseSeq`). `Workflow.Application/Events/FactPublisher` is the only
mapper: one switch arm per fact builds the contract record of the same name and calls
`IOutbox.Enqueue<ThatRecord>(topic, <root case id, "D" format>, record)` with the record's own static type —
never through `object` or a base type, because the outbox writes `typeof(TEvent).Name` as the event type. An
unmapped fact throws. The two definition events are enqueued by the publish and retire use cases, keyed by the
definition key. (2) **Record rules.** Free-form data crosses
Kafka as a JSON **string** property: `StartCase.VariablesJson`, `UpdateCaseVariables.VariablesJson`,
`DeliverMessage.PayloadJson`, `CompleteJob.ResultJson`, `JobCreated.InputJson`, `CaseSignalRaised.PayloadJson`.
Lists are arrays of contract records. No contract record has a property of type Dictionary, JsonElement,
JsonNode, JsonObject or object. (3) **Samples.** Every event and every command has a baseline sample where the
solution's event contract tests look for it, and `Workflow.Contracts` is in
`EventContractTests.ContractAssemblies`; changes are additive only (docs/EVENT-COMPATIBILITY.md). The catalogue
with its JSON shapes is published as `backend/Platform/Workflow/docs/contract/asyncapi.yaml`.

### 6.3 Commands in (Kafka `workflow.commands.v1`, one key per case tree)

A client system enqueues a command through **its own outbox**, in the transaction of its business change, so
a case is never started for a change that rolled back and never missed for one that committed.

| Command | Fields (every command also carries `CommandId`, `Client` and `CommandKey`) |
|---|---|
| `StartCase` | `DefinitionKey`, `BusinessKey`, `Scope?`, `Version?`, `VariablesJson`, `ActingUserId?` |
| `DeliverMessage` | `MessageId`, `Name`, `CaseId?` or `DefinitionKey` + `BusinessKey` + `Scope?`, `PayloadJson`, `ActingUserId?` |
| `CompleteJob` | `JobId`, `Attempt`, `ResultJson` |
| `FailJob` | `JobId`, `Attempt`, `ErrorCode`, `Message?`, `Retry` |
| `CancelCase` | `CaseId?` or `DefinitionKey` + `BusinessKey` + `Scope?`, `Reason`, `ActingUserId?` |
| `UpdateCaseVariables` | `CaseId?` or `DefinitionKey` + `BusinessKey` + `Scope?`, `VariablesJson`, `ActingUserId?` |
| `UpsertPerson` | `Subject`, `DisplayName?`, `Groups: PersonGroup[] { Code, Scope }`, `Managers: PersonManager[] { Relation, Subject }` |
| `SetAvailability` | `Subject`, `Active?`, `AwayFrom?`, `AwayUntil?`, `Deputy?` — **not built**: the directory holds no availability yet, so the command is in neither `Workflow.Contracts`, the client package nor `asyncapi.json`. A command is published only when the consumer applies it (`CommandCatalogTests`). |

**Key.** `CommandKey` is the string a command is keyed with on Kafka: the `WorkflowCommands` factory sets it and
the sender passes it to `IOutbox.Enqueue` unchanged. `StartCase`, and every command that names a case by
(definition key, business key): `WorkflowKeys.Case(definitionKey, businessKey)` = `{definitionKey}|{businessKey}`
— a pure function in `Workflow.Contracts`; a business key is required over Kafka and is at most 128 characters,
so the key fits the outbox's 200. A command that names a case or a job by id: the `CommandKey` of the events
that told the client about it (one string for the whole tree). Directory commands: the subject. One key per
tree is the only ordering Kafka gives: a `CompleteJob` can then never pass the `UpdateCaseVariables` sent
before it. The consumer's handler is not given the Kafka key, which is why the command carries it:
`CommandRejected.CommandKey` echoes it.

**Consumption.** `CommandId` is a GUID set once when the command is created (`WorkflowCommands.*` factories in
`Workflow.Contracts`), so it survives redelivery. `WorkflowCommandsConsumer : KafkaInboxConsumer<WorkflowDbContext>`
(Workflow.Infrastructure/Messaging) decodes the record, checks the client (6.5) and calls the pipeline (5.1) with
`requestKey = cmd:<Client>:<CommandId>` (`msg:<MessageId>` for `DeliverMessage`). A command without a `CommandId`
is refused (`Workflow.Client.CommandIdRequired`).

- *Applied* (also deferred, kept, duplicate, no change). The pipeline works in its own scope and commits itself:
  whenever it saved something for the command, the `APPLIED_REQUESTS` row is in that transaction, which is the
  guarantee (IN-03). The base class then saves only its own `INBOX_MESSAGES` row — a fast skip for the usual
  redelivery; a crash between the two commits redelivers the command and `APPLIED_REQUESTS` makes it a
  Duplicate. A command that changed nothing left no row and is simply judged again.
- *Refused.* The pipeline wrote nothing for the command (a recorded data error saves its incident and no request
  key, 5.2b). The consumer builds `CommandRejected` from the command and the returned
  codes and enqueues it with the `IOutbox` of the message's own scope; the base class's single save commits it
  with the `INBOX_MESSAGES` row, so a redelivered refusal is answered once. The same for an unknown client, a
  client that does not own what it names, and a refused `UpsertPerson` or `SetAvailability`. A refusal is never
  retried, and a refused message may be sent again with the same `MessageId` under a new `CommandId`.
- *Unreadable data.* The platform's consumer skips, as poison, any message whose handler lets a `JsonException`
  out. After the record itself is decoded, no `JsonException` leaves `HandleAsync`: a `VariablesJson`,
  `PayloadJson` or `ResultJson` that is not a JSON object is a refusal (`Case.VariablesInvalid`,
  `Message.PayloadInvalid`, `Job.ResultInvalid`); any other `JsonException` is rethrown as
  `InvalidOperationException`.
- *Technical failure.* The consumer throws only for a failure that outlasts the pipeline's attempts; the platform
  then redelivers and, after `Kafka:ConsumerMaxAttempts`, copies the command to `workflow.commands.v1.dlq` (an
  alert; replay is manual).

`UpsertPerson` and `SetAvailability` do not use the pipeline: they change tracked rows on the consumer's context
and leave the single save to the base class.

### 6.4 Jobs — work a client system performs

Kafka-native by default: the client system consumes `JobCreated` for its job types with its inbox consumer and
answers with `CompleteJob` / `FailJob`, echoing `JobId` and `Attempt`. Delivery is at least once, completion
is idempotent by job id, a failure or a timeout retries with backoff, zero retries left opens an incident and
the case waits. A `FailJob` for an attempt that is no longer the current one is refused (`Job.StaleAttempt`)
and costs no retry. The pull contract (`/jobs/activate` with a lease, `complete`, `fail`, `extend`) serves workers
that prefer HTTP; both paths share one job row and one state machine (5.7).

A handler run by `WorkflowJobDispatcher` executes inside the client system's consume loop: it is one short
database transaction, every other partition that pod owns waits while it runs, and it makes no slow outbound
call. Longer work: the handler only records the job in the client's own table; its worker does the work and
enqueues `CompleteJob` / `FailJob` later through its outbox. The dispatcher never catches a handler's
exception — the delivery is retried, then dead-lettered, and the engine's `JobTimeout` offers the job again;
it enqueues `FailJob` only for a failure the handler returns. `Jobs:DefaultTimeout` is how long the engine
waits for a completion, not a budget for a dispatcher-run handler.

### 6.5 Identity and authority

The engine sees a **principal**: `Subject`, `Kind` (User / Service / System), `Client`, the groups the
directory holds for the subject, and a permission test. `IPrincipalProvider` (Application port, HTTP callers
only) is implemented in `Workflow.Api/Security/HttpPrincipalProvider` from `ICurrentUser`,
`IPermissionChecker` and the directory. A header or body field naming a user is never trusted on HTTP. The
commands consumer builds `Principal.Service(client, actingUserId?)`; workers act as `Principal.System`. A
permission test on a Service or System principal is false; a Service principal passes `access.start` by
ownership and is refused by every manual transition.

**The Kafka door.** A command is applied only if its `Client` is registered under
`Workflow:Clients:<code>` and owns what it names: `StartCase`, `CancelCase`, `UpdateCaseVariables`,
`DeliverMessage` — the definition's `owner` equals the client or `access.clients` lists it; `CompleteJob`,
`FailJob` — the same for the job's definition; `UpsertPerson` — it writes only rows whose `SOURCE` is the
client and needs `MayWriteDirectory`; `SetAvailability` — only the client named in
`Workflow:Directory:PersonSource`. Anything else → `CommandRejected` (`Client.Unknown`, `Client.NotOwner`).
`ActingUserId` is honoured only from a client with `MayActForPeople` (from any other client it is ignored);
history stores the client and the person. A command that names a case by id is judged on the definition of
that case's root.

**The starter** of a case is a person or nobody, never a service: over HTTP the caller (`POST /cases`, and
`POST /messages` when the delivery starts a case); over Kafka the command's `ActingUserId` (`StartCase`,
`DeliverMessage`). `STARTED_BY` holds that person or NULL, `STARTED_BY_CLIENT` the client; a child's
`STARTED_BY` is its root's. The compiled graph records whether the definition uses the starter
(`starter: true`, `managerOf: starter`, `notStarter`, assignment `starter`); a start without a person for such
a definition is refused with `Case.StarterRequired`, and a `call` into such a definition from a tree that has
no starter is the data error `StarterMissing` (5.5).

**The directory** is written per source. `UpsertPerson` replaces exactly that subject's group and manager rows
whose `SOURCE` is the sender; rows of other sources are untouched, and the person row is created when missing
(`ACTIVE` = true).
`ACTIVE`, the away period and the deputy are facts about the person, not about a source: they are written by
an administrator (`Workflow.Directory.Manage`), by the person for themself (`PUT /directory/me/availability`),
or by the one client named in `Workflow:Directory:PersonSource`.

### 6.6 Versioning

Paths carry `/v1`; within it changes are additive. Event topics carry `.v1`; a breaking change is a new topic
beside the old. The definition format has `schemaVersion`; the engine imports every supported version and
exports the current one. The checked-in OpenAPI file, the definition schema and the event samples make an
unannounced change fail CI.

### 6.7 Packaging, configuration, scaling

Same image, three roles: API + workers (default), API only (`Workflow:Workers:Enabled=false`), and `--migrate`
(Helm pre-install/pre-upgrade Job; Development migrates on start). The job runs while the pods of the version
before still serve, and Oracle commits around every DDL statement, so a migration that copies data is written
for both: each step reads what is there and can be run again after a run that was cut, and a column being
replaced loses its name before its values are copied, so a pod that still writes it is refused for that while
and never overwritten (`LongTexts`, the NVARCHAR2 → NCLOB conversion; a test holds its order). For such a
migration stop the pods first (replicas 0): nothing is lost if they run, but their callers are refused until
the copy ends. Non-root image, at least two replicas,
`/health` (alive) and the platform readiness check plus a `schema` check tagged `ready` (not ready while a
migration is pending). Nodes are stateless; background work is claimed per row with leases in Oracle or
guarded by the tree's version (5.11; Workflow may not reference Redis: CachingRulesTests), so any number of
pods run without a leader.

Configuration (`Workflow:` section, every key with a default):
`Engine:MaxAutomaticSteps` 64 · `Engine:MaxTreeDepth` 8 · `Engine:CommandRetries` 3 (retries after the first
attempt) · `Engine:RootLockWaitSeconds` 10 · `Engine:MaxDataBytes` 262144 ·
`Engine:MaxEventDataBytes` 786432 · `Engine:MaxDefinitionBytes` 1048576 · `Workers:Enabled` true ·
`Workers:TimerPollSeconds` 5 · `Workers:TimerBatch` 50 · `Workers:LeaseSeconds` 60 · `Workers:MaxTimerAttempts` 5 ·
`Workers:TimerBackoffSeconds` 30 · `Workers:TimerMaxBackoffSeconds` 900 · `Workers:RoundBudgetSeconds` 30 ·
`Workers:MigrationPassSeconds` 60 · `Jobs:DefaultLeaseSeconds` 300 · `Jobs:DefaultRetries` 3 ·
`Jobs:DefaultBackoff` PT1M · `Jobs:DefaultTimeout` PT30M · `Jobs:WatchdogSeconds` 30 · `Jobs:MaxBackoff` PT1H ·
`Distribution:PassSeconds` 15 · `Distribution:BatchPerQueue` 20 · `Distribution:AbsenceSeconds` 60 ·
`Messages:KeepFor` P7D · `Messages:PendingPassSeconds` 30 · `Definitions:ChainWarningSteps` 8 ·
`Definitions:ChainAnalysisBudget` 20000 · `Realtime:MaxRecipients` 25 · `Retention:HistoryDays` 3650 ·
`Retention:MessagingDays` 14 · `Retention:IncidentDays` 90 · `Calendars:Default:TimeZone` UTC ·
`Calendars:Default:Week` (every day 00:00–24:00) · `Clients:<code>:MayActForPeople` false ·
`Clients:<code>:MayWriteDirectory` false · `Directory:PersonSource` (none).
Client registrations (`Clients:*`, `Directory:PersonSource`) are deployment values: no `appsettings*.json`
under `src/` names a client. Kafka deletes whole segments, so a command lives up to the topic's retention plus
one segment span: that sum (7 + 7 days as deployed) is at most `Retention:MessagingDays`, which is never set
below it — a purged `APPLIED_REQUESTS` row then never meets its command again.

Metrics on `Company.Workflow`: cases started / completed / cancelled by definition · trigger duration ·
pipeline retries · timer lag · job backlog and age by type · task wait by queue · open incidents · tasks overdue
· allocations by queue · kept and expired messages · runs of each background round by outcome (completed, partial, deferred, failed).
The gauges are fed by a sample of the backlog every pod reads each 30 s (`BacklogSampler`); the age of that sample is a
measure too, and `GET /v1/operations/backlog` answers the same view at the moment of the call (`docs/METRICS.md`). Traces: `traceparent` is accepted on every call and stored
on the case (`TRACE_PARENT`) and its history. The platform outbox stamps each row with the current activity:
the caller's trace for HTTP commands, the producer's for Kafka commands, and — because workers open a child
activity of the case's stored trace (5.11) — the case's trace for what timers raise.

### 6.8 Where the platform's conventions replace the method's wording

| Method says | Platform does (frozen, test-enforced) | Here |
|---|---|---|
| `If-Match` revision, 412 when stale | `version` in the body, 409 `Concurrency.Conflict` | platform |
| `Idempotency-Key` required, 400 without | header optional on POST, replay / 409 / 422 | platform; a start is also idempotent by business key, Kafka commands by `CommandId`, messages by `MessageId` |
| CloudEvents envelope | JSON record + `message-id` / `event-type` / `traceparent` headers | platform; `CaseSeq`, ids and `CommandKey` in every payload |
| 422 for a refused rule | only 400 / 404 / 409 | platform, plus 403 for a refusal by a definition's rule (6.1) |
| tenant on every row | single organisation | none (A1); the `owner` prefix of definition keys and job types and the `SOURCE` of directory rows separate client systems; `scope` separates inside one |
| no shared code with hosts | every service uses the `BB.*` chassis | the chassis and the platform client packages `Platform.Authorization.Client`, `Platform.Notification.Client`, `Platform.Audit.Client`; no project of a business service and no other service's Domain, Application, Infrastructure or Api |
| normalised definition tables | — | one immutable JSON document per version plus header columns: atomic save, trivial export / diff / pin |
| pull jobs always | services talk through Kafka, no machine identity | Kafka jobs by default, pull API offered |
| OIDC issuers and API keys by configuration | one platform issuer, user tokens | platform authentication behind the `IPrincipalProvider` port; clients registered in configuration |
| a client table managed through the API | deploy-time registration (Kafka ACL files) | `Workflow:Clients` in configuration, beside the client's Kafka ACL |

## 7. The first client's integration (recipe for any client system)

A client system's Application layer references `Workflow.Contracts` only (records, `WorkflowTopics`,
`WorkflowKeys`, the `WorkflowCommands` factories — it enqueues with `IOutbox` from BB.Application). Its
Infrastructure and Api reference `Platform.Workflow.Client`. Its architecture tests list `Workflow.` among the
other services, so nothing else of Workflow can be referenced.

| Step | What the client system does | Worked when |
|---|---|---|
| 0 Deploy | Nothing: the engine is a platform service | — |
| 1 Register | The platform administrator adds `Workflow:Clients:<code>` (= the `owner` of its definitions; `MayActForPeople` when its commands name the acting person, `MayWriteDirectory` when it pushes people) and the client's Kafka ACLs: Write and Describe on `workflow.commands.v1`, Read and Describe on each Workflow topic it consumes, Write and Describe on that topic's `.dlq` (created with the first consumer of the topic) | its `StartCase` is answered by `CaseStarted`; an unregistered client's by `CommandRejected` |
| 2 Identity | Declares the permissions its definitions use (it already declares them for its own endpoints) | — |
| 3 People | Pushes the groups and managers its processes need with `UpsertPerson`, under its own source | a task of its process lists the right candidates |
| 4 Definition | Ships its definition document; its pipeline imports and publishes it through the API (an unchanged document creates no version) | `GET /definitions` shows the live version |
| 5 Start | In its command handler (Application): `var start = WorkflowCommands.StartCase(client, key, order.Id, variablesJson, actingUserId); outbox.Enqueue(WorkflowTopics.Commands, start.CommandKey, start);` → same `SaveChanges` as the order | a redelivered `StartCase` yields one `CaseStarted` |
| 6 Tasks | Its screens list `GET /api/workflow/v1/tasks?view=mine`, render each task's form and offered actions, and post `complete` with the task's `version` | actions shown = actions accepted |
| 7 Jobs | Implements `IWorkflowJobHandler` for its job type in its Infrastructure (it calls an Application use case); its `KafkaInboxConsumer` on `workflow.jobs.v1` hands each `JobCreated` to `WorkflowJobDispatcher` | a handler killed mid-job is redelivered and the work is done once |
| 8 Events | Its inbox consumer on `workflow.cases.v1` updates its record from `CaseCompleted.Outcome` (root cases only by construction), through `CaseSeqGuard.Check` with the mark it keeps on that record; it also reacts to `CommandRejected` for its `CommandId`s (the record shows the refusal) | replaying the topic changes nothing; a refused command is visible on the record |
| 9 Conformance | Runs `Workflow.Conformance` against the deployment (its Kafka suites need the client `conformance` registered there) | the kit is green |
| 10 Operate | Owns the incidents of its definitions and job types, watches timer lag, the backlog of its job types and the outbox lag, and plans versions and migrations with the process owner | every open incident has an owner |

`Platform.Workflow.Client` holds: `IWorkflowCommands` / `OutboxWorkflowCommands` (a typed wrapper over
`IOutbox` for callers outside the Application layer), `IWorkflowJobHandler` with `WorkflowJob` and
`WorkflowJobResult`, `WorkflowJobDispatcher`, `WorkflowEventReader` (typed decode of the four topics, with
`new JsonSerializerOptions(JsonSerializerDefaults.Web)` — the platform's wire options), `CaseSeqGuard`, and
`AddWorkflowClient(clientCode)`. It references `Workflow.Contracts` and `BB.Application` only — no EF Core, no
Kafka client, no engine code (a test of the service enforces it). The full guide is
`backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`.

## 8. Human work

**Task lifecycle** — `Ready` (nobody holds it) → `Reserved` (claimed, allocated, assigned or delegated) →
`Completed`; `Cancelled` when the step is left or the case closes; `Suspended` while the case is suspended.
Release and absence return bring `Reserved` → `Ready`.

**Who may act** — one function, used by the engine and by every list; the first line that fails gives the code:

```
mayAct(p, task, t)      p = the principal, t = a task action of the task's step
 1 standing    p is the holder, or the available deputy of a holder who is away (recorded ON_BEHALF_OF);
               or the task is Ready and not holderOnly, and p is a candidate or the available deputy of an away
               candidate (a holderOnly task is claimed first);
               or p is an administrator: holds Workflow.Tasks.Administer and matches access.administer when the
               definition declares one (history ACTED_AS Administrator)
               → else Task.NotHolder when p is a candidate (the task is held by another, or is holderOnly),
                 Task.NotCandidate otherwise
 2 narrowing   t.rights.allow is absent, or p matches it (administrators included)  → else Action.NotPermitted
 3 separation  not (rights.notStarter and p is the root case's starter); p is neither the performer nor the
               on-behalf-of of an action in a step of rights.notActorOf, anywhere in the tree (STEP_ACTORS).
               Nobody is exempt: administrator, deputy, delegate                    → else Action.NotPermitted
 4 condition   t.condition holds on the stored data                                 → else Action.ConditionFalse
mayActOnCase(p, case, t) t = a case action of the case's current step: p matches t.rights.allow (required), then
               lines 3 and 4.
offered actions = every manual transition of the step with the result of the function (SA-02): the same code
               decides what is shown and what is accepted.
```

| Operation | Candidate | Holder | Administrator | Case reader |
|---|---|---|---|---|
| see the task | yes | yes | yes | no (sees the case) |
| claim | yes, if `Ready`, under capacity and not an excluded owner | — | yes | no |
| act (complete with a task action) | only while the task is `Ready` and not `holderOnly` | yes | yes, recorded | no |
| release | — | yes | yes | no |
| delegate to another person | — | yes | yes | no |
| reassign (reason required) | no | no | yes | no |
| take a case action | whoever matches the transition's `rights.allow` | | | |

Delegation transfers the task and records the delegator. Substitution: while a person is away with a deputy,
the deputy stands in (line 1) and actions record `ON_BEHALF_OF`. An **excluded owner** is a person to whom
line 3 refuses every task action of the step (the starter under `notStarter`, an earlier actor under
`notActorOf`; a person it refuses only some of them stays a candidate and is allocated): allocation removes
them before the strategy runs; `claim` by them, and `delegate` or
`reassign` to them, answer `Task.NotCandidate`; lists show the task to them as not claimable, with the reason.
A task is also never handed to a person the step has no task action for: `delegate` and `reassign` to a person
whom line 2 or line 3 refuses every task action of the step answer `Task.NotCandidate` and the holder keeps the
task; an escalation entry that reassigns leaves such a person out, and with nobody left the entry is skipped. The
person is judged by the groups the directory holds; a `rights.allow` that names a `permission` is not judged for
another person, because what they are permitted in the caller's systems is not known to the service.

**Assignment** — decided once, when the task is created (omitted: `distribute` when the step's queue is a push
queue, else `offer`); each mode names at most one person P:
`offer` — nobody; candidates see it and claim it · `distribute` — the queue's strategy allocates it (5.6) ·
`direct` — the one person the `actors` rule yields · `starter` — the root case's starter · `retain` — with
`retainFrom`: the last person who took a manual action in that step, anywhere in the tree; without it: the last
person who took a manual action in the tree, whatever route, wait or job steps lie between. P exists, is in the
directory and active → P holds the task (`Reserved`) and is written as a User candidate; a task with a queue
goes to P only through that queue's admission (5.6). P away with an available deputy → the deputy holds it,
`ON_BEHALF_OF` P. No P (`direct` yields several or none, a first visit, a service started the case, P unknown
or inactive, P an excluded owner, admission refused) → the task is created as `distribute` when it has a push
queue, else as `offer`, and the reason is written on the history line. Between `offer` and `distribute` the
queue's row decides, not the pinned step (3.1). A task of a `multi`
step is `Reserved` for its participant. `fallback` is used when the task would have no candidate row and no
holder; nobody there either → incident `NobodyResolved`.

**Queues, distribution, capacity, absence** — 5.6 and 5.11. One availability rule: in the directory, active,
not away now, member of the audience at the scope. Every claim, allocation, release, return, reassignment and
delegation is a history line with its reason (QD-08, AO-02).

**Deadlines** — a task's due time = its start (`slaFrom`: the step entry or the case start) + `sla`, counted on
the case's calendar when `businessTime` (working intervals per weekday, holidays, time zone; arithmetic in the
zone, stored in UTC, DST-safe). The case start is `STARTED_AT` of the case that runs the definition's main
flow: for a branch child, its nearest ancestor that is not a branch — a fork does not restart the clock. Suspending a case stores what is left of each deadline and resuming restarts it
from now (5.2a), so a suspension across a night or a weekend costs no working time. The escalation chain is
data: entries at offsets from the due time (negative = reminder), each fired once as its own timer row —
`notify`, `reassign` or `move`.

**Tasks in any UI** — `GET /tasks` is resolved on the server from the caller's subject, directory groups (and
the people the caller deputises for) and permission codes against `TASK_CANDIDATES`; it pages in the database,
ordered by priority then waiting time, and returns per task its case id, business key, case title, form, due
time, `version` and offered actions. In the unit of work of the change (before the save; the message is an
outbox row) the pipeline calls `IRealtimeNotifier.Changed("workflow.tasks", "Task", taskId, kind, userId)`,
once per addressed person and never without a user: the new and the previous holder, each candidate of kind
User, and the members of group candidates resolved from the directory, up to `Realtime:MaxRecipients`. Above
that, and for permission candidates, no message is sent: lists refetch on focus and on their own interval.
The topic is declared with the permission `Workflow.Tasks.Work`.

## 9. Tests

Time is `TimeProvider` (`ManualTime` in tests); no test sleeps. One named test at least per invariant:

| # | Invariant | Test |
|---|---|---|
| 1 | One published version per scope | `two_publishes_of_one_scope_leave_one_published`, `start_right_after_publish_runs_the_new_version`, `reimport_of_the_live_document_creates_no_version`, `foreign_owner_cannot_add_a_version`, `scoped_version_wins_over_the_default_scope_and_numbers_run_per_scope`, `retire_leaves_running_cases_and_refuses_new_starts` |
| 2 | Running cases stay on their version | `running_case_keeps_v1_after_v2_published`, `migration_moves_only_planned_cases`, `tree_with_one_refused_branch_stays_whole_on_v1`, `second_execute_is_refused` |
| 3 | One transition function | `manual_and_timer_write_same_shaped_history`, `every_history_kind_is_written_by_a_scenario` |
| 4 | Conditional write on revision | `two_writers_one_tree_one_conflict`, `stale_version_is_conflict`, `specific_refusal_wins_over_a_stale_version`, `conflict_on_first_attempt_writes_one_history_line_and_one_outbox_row` (CI-05), `form_open_across_the_deadline_still_completes`, `attempt_that_changes_nothing_writes_nothing` |
| 5 | Idempotent commands | `same_key_twice_moves_once`, `same_business_key_starts_once`, `same_key_in_two_scopes_starts_two_cases`, `redelivered_command_applies_once` (the pipeline twice with one `CommandId`, and once more after the case closed — once addressed by case id and once by definition key and business key), `redelivered_command_that_faulted_adds_only_an_occurrence`, `same_message_by_http_and_kafka_one_move`, `refused_command_is_answered_once_when_redelivered`, `refused_message_can_be_sent_again_with_the_same_id`, `invalid_variables_json_is_rejected_not_skipped` |
| 6 | No outside call inside the transaction | `rollback_leaves_no_outbox_row`, `engine_assemblies_make_no_http_calls` (architecture), `outbox_event_type_is_the_record_name`, `every_fact_maps_to_one_event` |
| 7 | Timers survive restarts, fire once | `two_sweepers_fire_each_timer_once`, `downtime_fires_once`, `failing_timer_backs_off_alone`, `person_and_timer_same_moment_one_move` (TM-03), `timers_of_a_voted_task_do_not_fire`, `two_tasks_of_one_multi_step_each_get_their_timers` |
| 8 | One holder at most | `two_claims_one_holder`, `two_allocations_at_capacity_minus_one_admit_one`, `claim_of_a_queued_task_at_capacity_is_refused`, `claim_while_another_votes_is_claimed`, `returned_once_after_grace_holder_action_wins` (QD-07), `same_queue_code_in_two_definitions_shares_no_capacity_and_no_turn`, `saturated_queue_does_not_starve_another_queue` |
| 9 | Offered equals accepted | `offered_actions_equal_accepted_actions` (matrix of principals × steps), `starter_is_never_allocated_and_cannot_claim_a_not_starter_task`, `four_eyes_holds_across_a_fork`, `starter_withdraws_while_a_task_is_open`, `case_action_endpoint_refuses_a_task_action`, `candidate_cannot_complete_a_task_held_by_another`, `holder_only_task_must_be_claimed_first` |
| 10 | Business decisions are data; no host named | `engine_source_names_no_host` — reads every text file under `backend/Platform/Workflow/src/**` and `tests/**` and fails on a case-insensitive hit of a business-service name, as a whole word or as a part of an identifier (`<Name>Order`, `<name>_id`), the names computed at test time from the folders under `backend/Services/`; exempt: `docs/**`, a folder named `Examples`, and the project `Workflow.ArchitectureTests` (its layer test lists the other services) · `one_image_serves_two_unrelated_owners` · `actor_rule_is_read_from_the_definition` |
| 11 | Validated before publish | one broken definition per rule code WF001–WF021, warnings included; `golden_definitions_pass_clean` (the three documents against `GoldenCatalog`: no error, no warning); `pinned_draft_version_is_not_found` |
| 12 | Bounded automatic work | `chain_over_cap_from_a_timer_faults_the_case_with_an_incident`, `chain_over_cap_from_a_command_is_refused_with_an_incident`, `self_calling_definition_is_refused_at_the_depth_cap` |
| 13 | Append-only, ordered history | `history_sequence_has_no_gaps`, `no_update_path_on_history`, `retention_counts_from_close`, `history_actor_is_the_person_who_ran_the_migration` |
| 14 | Injected time | `two_working_days_skip_weekend_and_holiday`, `each_escalation_entry_once`, `deadline_across_dst`, `suspension_across_a_weekend_costs_no_working_time`, `deadline_by_priority_from_a_decision`, `unresolved_duration_is_an_incident_never_a_timer_at_now`, `case_start_deadline_survives_a_step_change_and_a_fork` |
| 15 | The contract is the only door | `served_openapi_equals_published`, `events_match_their_samples`, `layer_dependencies`, `single_topic_consumer_sees_no_gap`, `branch_end_emits_no_case_completed` |
| 16 | Tenancy | not applicable (A1); `other_scope_case_is_not_found` and `two_sources_keep_their_own_groups_for_one_person` cover the separations that exist |

Also — fork/join: `two_branches_finish_together_parent_moves_once`, `any_join_cancels_others`,
`branch_that_ends_on_entry_is_counted`, `fork_left_by_timer_cancels_its_branches`,
`arrival_of_an_old_visit_is_discarded`, `end_early_on_rejection_fires_the_join`,
`branch_end_under_a_faulted_parent_joins_on_resolve`. Voting: `sequential_all_asks_every_participant`,
`sequential_count_does_not_deadlock_after_the_first_vote`, `parallel_count_decides_on_the_second_approval`,
`vote_that_cannot_be_met_takes_the_deadlock_transition`,
`committee_of_one_deadlocks_at_entry_and_takes_the_deadlock_transition`,
`non_deciding_vote_is_recorded_before_the_deadlock_move`, `participants_stay_fixed_after_a_reassignment`,
`task_cannot_be_delegated_to_another_participant`. Status and incidents:
`job_completed_while_suspended_moves_on_resume`, `message_while_suspended_is_applied_on_resume`,
`resume_continues_each_case_once`, `suspend_and_resume_are_written_on_every_case_they_change`,
`cancel_inside_a_fork_closes_every_branch_and_task`,
`data_error_in_a_later_move_keeps_nothing_of_the_trigger`, `command_data_error_is_refused_and_keeps_the_case_running`,
`fact_data_error_faults_and_holds_only_its_case`, `faulted_case_moves_again_after_resolve`,
`resolve_that_still_fails_answers_still_failing`, `job_completed_while_faulted_moves_on_resolve`,
`incident_closes_when_its_step_is_left`, `incidents_close_when_the_case_is_cancelled`,
`timer_that_keeps_failing_becomes_an_incident_and_resolve_rearms_it`,
`failing_timer_resolved_on_a_suspended_case_returns_held`, `resolve_fires_the_timers_that_fell_due_while_faulted`,
`resolve_of_nobody_resolved_that_still_finds_nobody_answers_still_failing`,
`effect_value_that_breaks_its_variable_is_a_value_invalid_fault`.
Jobs: `complete_twice_moves_once`, `expired_lease_reoffers`, `stale_lease_token_refused`,
`stale_fail_of_an_old_attempt_changes_nothing`, `fail_with_a_stale_token_is_refused_and_costs_no_retry`,
`retry_is_offered_once_by_two_watchdogs`, `catch_all_failure_path_runs_only_after_retries`,
`zero_retries_raise_incident`, `resolved_job_incident_is_offered_again`,
`parked_completion_is_not_replaced_by_a_later_failure`, `parked_failure_is_replaced_by_a_completion`,
`job_with_a_parked_outcome_is_not_offered_and_does_not_time_out`. Messages:
`same_message_twice_one_move`, `early_message_kept_and_applied_on_entry`,
`message_reaches_a_wait_step_inside_a_branch`, `message_reaches_a_called_child_that_declares_it`,
`message_starts_a_case_once`, `message_kept_while_the_case_enters_the_wait_step_is_applied`,
`message_kept_by_key_while_the_start_is_open_is_applied_by_the_pass`,
`message_deferred_longer_than_keepFor_is_applied_on_resume`,
`message_whose_move_faults_in_a_branch_holds_that_branch_and_moves_it_on_resolve`,
`two_held_waiters_each_get_the_parked_message`, `moved_faulted_case_drops_its_parked_message`,
`parked_message_not_taken_on_release_follows_its_declaration`,
`starting_message_that_loses_the_slot_is_delivered_to_the_winner`. Authority:
`command_from_a_non_owner_is_rejected`, `start_without_a_person_is_refused_when_the_definition_uses_the_starter`,
`requester_cannot_approve_a_case_started_for_him_over_kafka`,
`message_started_case_takes_the_acting_user_as_starter`,
`call_into_a_starter_definition_without_a_starter_faults`. Assignment:
`resubmit_returns_to_the_first_reviewer`, `first_visit_falls_back_to_the_queue`,
`task_for_an_away_manager_goes_to_the_deputy`, `task_of_a_push_queue_without_assignment_is_distributed`,
`queue_turned_push_by_a_new_version_distributes_tasks_of_running_cases`,
`retained_person_at_capacity_falls_back_to_the_queue`, `higher_priority_task_is_served_first`.
Migration: one test per step of the old version, `tree_with_a_suspended_case_is_skipped` and
`moved_tree_and_its_item_are_saved_together`. Property tests (seeded random triggers keep: one holder at most,
contiguous history, an end closes everything, the root's version grows by one in every trigger that writes and
stays in one that writes nothing — Refused, NoChange, Duplicate —, a faulted trigger leaves the tree as it was
but for what RecordFault writes) and scenario tests that walk every transition of the three golden definitions.

### 9.1 Test harness (no new package)

- `tests/Workflow.TestSupport` (class library, referenced by every Workflow test project). Stage 2: `ManualTime :
  TimeProvider`, `DefinitionBuilder`, the three golden documents with their loader, and `GoldenCatalog` (the
  `ValidationCatalog` of 3.6: the calendar `default`, one member in every group the three documents name, the
  three keys as published). Stage 3: the port fakes `InMemoryDirectory`, `InMemoryQueueLedger`,
  `FixedCalendars`, `FixedSettings`, `InMemoryDefinitions`, `SequentialIds`, `FixedRandom`, the in-memory
  `EngineHarness` (it applies a trigger as the pipeline does: a `Fault` restores the tree from a snapshot and
  records the fault; it sets `EngineLimits` freely) and six named principals (starter, manager, finance1,
  finance2, auditor, administrator).
- Property tests are xunit theories over `new Random(seed)` with the seeds as `[InlineData]`; a failure prints
  the seed and the trigger list.
- `Workflow.Api/Program.cs` stays top-level statements and keeps the literal calls the platform's architecture
  tests read (`AddPlatformObservability("workflow")`, `UsePlatformObservability()`, …); everything else is in
  `WorkflowHost.AddWorkflowService(this WebApplicationBuilder, Action<IServiceProvider, DbContextOptionsBuilder>? database = null)`
  and `WorkflowHost.MapWorkflowService(this WebApplication)`, so a test can host the real service on another database.
- `Workflow.IntegrationTests/Support/WorkflowTestHost`: the real service on `TestServer`; hosted services
  removed (tests call `RunOnceAsync`); `TimeProvider` replaced by `ManualTime`; `IPermissionChecker` replaced by
  a fake keyed by subject; tokens signed with a test key. Database: SQLite, shared-cache in memory
  (`Data Source=file:wf-<guid>?mode=memory&cache=shared`, one connection per context and one kept open), schema
  from the EF model; or Oracle when `COMPANY_ORACLE_TEST_CONNECTION` is set — the whole project switches on that
  variable. Events are asserted by reading `OUTBOX_MESSAGES`; the commands consumer is driven by calling its
  handler with a payload.
- **Races, two shapes.** SQLite (every CI run): the pipeline has no explicit transaction and no lock there, so
  `Race.Between(first, second)` holds `first` in a `SaveChangesInterceptor` at its save, runs `second` to the
  end, then releases — it proves the guard every database shares: the root's version, the row versions, the
  ledger's version and the unique keys. Oracle (when configured; a gate of stage 6 whose result is written in
  `CHECKLIST-COVERAGE.md`): both requests start behind one `Barrier` and both must finish, then the invariant
  is asserted; plus `root_lock_serialises_two_triggers` (held under the lock: a probe session's
  `SELECT … FOR UPDATE NOWAIT` answers ORA-00054), `two_claimers_never_share_a_timer`,
  `claim_and_allocation_to_one_person_do_not_deadlock`, and the NULL / `''` behaviour of every unique key.
- `Workflow.Conformance` references xunit only, never `Workflow.Api`: each suite is a list of
  `ConformanceCase(name, Func<IConformanceTarget, Task>)`. Run against a deployment it reads
  `WORKFLOW_CONFORMANCE_URL` and one token per persona (`WORKFLOW_CONFORMANCE_TOKEN_<PERSONA>`) and reports the
  suites as not run when they are unset; `Workflow.IntegrationTests` runs the same cases through
  `WorkflowTestHost`. Suites over HTTP: contract shape, authentication (no token 401, missing permission 403),
  definitions, idempotency, concurrency, rights, jobs, tasks, history. Suites over Kafka, when
  `WORKFLOW_CONFORMANCE_KAFKA` is set: events (`CaseSeq` without gaps per case and topic) and commands
  (`StartCase` twice → one case, a refused command → `CommandRejected`, `JobCreated` → `CompleteJob` moves once).
  The kit uses definition keys `conformance.<suite>`, sends its commands as the client `conformance` (which the
  deployment must register for the Kafka suites) and cancels every case it starts.

## 10. Checklist coverage

The table of all 152 rows with verdict and evidence lives in
`backend/Platform/Workflow/docs/CHECKLIST-COVERAGE.md`. Rows decided as not done or partial in this release:

| Row | Level | Decision | Reason · accepted by |
|---|---|---|---|
| SP-10 tenant isolation | Must | Not done | A1: single organisation, deployment per organisation; adding a tenant later touches every table and key · platform owner |
| SP-02 no code shared with client systems | Must | Platform form | § 6.8: every service is built on the `BB.*` chassis; no business service's code is referenced · platform owner |
| SP-04 CloudEvents envelope, webhook contract | Must | Platform form | § 6.8; OpenAPI, AsyncAPI, definition schema and error catalogue are published · platform owner |
| SP-05 `If-Match` / 412, key required | Must | Platform form | § 6.8; a Kafka command carries no revision: one key per tree orders them (6.3) · platform owner |
| SP-06 webhook and feed bindings | Must (broker is done) | Kafka only | every client system is on the platform's Kafka · platform owner |
| SP-13 portable packaging | Must | Partial | Oracle is the one supported database and its suite runs only when a connection is configured — a release gate (§ 9.1); Kafka is required · platform owner |
| SP-08 several issuers, API keys | Must | Partial | A2: one platform issuer behind a port · identity owner |
| SP-09 client layer | Must | Partial | the client name is asserted by the producer; the topic ACL is the only authentication until Identity issues service tokens (Q1) · platform owner |
| SP-14 readiness | Must | Done in the platform's form | database and schema version; the broker check is the platform's |
| SP-16 rate limits, circuit breakers | Must | Not done (limits) | the gateway limits only its own sign-in endpoints and `/api/workflow/**` passes with no limiter; the engine makes no outbound call to break · platform owner |
| SP-19 conformance kit | Must | Partial | without tenancy (A1), test-clock timers and resilience suites · platform owner |
| DV-06 permission and group known | Must | Partial | the permission catalogue lives in Authorization: the engine checks the format; a group without members is a warning · platform owner |
| TM-10 pause the SLA clock | Should | Partial | a suspension pauses every clock of the case; a step that stops the clock while the case stays workable is next release |
| ER-03 compensation | Should | Not done | next release |
| OP-03 bulk operations | Should | Partial | migration is a background job with per-item results; bulk cancel and retry are next release |
| AO-04 XES / OCEL export, AO-08, DV-11, DV-13, HT-11, HT-12, QD-11, QD-14, TS-08, PS-05 | Should / Could | Not done | next release |

## 11. Risks and what is left out

| Risk | Consequence | Mitigation |
|---|---|---|
| No machine identity | A service cannot call the HTTP API as itself; the client name on a command is asserted | Kafka ACLs plus `Workflow:Clients`; ownership checks on every command; the principal port is ready for client-credential tokens |
| No tenant dimension | A second organisation needs a second deployment | Recorded decision A1 |
| The platform outbox stops at the first row it cannot send | One bad event delays the engine's later events | Events are small fixed records; outbox lag is a metric and an alert |
| A command that keeps failing is dead-lettered after the platform's attempts and nobody reads the dead-letter topic | A case is not started or a job not completed, with an Error log only | The pipeline retries conflicts itself, so only real faults reach the platform's counter; consumer-lag alert; replay is manual |
| Permission-only audiences cannot be enumerated | Push distribution, multi-person steps and notifications need directory groups or users | Validated at publish (WF015, WF016, WF020) |
| The directory is only as fresh as client systems push it | A stale manager or group gives a task to the wrong person | Fallback actors, administrator reassign, absence return, incident `NobodyResolved` |
| SQLite in tests differs from Oracle | A lock, a claim or a NULL-in-key rule could behave differently in production | The guard is the same on both (the root's version); provider SQL is confined to two classes; the Oracle race suite is a gate before release (§ 9.1) |
| Variables of a long case grow | Large `DATA` CLOBs slow every move | Declared variables only; `Engine:MaxDataBytes` enforced on write |
| One case tree has one writer at a time | A very wide fork queues its branch completions | One short transaction per trigger; branches rarely finish in the same millisecond |
| A trigger is applied whole or not at all | After a repair the whole chain of a faulted trigger runs again from its first move | The chain is bounded (`Engine:MaxAutomaticSteps`); nothing half-done is ever stored, so the engine needs no undo |
| A refused Kafka command is answered in the inbox transaction | If the inbox row is purged before a redelivery, the command is judged again and may now apply | `Retention:MessagingDays` covers the topic's retention; commands are idempotent by `CommandId` once applied |
| Every 403 makes the SPA read `/me` again | An extra request when a definition's rule refuses a person | Accepted; the alternative is to answer those four codes with 409 |

Left out on purpose: a designer screen (the API is ready for it), e-mail and SMS delivery (client systems own
it; the engine only raises `TaskNotificationRequested`), an integration bus (the engine waits for messages; it
does not transform or route them between systems), a general scheduler, a client table managed through the API.

## 12. Implementation plan

### 12.1 Layout (same shape as Authorization)

```
backend/Platform/Workflow/
  src/Workflow.Domain/            Definitions/ (model, parser, validator, graph) · Rules/ (conditions, values, durations, decisions)
                                  Cases/ (CaseTree, Case, WorkTask, CaseTimer, CaseJob, HistoryEntry, Incident)
                                  Engine/ (CaseEngine, Triggers, Outcome, Facts/, Ports/, one class per step kind, Rights, Votes)
                                  People/ · Calendars/ · Distribution/ (pure strategies) · WorkflowErrors.cs
  src/Workflow.Contracts/         Events/ · Commands/ (records, WorkflowCommands factories) · WorkflowTopics.cs · WorkflowKeys.cs · samples
  src/Workflow.Application/       Features/<Area>/<UseCase>/ handlers · Abstractions/ (ICasePipeline, stores, queries, IPrincipalProvider)
                                  Events/FactPublisher.cs
  src/Workflow.Infrastructure/    Persistence/ (DbContext, configurations, migrations, CasePipeline, CaseTreeLoader, ports, provider SQL)
                                  Workers/ · Messaging/ (WorkflowCommandsConsumer) · Definitions/ (CompiledDefinitionCache)
  src/Workflow.Api/               Program.cs · WorkflowHost.cs · Endpoints/<Area>/ · Permissions/ · Problems/ · Security/
  src/Platform.Workflow.Client/   OutboxWorkflowCommands · WorkflowJobDispatcher · WorkflowEventReader · CaseSeqGuard
  tests/…                         § 0 · tests/Definitions/ (golden documents)
  deploy/Dockerfile · deploy/helm/values.yaml
  docs/                           INTEGRATION-GUIDE.md · CHECKLIST-COVERAGE.md · contract/
```

Layer references follow the platform rule: Domain → `BB.Domain`; Contracts → nothing; Application → Domain +
Contracts + `BB.Application`; Infrastructure → Application + `BB.Infrastructure` + `BB.Messaging` +
`Platform.Audit.Client`; Api → Application + Infrastructure + `BB.Web` / `BB.Security` / `BB.Observability` +
`Platform.Authorization.Client` + `Platform.Notification.Client`. No caching package in Domain or Application;
no Workflow project references Redis, SignalR, a business service, or another service's Domain, Application,
Infrastructure or Api.

A use-case folder is named verb + noun (`PublishDefinition`, `ReleaseTask`, `RetireDefinition`). **Never name a
folder `Publish`, `Release`, `Releases`, `Debug`, `Log`, `Logs`, `Packages` or `Artifacts`: git ignores them in
this repository** (`backend/.gitignore`), so their files build locally and never reach the branch. The last
stage runs `git status --ignored backend/Platform/Workflow` and expects only `bin` and `obj`.

### 12.2 Seams (fixed before the engine is written)

`Workflow.Domain/Engine` (no EF types):

- `CaseTree` — the root case and every open case under it; for each: its open tasks and all tasks of its
  current step visit with their candidates, its Pending, Held and Failed timers, its open job, its open
  incidents; the root's `STEP_ACTORS`; and the message rows of the tree — the kept and the parked rows under
  the root, and the rows still kept for the root's key with no root yet (at a start: those kept for its key).
  Closed cases, history and older visits are never loaded. New rows (cases, tasks, timers, jobs, history
  lines, incidents, message rows) are added to the tree and deleted ones marked; the loader's counterpart
  saves them. The engine has no other way to write: a tree that is thrown away leaves nothing behind.
- `CaseEngine` (5.1 names its calls without the suffix). Its constructor takes the ports below and
  `EngineLimits` — a record of the numbers the engine reads (`MaxAutomaticSteps`, `MaxTreeDepth`,
  `MaxDataBytes`, the job defaults, `MaxJobBackoff`, `KeepFor`), built by the host from `WorkflowOptions`:
  `ApplyAsync(CaseTree tree, Guid caseId, Trigger trigger, Principal principal, DateTimeOffset now,
  CancellationToken ct) : ValueTask<Outcome>` — `Outcome` is `Applied(IReadOnlyList<CaseFact> Facts, Receipt
  Receipt)`, `Refused(Error Error)` or `Fault(DataError Error, Guid FaultedCaseId)` (the faulted case of
  5.2b). The tree is changed in memory; a branch arrival, the parent's `joined` move and the cancelling of
  sibling branches happen inside the same call. After `Refused` and after `Fault` the caller discards the tree.
  `RecordFaultAsync(tree, faultedCaseId, trigger, principal, dataError, now, ct) : ValueTask<FaultRecord>` on a
  freshly loaded tree — `FaultRecord(Facts, Error?)`: `Error` is `Action.DataError` when the trigger is a
  command (the answer is that refusal, and the incident is saved) and null for a fact (the answer is a
  `Receipt` `Deferred`).
  `StartAsync(definition, request, keptForKey, principal, now, ct) : ValueTask<Outcome>` builds a new tree (a
  data error refuses and nothing is created).
  `ReceiveWithoutCaseAsync(definition, delivery, principal, now, ct)` — a delivery that found no open tree:
  `Start(request)` | `KeepByKey(expiresAt)` | `Refused(error)`.
- Ports the engine calls (interfaces in `Engine/Ports`, async, read-only but for the ledger turn):
  `IDefinitionSource` (`GetAsync(definitionId)`, `FindLiveAsync(key, scope)`, `FindVersionAsync(key, scope,
  version)` — both look at the scope, then at `*`; the second finds Published and Retired versions only),
  `IDirectory` (`ResolveAsync(ActorRule, ActorContext)` → people and candidate rows; `FindAsync(subject)` →
  person with managers, deputy, availability; `GroupsOfAsync(subject)`; `StandsInForAsync(subject, now)` → the
  people whose available deputy the subject is while they are away, line 1 of § 8), `IQueueLedger` (`FindQueueAsync(definitionKey, definitionScope, code)` →
  `QueueInfo(Id, Distribution, CapacityPerPerson, AbsenceGrace)`; `SnapshotAsync(queueId, people, rootCaseId)` →
  per person the last turn, the allocated count and the tasks held in that queue outside this tree — the engine
  adds the tree's own; `AdmitAsync(queueId, person, capacity, rootCaseId, heldInTree, now)` → bool, the
  admission of 5.6), `ICalendarSource.GetAsync(owner, code)`, `ISettingSource.GetAsync(owner, key, scope)` (the
  lookups of 3.0), `IIdSource.Next()`, `IRandomSource` (jitter).
- `DefinitionValidator.Validate(DefinitionDocument, ValidationCatalog)` and `CompiledDefinition` (the graph the
  engine walks), both pure.
- One class per step kind (`TaskEntry`, `WaitEntry`, `JobEntry`, `ForkEntry`, `CallEntry`, `EndEntry`) plus
  `Rights`, `Votes`, `Assignment`, `Leftovers`, `WorkList`, `Joins`, `Messages`, `Jobs`, `TimerFiring`, `Hold`
  (hold, release, the Continue drain), `Faults` (RecordFault), `CaseControl` (Cancel, Suspend, Resume, Move,
  SetVariables), `Migration`.
- Enum type names, stored as text: `StepKind`, `TriggerKind` (the triggers of 5.1 — the value of
  `HISTORY.TRIGGER_KIND`, `INCIDENTS.TRIGGER_KIND` and `CaseStepChanged.Trigger`), `DefinitionStatus`,
  `CaseStatus`, `WorkTaskStatus`, `TaskAssignment`, `QueueDistribution`, `ClaimResult`, `ActorKind`,
  `HistoryKind`, `IncidentKind`, `IncidentCause`, `IncidentResolution`, `TimerKind`, `TimerStatus`, `JobStatus`,
  `JobOutcomePending`, `ReceiptKind`. The eight `trigger` words of a transition (3.4) are `TransitionTrigger`,
  a type of the document model that is never stored.

`Workflow.Application/Abstractions`: `ICasePipeline` (5.1), `IDefinitionStore`, `ICaseQueries`, `ITaskQueries`,
`IDirectoryStore`, `IOperationsQueries`, `IPrincipalProvider`, `ITimerClaims` and `IJobLeases` (the single-row
statements outside the pipeline, 5.1). `Workflow.Infrastructure`: `CasePipeline`, `CaseTreeLoader`, the EF
implementation of every port, `IRootLock` and `IClaimSql` with one Oracle and one SQLite class each,
`IConflictClassifier`, and `CompiledDefinitionCache` (a dictionary by definition id behind an Application
port).

### 12.3 Stages — each ends with the solution building and its tests green

1. **Scaffold** — the projects and test projects, solution and filter entries, the host that starts, every
   registration the platform's architecture tests look for (gateway routes, Kafka topics, dead-letter twin,
   consumer group and user ACLs, compose, CI matrix, Helm values, observability, audit, launch profile, the
   permission codes in the development seed role, `Workflow.` added to `OtherServices` in every existing
   `LayerDependencyTests`), `deploy/Dockerfile`, `/health`, the `schema` readiness check and the `--migrate`
   role, the realtime topic `workflow.tasks` declared with `Workflow.Tasks.Work`. It was built from revision 1;
   its delta to this revision is the first task of stage 2, done by one owner: the keys of § 6.7 with their
   validator and tests, the sixteen permission codes, `WorkflowHost`, `Workflow.TestSupport`, the one realtime
   topic, the scan of § 9 row 10.
2. **Definitions, rules, contracts (pure)** — document model, parser / serializer, validator WF001–WF021,
   compiled graph, conditions, values, durations, decision tables, calendar arithmetic, distribution
   strategies, `WorkflowErrors`; the three golden documents and the definition schema file;
   `Workflow.TestSupport` (`ManualTime`, `DefinitionBuilder`, the golden documents, `GoldenCatalog`); every
   contract record of §§ 6.2–6.3 with
   `WorkflowTopics`, `WorkflowKeys`, the `WorkflowCommands` factories, their samples and the
   `EventContractTests` registration.
3. **Engine (pure, in memory)** — first, by one owner, the seams of 12.2 with their fakes, the engine harness
   and the fixed order of 5.2, the dispatcher already calling every class of the engine so that the others fill
   their own files only; then every trigger, tasks and voting, timers, jobs, fork / call / join, messages,
   incidents and repair, the rights function; scenario and property tests on the fakes.
4. **Persistence and use cases** — EF Core model and the single initial migration written from § 4 (one owner;
   nobody else adds a migration), `CasePipeline`, loader, ports, provider SQL, handlers for every operation of
   § 6.1, `FactPublisher`, workers, the commands consumer; `WorkflowTestHost`, the race helper, the metrics of
   § 6.7, and the tests of rows 1, 4, 5, 7 and 8 that run on the pipeline and the handlers (those that need an
   endpoint, such as `same_key_twice_moves_once`, close in stage 5).
5. **API and client** — endpoints, permissions, problems, the OpenAPI file; `Platform.Workflow.Client` with
   `Platform.Workflow.Client.Tests`.
6. **Proof** — the remaining integration tests on the HTTP pipeline, the race suites, the conformance kit, the
   contract files, the integration guide, the checklist coverage, the architecture tests of rows 6, 10 and 15.
7. **Review** — independent reviewers per invariant; fixes; the coverage table closed.
