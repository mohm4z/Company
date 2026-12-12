# Workflow service | Assessment round 1 | The brief given to the reviewer

**Code baseline** `feature/workflow @ 68c494b` · **Date** 11 December 2026 · **Reviewer** Codex (`gpt-6.2-sol`, reasoning effort `xhigh`) · **Author of the code** Claude.

The text below is what the reviewer received, word for word. It is the second wording: the first one named point 5 "Security" and listed kinds of attack, and the content filter of the reviewer's provider stopped the run after three minutes as a possible cybersecurity risk. Point 5 was reworded as below; nothing else changed.

---

You are reviewing a new service in this repository as an independent, sceptical senior reviewer. Another engineer (an AI assistant) wrote it and will answer every finding you make. A finding that does not hold against the code will be rejected with the evidence, so open the code and check each finding before you report it. Do not be polite about real defects, and do not invent defects to fill the report.

## Scope

Everything the branch adds over upstream: `git diff 11043fd...68c494b`, 281 files, about 50,000 added lines.

- The service: `backend/Platform/Workflow` (`src/Workflow.Domain`, `Workflow.Application`, `Workflow.Infrastructure`, `Workflow.Api`, `Workflow.Contracts`, `Platform.Workflow.Client`; `tests`; `deploy`; `docs`).
- Outside it: `backend/BFF/Web.Bff` (the route `/api/workflow`), Kafka topics and users under `backend/deploy/kafka`, and small registrations in other places.
- Not in scope: the folder `docs/reviews/readiness/workflow-round-1` (this review), and services that the branch did not change.

## What the service must be (the owner's requirement)

- A separate, dedicated workflow microservice, isolated like the other services of this platform. Other systems reach it only through its own HTTP API and through Kafka.
- It runs on several pods in Kubernetes at the same time, on Oracle and Kafka.
- A complete, generic workflow engine that serves all types, systems, movements, actions, steps and actors. Nothing in it may belong to one business system.
- One organisation. Multi-tenancy is not required: do not report its absence.
- Background work runs inside the service today, behind one port, so that an outside scheduler (a separate service, not built yet) can start the rounds later. That the scheduler is missing is known (point 42); whether the port is a sound door for it is in scope.

## Read first

`docs/plans/WORKFLOW-PLAN.md` (the design), `docs/status/WORKFLOW-STATUS.md` (43 points with marks; the author says 42 are done), `backend/Platform/Workflow/README.md`, `backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`, `backend/Platform/Workflow/docs/api/openapi.json` and `asyncapi.json`, and the rules of the repository (`AGENTS.md`, `backend/README.md`, `SCAFFOLD-REVIEW.md`). Then read the code itself, the engine first: `src/Workflow.Domain/Engine/CaseEngine.cs` and the types beside it.

## What to look for, in this order

1. **Correctness of the engine.** The state machine, parallel branches and every join rule, sub-cases, timers, messages, voting, escalation, delegation, distribution, suspend and resume, the move of running cases to a new version. Wrong results, lost updates, cases that get stuck, effects that happen twice.
2. **Several pods at once.** Row versions, leases for timers and jobs, the job lock, outbox and inbox, idempotency, the order of events (the case sequence), races between the background rounds and commands, races between two commands on one case tree.
3. **Data.** EF Core mappings, Oracle specifics, the seven migrations, indexes for the queries the rounds run, queries without a limit, retention.
4. **API and contracts.** A permission on every endpoint and the read rules per case, idempotency, validation, the mapping of errors, whether the OpenAPI and AsyncAPI files tell the truth, how the Kafka contracts can change later without breaking a consumer.
5. **Access and limits.** Whether every endpoint and every Kafka command checks who is calling and what that caller may see or change; whether definition documents and conditions are validated and bounded in size, depth and repetition, so that a wrong document cannot hang the service or use it up; whether values that must stay private are kept out of logs and files; how the service knows which system sent a Kafka command.
6. **Generic and isolated.** Anything tied to one business system; any reach into the internals of another service.
7. **Operations.** Health, metrics, logs, incidents, behaviour while Kafka or Oracle is down, the Dockerfile, the Helm values, the migration job.
8. **Tests.** What the 836 tests really prove; important behaviour that has no test; tests that cannot fail.
9. **The status file.** For each of the 43 points say whether its mark is honest. Name every point marked done that is not done, or only partly.

## Rules for the report

- Change no file. The sandbox is read-only; reading files and read-only `git` commands are fine. Do not try to build.
- Each finding has: an id (`F-001`, `F-002`, …); a severity (Critical, High, Medium, Low); the file and the line or lines; what is wrong; a concrete failure (this state and this input give this wrong outcome); and the smallest fix you would make. Report no finding without a file and a line that you have opened.
- Keep real defects apart from matters of taste. Taste goes under "Remarks", in a few lines.
- Say plainly what you did not read and what you could not verify.
- End with the ten most important findings in order, and with your verdict: can this be merged, and can other systems start to build on it?
- Write in English, in Markdown. The whole report is your final message.
