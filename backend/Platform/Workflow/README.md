# Workflow

The platform's generic business workflow engine. It moves cases through the steps of a versioned definition, gives
tasks to people, runs timers, hands jobs to other services and announces every change on Kafka. It names no host
system: a host's words reach it only as data (definitions, variables, commands).

Same shape as Authorization: the service (`src/Workflow.*`, port 5067, Oracle user `WORKFLOW`), its contracts and
the client package a host references (`src/Platform.Workflow.Client`). Build and test it with `backend/Workflow.slnf`.

The design and the implementation plan are in `docs/plans/WORKFLOW-PLAN.md`; read its section 0 first.

## Background work, and how a scheduler outside the service takes it over

Everything the service does on its own clock is a **round** behind one port, `IBackgroundRounds`
(`src/Workflow.Application/Ports/IBackgroundRounds.cs`):

| Round | Every | What it does |
|---|---|---|
| `timers` | `Workflow:Workers:TimerPollSeconds` (5 s) | Fires the timers that are due: timer transitions, task deadlines, escalation entries, job timeouts and job retries. |
| `messages` | `Workflow:Messages:PendingPassSeconds` (30 s) | Drops the kept messages that expired and gives the ones kept for a business key to the case that opened for it. |

A round is safe to start on several pods at once and to start again after a failure: each item is claimed first with
a lease and handled in its own unit of work.

Who starts a round is the only thing that changes:

- **Today** the hosted service `WorkflowWorker` in each pod starts them (`Workflow:Workers:Enabled = true`).
- **With a scheduler in another service (Hangfire)** set `Workflow:Workers:Enabled = false` and let it call
  `POST /v1/operations/rounds/{name}/run` as a recurring job (permission `Workflow.Operations.Manage`).
  `GET /v1/operations/rounds` lists the rounds and how often each is meant to run. No code of the engine changes.

Jobs for client systems are not background work of this service. A client system hears `JobCreated` on
`workflow.jobs.v1`, or its worker asks for work with `POST /v1/jobs/activate` and gets each job with a lease; it
reports with `/v1/jobs/{id}/complete` or `/fail`. A worker that runs under Hangfire uses the same calls.

## Settings, calendars, notices and what is kept

- **Settings.** `PUT /v1/settings/{owner}/{key}?scope=` writes a value (any JSON) for one client system or for
  `*`, at one scope or at every scope. A definition reads it as `settings.<key>` in a condition, or as a duration
  with `{ "setting": "<key>" }`. The owner's value at the case's scope wins, then the owner's for every scope, then
  everyone's. A case reads the value when it needs it: a deadline already given does not move. A duration whose
  setting is missing refuses the command (`DeadlineUnresolved`).
- **Calendars.** `PUT /v1/calendars/{owner}/{code}` writes a time zone (IANA name), a week (`"Sunday":
  ["08:00-16:00"]`) and the days that differ (`"2026-12-14": []` is a holiday). A definition names its calendar
  with `calendar`; the one of its owner is used, else the one written for `*`, else `Workflow:Calendars:Default`.
  With `businessTime: true` a task's deadline, its escalation offsets, a timer transition and the time a
  suspended case had left are counted in working hours, on the calendar's own clock.
- **Notices.** A `notify` effect and a `notify` escalation entry send `TaskNotificationRequested` with the people to
  tell. A group among them is sent as its active people, one by one, as the directory knows them at that moment.
- **Audit.** Definitions (import, publish, retire), settings and calendars are audited through the platform's
  audit topic. The document of a definition is not copied into the entry.
- **Retention.** The round `retention` runs hourly on one pod at a time and deletes, a bounded part each pass:
  closed cases older than `Workflow:Retention:HistoryDays` with everything of theirs (a tree goes whole, when its
  root is closed), applied requests, handled commands and sent events older than `MessagingDays`, and resolved
  incidents older than `IncidentDays`.

## Who gets a task

- **Offer** (the default): the candidates see the task and one of them claims it.
- **A push queue** (`"distribution": "roundRobin"` or `"shortestQueue"`, with `capacityPerPerson`): the task is given
  at once to one person of the queue's audience (or of the step's `actors`). Round robin takes who waited longest
  since their last task of the queue; shortest queue takes who holds the fewest. Nobody free leaves the task
  `Ready`: the round `distribution` gives it out when someone is. A claim beyond the limit answers
  `409` with the `WFL` code `Task.CapacityReached` (its number is in `docs/reference/ERROR-CATALOG.md`).
- **Retain** (`"assignment": "retain"`, with `retainFrom`): the task goes to the last person who acted in that step,
  in the case or in another of its tree; without `retainFrom`, to the last person who acted in the case.
- **Direct** and **starter**: the one person the rule yields, or the case's starter.
- `GET /v1/queues?scope=` returns queues visible to the worker. Administrators see all queues. Counts use the actual case scope, including cases started on a wildcard definition.
- `GET /v1/tasks/administer?definitionKey=&queue=` requires `Workflow.Tasks.Administer`.

Oracle serializes admission at the queue/person boundary. Directory availability affects allocation. When a queue declares `returnAfterAbsence`, the absence round rechecks the holder, current policy and grace period before releasing the task.

### Paged reads and operations

Use `/page` on the cases, tasks, tasks/administer, definitions, queues, settings, calendars, migrations or incidents collection to request a cursor envelope. The existing collection URLs retain their array responses for existing clients. Supply `pageSize` (1–200, default 50) and pass `nextCursor` back as `cursor` with the same filters. Case history serves its cursor envelope directly. An empty next cursor ends the walk.

`GET /v1/operations/status` requires `Workflow.Operations.Read` and reports timer lag, outbox lag, job backlog and open incidents. Lag is measured in seconds at the returned sample time.

## Moving running cases to a new version

A case stays on the version it started on. To take the running ones along to another version of the same definition:

1. `POST /v1/migrations` with `definitionKey`, `fromVersion`, `toVersion` and, for the steps whose code changed,
   `stepMap` (`{ "REVIEW": "CHECK" }`). Nothing moves: the answer says how many case trees were checked (the first
   500), how many can move, and why the others cannot.
2. `POST /v1/migrations/{id}/execute` hands the plan to the round `migrations`, which moves a batch of trees a pass
   (`Workflow:Workers:MigrationBatch`, every `MigrationPassSeconds`), one pod at a time, each tree in its own
   transaction. `GET /v1/migrations/{id}` shows how far it came and the trees it refused; `/cancel` stops it.

A case moves where it stands: its step (under its new code), its open tasks with their holders, its jobs and its
timers stay, a history line `VersionChanged` and the event `CaseVersionChanged` say so, and from then on the case
follows the rules of the new version. A tree moves whole (a case with its branches) or not at all. It is refused,
and stays on its version, when its step, the step of an open task or job, a queue, a branch or the transition a
timer waits for is missing in the new version or is of another kind. What the new version adds to the step a case
is waiting in (a new timer, a new escalation entry, another deadline) begins at the next visit of that step.
Reading needs `Workflow.Operations.Read`, planning and executing `Workflow.Operations.Manage`.

## For the systems that use the service

`docs/INTEGRATION-GUIDE.md` is the recipe. `docs/api/openapi.json` describes every HTTP endpoint and
`docs/api/asyncapi.json` the five Kafka topics with every event and command; both are generated, and two tests
fail when the service or the contracts move away from them (`WORKFLOW_WRITE_API_FILES=1 dotnet test` writes them
again). A .NET system references `Workflow.Contracts` and `Platform.Workflow.Client`.

## Running on a cluster, and the test that proves it

The service ships as one image (`deploy/Dockerfile`, build context `backend/`) on the shared chart
(`backend/deploy/helm/platform-service` with `deploy/helm/values.yaml`). The chart's pre-install job runs the image with
`--migrate`, which applies the migrations and exits; the pods never migrate outside Development. What the release needs
in the cluster before it is installed:

- an Oracle user (schema) and its connection string as `ConnectionStrings__WorkflowDb` in the Secret `workflow-api-settings`;
- the Kafka topics and the Kafka user of `backend/deploy/kafka/` (five `workflow.*` topics, the dead-letter twin of the
  commands topic, the user `workflow-api`), and that user's password in the Secret `workflow-api`;
- the Kafka cluster's CA in the Secret the chart mounts.

`deploy/qa/` holds the test that runs against such a cluster, over real HTTP, Oracle and Kafka:

- `workflow.js` (k6, 56 checks): sign-in through the gateway, permissions arriving over Kafka, a definition imported and
  published, then cases through a task, a job with a retry, a message, a timer, a suspension and a business failure,
  with idempotent repeats; then a setting, a working calendar, a push queue that gives its task out, and a running
  case that follows its definition to a new version; at the end the service is reached through the gateway under
  `/api/workflow`. It starts no pod of its own: it runs in a pod that already has a test account in its
  environment (`QA_USER`, `QA_PASSWORD`).
- `kafka-commands.sh`: sends `StartCase` and `CancelCase` on `workflow.commands.v1` as a client system does, with a Kafka
  user of its own that may only write that topic.

First real run, 2026-12-11, on the development cluster (Kubernetes, Oracle 23, Strimzi Kafka, two pods): the five
migrations applied, all 35 checks passed, also while one of the two pods was deleted in the middle of the run; every
event of the run was in Kafka (the outbox was empty afterwards) and the commands sent over Kafka started and cancelled
a case, the one that named no case was answered with `CommandRejected`.

Second run, the same day, image `v4`: the two later migrations applied on Oracle (eleven text columns went from
`NVARCHAR2(2000)` to `NCLOB` with their rows; the tables of settings, calendars and migration plans were added), and
all 52 checks passed on two pods.

Third run, the same day: the gateway (`web-bff`, image `v4` built from this branch) routes `/api/workflow` to the
service; all 56 checks passed, four of them through the gateway (a read, a case, a write with its idempotency key, a
call without a token refused with 401). The cluster needs one setting for it, the address of the service for the
gateway: `ReverseProxy__Clusters__workflow__Destinations__primary__Address`.
## Upgrading an existing Oracle Workflow schema

Run the Workflow migration job before deploying the new API and worker replicas. The Administration migration widens eleven columns across six tables through Oracle online redefinition. It keeps the original table and column names available to existing writers. The final swap needs a short DDL lock. Budget space for the interim table, its indexes, change logs and incoming writes. Rehearse the upgrade against production-sized data and long-running transactions to size the migration job deadline.

The migration connection owns the WORKFLOW tables. Its database administrator must provision the table, trigger and materialized view creation privileges and access to `SYS.DBMS_REDEFINITION` in the application PDB. The regression harness includes the grants used against Oracle Free 23. The API migration command uses a ten-minute minimum SQL command timeout. For the EF CLI set `Database__CommandTimeout=00:10:00` in the migration process. Configure the Helm operation timeout to allow the hook to finish.

Run `backend/Platform/Workflow/deploy/qa/oracle-online-upgrade.ps1` from PowerShell with Docker and the .NET SDK. The script creates its own loopback-only Oracle database, applies the pre-Administration schema, seeds 1,000 documents and linked workflow records, then updates every converted column in one transaction per iteration through an independent session. It upgrades twice, checks the final document against the independent commit ledger, verifies types and constraints and checks a 4,000-character write. It removes the test database when done.

For application rollback, redeploy the previous application against the expanded schema. Keep feature traffic within the old application's document-size and contract limits while rollback to that version is required. A schema downgrade across Administration is disabled because the old types cannot hold all new values.

If a migration job is killed, inspect Oracle's redefinition status and EF history before restarting it. A DBA should identify the original and interim tables of the interrupted operation. Abort a still-active operation using those exact names. After a completed swap, verify the original table's indexes and enabled foreign keys before removing a leftover interim table and its disabled references. A retry skips tables whose columns already have the target types. Inspect any later DDL already applied without an EF history entry before retrying. [Oracle online table redefinition](https://docs.oracle.com/en/database/oracle/oracle-database/21/admin/managing-tables.html)
## Redriving an oversized Workflow event

The Workflow publisher checks the UTF-8 bytes of the Kafka key, serialized body and header names and values against `Kafka:OutboxMaxEnvelopeBytes` (default 900,000 here). The broker can also reject a record based on its own limit. The publisher leaves the original row pending with `LAST_ERROR = 'outbox.oversize'`. Later rows for the same topic and key wait. Other keys can continue. Retention keeps unpublished rows.

Use the Workflow schema to inspect the parked record IDs, topics, event types and sizes. Correct the applicable record-size limit on the publisher, producer, broker or topic and compatible consumer limits before redrive. Run the following conditional update for the reviewed row's numeric outbox ID and commit if exactly one row changed. The next publisher pass sends the original message ID and restores per-key order.

```sql
UPDATE WORKFLOW.OUTBOX_MESSAGES
SET LAST_ERROR = NULL
WHERE ID = :outbox_id
  AND PROCESSED_AT_UTC IS NULL
  AND LAST_ERROR = 'outbox.oversize';
```
