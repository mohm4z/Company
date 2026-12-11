# Workflow service: status

What the Workflow service does today and what is still open. One row per point; change the mark in the same commit
that changes the point. The design is in [WORKFLOW-PLAN.md](WORKFLOW-PLAN.md).

Marks: ✅ built and tested · ⚠️ built, not proven: it carries an open High finding of a review, or gives a wrong result in ordinary use · ❌ not built, or a promised behaviour is missing.
"Tested" means the automated tests of `backend/Workflow.slnf`, which run on SQLite, unless the row says otherwise.
Rows 20 to 23 and 43, and of rows 27 to 30 and 35 the path the cluster test takes (a push queue, a setting, a working calendar, a move to a new version), are proven on the development cluster (Kubernetes, Oracle, Kafka, two pods), with the test in `backend/Platform/Workflow/deploy/qa`.

Last update: 2026-12-12, branch `fix/workflow-round1`.

Review round 1 (2026-12-11, an outside reviewer on the code of `68c494b`) found 33 defects and showed that this file overstated: it had 42 of 43 points as done. The marks below are the ones after the review; `F-…` names a finding. The findings, their order and the whole argument are in `docs/Workflow Assessment Round 1/FINDINGS-REGISTER.en.md` on the branch `assessment/workflow-round1`. After the fixes on `fix/workflow-round1` (2026-12-12, 14 of the 33 findings fixed: F-026, F-001, F-028, F-027, F-020, F-014, F-015, F-012, F-003, F-029, F-006, F-004, F-013, F-016): 21 done, 17 built and not proven, 8 not done.

| # | Point | Mark | Note |
|---|---|---|---|
| 1 | Separate microservice with its own database schema | ✅ | |
| 2 | HTTP API: definitions, cases, tasks, jobs, messages, directory | ⚠️ | Review round 1: F-023 open; also F-025, F-019. Fixed: F-020, F-016. |
| 3 | Kafka commands in (consumer) | ⚠️ | Review round 1: F-025 open (`SetAvailability` has no handler). Fixed: F-026, F-014. |
| 4 | Kafka events out (outbox, same transaction) | ✅ | Review round 1: F-015 and F-028 fixed (the order and the size of events). |
| 5 | Safe on several pods (row version, timer lease, job lease) | ✅ | Review round 1: F-012, F-013, F-016 fixed. |
| 6 | Definitions: import, validate, publish, versions | ❌ | Review round 1: F-024: the same document imported twice makes two drafts; a retired version sends no event. |
| 7 | Cases: start, cancel, variables, history, business key | ❌ | Review round 1: F-008: a variable update does not reach the open branches; also F-018. |
| 8 | Steps: start, end, task, job, wait, route | ✅ | |
| 9 | Transitions: manual, automatic, timer, message, joined | ⚠️ | Review round 1: F-002, F-007 open. Fixed: F-001. |
| 10 | Conditions and set-variable effects | ❌ | Review round 1: F-007: `job.result.*`, `job.errorCode` and `step.votes.*` do not read what the design says. |
| 11 | Tasks: groups, claim, release, complete, due date | ⚠️ | Review round 1: F-021; also F-010. |
| 12 | Jobs: create, complete, fail | ⚠️ | Review round 1: F-007 open. Fixed: F-013. |
| 13 | Timers and the background worker | ✅ | Review round 1: F-012, F-029 fixed. |
| 14 | Messages: apply, keep, refuse, start a case, no duplicates | ⚠️ | Review round 1: F-002 open. Fixed: F-003, F-029. |
| 15 | Parallel branches: join all, end early | ✅ | Review round 1: F-001, F-006 fixed. |
| 16 | Parallel branches: join any, count, none | ✅ | Review round 1: F-001, F-006 fixed. |
| 17 | Sub-cases (call another definition) | ⚠️ | Review round 1: F-002; also F-024. |
| 18 | Events for child cases, in order | ✅ | Review round 1: F-015 fixed. |
| 19 | Directory: people, groups, managers | ❌ | Review round 1: F-021: the scope of a membership is ignored; `SetAvailability` has no handler (F-025). Fixed: F-026. |
| 20 | Database migrations (10) | ⚠️ | Applied to Oracle 23 on the development cluster by the chart's migration job Review round 1: F-017: the change to `NCLOB` is not safe on a database with data; to be one initial migration before the first release. |
| 21 | Dockerfile and Helm values | ✅ | Release `workflow-api`, two pods, on the development cluster |
| 22 | Run on real Oracle, Kafka, identity server | ✅ | 2026-12-11, see the README of the service |
| 23 | Tests over real HTTP and real Kafka | ✅ | `deploy/qa`: 56 checks over HTTP, commands over Kafka; run by hand against a cluster, not in the build Review round 1: the Kafka helper script does not check its own send, F-032. |
| 24 | Voting (several people on one step) | ✅ | Review round 1: F-004 fixed: a group names the voters, one vote each. |
| 25 | Escalation (notify, reassign, move) | ⚠️ | Offsets count working hours where the step uses business time, see 28 Review round 1: F-010 open. Fixed: F-004. |
| 26 | Delegate and reassign | ✅ | Review round 1: see F-011: the recipient is not checked. |
| 27 | Automatic distribution, retain, queue endpoints | ⚠️ | `roundRobin`, `shortestQueue`, `capacityPerPerson`, round `distribution`, `GET /v1/queues`, `GET /v1/tasks/administer`. The limit is soft across pods; a person who is away is not skipped Review round 1: F-005; also F-009. |
| 28 | Business calendars (working hours) | ⚠️ | `PUT /v1/calendars/{owner}/{code}`; task deadlines, escalation offsets, timer transitions and suspend/resume count working hours Review round 1: F-010: a business day counts as 24 working hours; hours are right. |
| 29 | Durations from settings, settings endpoints | ✅ | `PUT /v1/settings/{owner}/{key}?scope=`; also `settings.<key>` in conditions Review round 1: a duration in days has the defect of point 28. |
| 30 | Notify effect on actions | ⚠️ | A group among the recipients is sent as its people, one by one Review round 1: F-021. |
| 31 | Incidents: raise, list, resolve | ❌ | A data error at case start leaves no incident Review round 1: F-029 fixed: a repair applies what failed, and a fact the case cannot take is kept beside one incident. Still missing: the `Faulted` case status of plan 5.2b. |
| 32 | Suspend, resume, move a case | ✅ | API only, no Kafka command Review round 1: F-003 fixed. |
| 33 | Job retries, leases, timeouts | ⚠️ | Review round 1: F-033 open. Fixed: F-013. |
| 34 | Deadlock transition | ⚠️ | Review round 1: F-007 open. Fixed: F-004. |
| 35 | Move running cases to a new version | ✅ | `POST /v1/migrations` (plan and check), `/execute`, `/cancel`, `GET`; round `migrations`; event `CaseVersionChanged`. A case moves where it stands; what cannot move is refused with the reason Review round 1: F-006 fixed. |
| 36 | Read rules per case | ❌ | Case, history, task and the list; anything else answers 404. The list knows the starter, the tasks, and the groups and permission of `access` Review round 1: F-021, F-022 open: the read rules are not the same on every path. Fixed: F-020. |
| 37 | Audit of definition changes | ✅ | Definitions, settings and calendars, through the platform's audit topic |
| 38 | Retention cleanup | ✅ | Round `retention`, hourly, one pod at a time; closed cases, technical rows, resolved incidents Review round 1: see F-018: the deletes have no batch. |
| 39 | Client library for other systems | ⚠️ | `Platform.Workflow.Client`: `IWorkflowCommands` over the outbox, `WorkflowEventReader`, `CaseSeqGuard`, `IWorkflowJobHandler`, `WorkflowJobDispatcher`, `AddWorkflowClient`; guide in `backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`. No typed HTTP client: other systems generate one from `openapi.json` Review round 1: F-015; also F-033. |
| 40 | OpenAPI and AsyncAPI files | ⚠️ | `backend/Platform/Workflow/docs/api/openapi.json` (39 paths) and `asyncapi.json` (5 topics, 34 messages); two tests hold them against the service and the contracts Review round 1: F-025; the reviewer marks this point as not done. |
| 41 | Background work behind one port, ready for an outside scheduler | ⚠️ | See the README of the service Review round 1: F-030 open. Fixed: F-012. |
| 42 | The outside scheduler (Hangfire) starting the rounds | ❌ | Waits for the Scheduler service |
| 43 | Reached through the gateway under `/api/workflow` | ✅ | `web-bff` built from this branch and deployed on the development cluster; four checks of the cluster test go through it Review round 1: a `Location` answered through the gateway lacks the prefix, F-025. |
| 44 | Metrics of the service (the meter `Company.Workflow`) | ❌ | New point from review round 1: F-031. The design lists the measures; none exists |
| 45 | Limits on the size of case data and of a definition | ✅ | Review round 1: F-028 fixed. `MaxDataBytes` and the size of a definition are enforced. |
| 46 | Sensitive variables never leave the service | ✅ | Review round 1: F-027 fixed. Also refused in a job input, a task title and a message. |
