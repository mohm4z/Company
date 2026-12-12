# Workflow service: status

What the Workflow service does today and what is still open. One row per point; change the mark in the same commit
that changes the point. The design is in [WORKFLOW-PLAN.md](WORKFLOW-PLAN.md).

Marks: ✅ built and tested · ⚠️ built, not proven: it carries an open High finding of a review, or gives a wrong result in ordinary use · ❌ not built, or a promised behaviour is missing.
"Tested" means the automated tests of `backend/Workflow.slnf`, which run on SQLite, unless the row says otherwise.
Rows 20 to 23 and 43, and of rows 27 to 30 and 35 the path the cluster test takes (a push queue, a setting, a working calendar, a move to a new version), are proven on the development cluster (Kubernetes, Oracle, Kafka, two pods), with the test in `backend/Platform/Workflow/deploy/qa`.

Last update: 2026-12-12, branch `fix/workflow-round1`.

Review round 1 (2026-12-11, an outside reviewer on the code of `68c494b`) found 33 defects and showed that this file overstated: it had 42 of 43 points as done. The marks below are the ones after the review; `F-…` names a finding. The findings, their order and the whole argument are in `docs/Workflow Assessment Round 1/FINDINGS-REGISTER.en.md` on the branch `assessment/workflow-round1`. After the fixes on `fix/workflow-round1` (2026-12-12, 29 of the 33 findings fixed: F-026, F-001, F-028, F-027, F-020, F-014, F-015, F-012, F-003, F-029, F-006, F-004, F-013, F-016, F-023, F-021, F-005, F-007, F-002, F-008, F-017, F-025, F-033, F-024, F-022, F-009, F-011, F-010, F-030; open: F-031, F-018, F-032, F-019): 39 done, 3 built and not proven, 4 not done. The fixes are proven by the automated tests only (934, on SQLite). The development cluster still runs the image built before them, with seven migrations: what a row says about the cluster is about that image, and the cluster test has not been run against this branch.

| # | Point | Mark | Note |
|---|---|---|---|
| 1 | Separate microservice with its own database schema | ✅ | |
| 2 | HTTP API: definitions, cases, tasks, jobs, messages, directory | ⚠️ | Review round 1: F-019 open: a value too long for its column is not refused before the database. Fixed: F-020, F-016, F-023, F-025. |
| 3 | Kafka commands in (consumer) | ✅ | Review round 1: F-026, F-014, F-025 fixed. Seven commands, each with a handler (a test holds it). The eighth of the plan, `SetAvailability`, is not built: see 19. |
| 4 | Kafka events out (outbox, same transaction) | ✅ | Review round 1: F-015 and F-028 fixed (the order and the size of events). |
| 5 | Safe on several pods (row version, timer lease, job lease) | ✅ | Review round 1: F-012, F-013, F-016 fixed. |
| 6 | Definitions: import, validate, publish, versions | ✅ | Review round 1: F-024 fixed: an unchanged document creates no version, a draft that breaks a rule is kept with its findings, a publication announces the version it retires, `POST /v1/definitions/{id}/retire`, `expectedVersion`, and 409 `Definition.PublishConflict` for a lost race. The queues are read from the published documents: the `QUEUES` table of the plan is not built. |
| 7 | Cases: start, cancel, variables, history, business key | ✅ | Review round 1: F-008 fixed: a variable update reaches the open branches. See F-018: the lists have no bound on their work. |
| 8 | Steps: start, end, task, job, wait, route | ✅ | |
| 9 | Transitions: manual, automatic, timer, message, joined | ✅ | Review round 1: F-001, F-002, F-007 fixed. |
| 10 | Conditions and set-variable effects | ✅ | Review round 1: F-007 fixed: `job.result.*`, `job.errorCode`, `step.votes.*` and `message.*` read what their trigger brings, and a definition that reads them anywhere else is refused (WF011). |
| 11 | Tasks: groups, claim, release, complete, due date | ✅ | Review round 1: F-021, F-010 fixed: a due date in business days is counted in working days, see 28. |
| 12 | Jobs: create, complete, fail | ✅ | Review round 1: F-007, F-013 fixed. |
| 13 | Timers and the background worker | ✅ | Review round 1: F-012, F-029 fixed. |
| 14 | Messages: apply, keep, refuse, start a case, no duplicates | ✅ | Review round 1: F-002, F-003, F-029 fixed. |
| 15 | Parallel branches: join all, end early | ✅ | Review round 1: F-001, F-006 fixed. |
| 16 | Parallel branches: join any, count, none | ✅ | Review round 1: F-001, F-006 fixed. |
| 17 | Sub-cases (call another definition) | ✅ | Review round 1: F-002, F-024 fixed: a call that names a version by number names one a case can enter. |
| 18 | Events for child cases, in order | ✅ | Review round 1: F-015 fixed. |
| 19 | Directory: people, groups, managers | ❌ | Absence and deputy are not built: `ACTIVE`, the away period, the deputy and the command `SetAvailability` of the plan (F-025 withdrew the command from the contracts until the service applies it). Review round 1: F-021, F-026 fixed: the scope of a membership counts on every path, and a manager can be named by data. |
| 20 | Database migrations (12) | ⚠️ | Seven are applied to Oracle 23 on the development cluster by the chart's migration job. The five of this branch (`TopicEventSequences`, `ParkedMessages`, `ReceiptCase`, `CandidateScope`, `LongTexts`) are applied nowhere yet. Review round 1: F-017 fixed in code and not run on Oracle: the change to `NCLOB` is its own migration, can start again and loses no write. To be one initial migration before the first release. |
| 21 | Dockerfile and Helm values | ✅ | Release `workflow-api`, two pods, on the development cluster |
| 22 | Run on real Oracle, Kafka, identity server | ✅ | 2026-12-11, see the README of the service |
| 23 | Tests over real HTTP and real Kafka | ✅ | `deploy/qa`: 56 checks over HTTP, commands over Kafka; run by hand against a cluster, not in the build Review round 1: the Kafka helper script does not check its own send, F-032. |
| 24 | Voting (several people on one step) | ✅ | Review round 1: F-004 fixed: a group names the voters, one vote each. |
| 25 | Escalation (notify, reassign, move) | ✅ | Offsets count working days and working hours where the step uses business time, see 28. Review round 1: F-004, F-010, F-011 fixed. |
| 26 | Delegate and reassign | ✅ | Review round 1: F-011 fixed: a task is not handed to a person the step has no action for, by delegation, by an administrator or by an escalation. A `rights.allow` that names a permission is not judged for another person. |
| 27 | Automatic distribution, retain, queue endpoints | ⚠️ | `roundRobin`, `shortestQueue`, `capacityPerPerson`, round `distribution`, `GET /v1/queues`, `GET /v1/tasks/administer`. The limit is soft across pods. Open: a person who is away is not skipped, and a held task is not taken back after an absence (absence is not built, see 19). Review round 1: F-005, F-009 fixed: each queue has its own share of a pass, and a released task is given out again. |
| 28 | Business calendars (working hours) | ✅ | `PUT /v1/calendars/{owner}/{code}`; task deadlines, escalation offsets, timer transitions and suspend/resume are counted on the calendar. Review round 1: F-010 fixed: a day of a period is a working day (`P1D` is the same time on the next working day), its hours are working hours (`PT24H` is three days of eight hours). |
| 29 | Durations from settings, settings endpoints | ✅ | `PUT /v1/settings/{owner}/{key}?scope=`; also `settings.<key>` in conditions Review round 1: a duration in days has the defect of point 28. |
| 30 | Notify effect on actions | ✅ | A group among the recipients is sent as its people, one by one Review round 1: F-021 fixed. |
| 31 | Incidents: raise, list, resolve | ❌ | A data error at case start leaves no incident Review round 1: F-029 fixed: a repair applies what failed, and a fact the case cannot take is kept beside one incident. Still missing: the `Faulted` case status of plan 5.2b. |
| 32 | Suspend, resume, move a case | ✅ | API only, no Kafka command Review round 1: F-003 fixed. |
| 33 | Job retries, leases, timeouts | ✅ | Review round 1: F-013, F-033 fixed. |
| 34 | Deadlock transition | ✅ | Review round 1: F-004, F-007 fixed. |
| 35 | Move running cases to a new version | ✅ | `POST /v1/migrations` (plan and check), `/execute`, `/cancel`, `GET`; round `migrations`; event `CaseVersionChanged`. A case moves where it stands; what cannot move is refused with the reason Review round 1: F-006 fixed. |
| 36 | Read rules per case | ✅ | One set of grants for the case, its history, its tasks and the list; anything else answers 404. Review round 1: F-020, F-021, F-022 fixed: the list shows what opens. A candidate reads while the task is open, who completed it keeps the case; `access.read` and `access.administer` may not read the data of a case (WF011). |
| 37 | Audit of definition changes | ✅ | Definitions, settings and calendars, through the platform's audit topic |
| 38 | Retention cleanup | ✅ | Round `retention`, hourly, one pod at a time; closed cases, technical rows, resolved incidents Review round 1: see F-018: the deletes have no batch. |
| 39 | Client library for other systems | ✅ | `Platform.Workflow.Client`: `IWorkflowCommands` over the outbox, `WorkflowEventReader`, `CaseSeqGuard`, `IWorkflowJobHandler`, `WorkflowJobDispatcher` with `IWorkflowJobLedger` (a table of the host, so a job it finished is not done again), `AddWorkflowClient`; guide in `backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`. No typed HTTP client: other systems generate one from `openapi.json` Review round 1: F-015, F-033 fixed. |
| 40 | OpenAPI and AsyncAPI files | ✅ | `backend/Platform/Workflow/docs/api/openapi.json` (40 paths) and `asyncapi.json` (5 topics, 33 messages); two tests hold them against the service and the contracts Review round 1: F-025 fixed: every operation names its permission and its problems (400, 404, 409), and no command is advertised without a handler. |
| 41 | Background work behind one port, ready for an outside scheduler | ✅ | See the README of the service. Review round 1: F-012, F-030 fixed: every round has a time budget, frees what it claimed and did not reach, answers `Completed`, `Partial` or `Deferred`, and runs on its own loop in the pod. The budget is asked between two items; the bound of the retention pass is F-018. |
| 42 | The outside scheduler (Hangfire) starting the rounds | ❌ | Waits for the Scheduler service |
| 43 | Reached through the gateway under `/api/workflow` | ✅ | `web-bff` built from this branch and deployed on the development cluster; four checks of the cluster test go through it Review round 1: F-025 fixed in code and not deployed: a `Location` keeps the prefix of the gateway. |
| 44 | Metrics of the service (the meter `Company.Workflow`) | ❌ | New point from review round 1: F-031. The design lists the measures; none exists |
| 45 | Limits on the size of case data and of a definition | ✅ | Review round 1: F-028 fixed. `MaxDataBytes` and the size of a definition are enforced. |
| 46 | Sensitive variables never leave the service | ✅ | Review round 1: F-027 fixed. Also refused in a job input, a task title and a message. |
