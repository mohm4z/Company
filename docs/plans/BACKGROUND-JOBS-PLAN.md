# Background Jobs Plan

| | |
|---|---|
| Status | **Done** (2026-12-10). J0 done; **J1 done**: the published `DevDad.Hangfire.Oracle` 1.0.4 fails on Oracle (ORA-01745 in the delayed/recurring schedulers), so its v1.0.4 source is vendored as `BB.Jobs.OracleStorage` (fallback (b)); Hangfire 1.8.25 pinned. **J2 done**: the fork reviewed against Hangfire.SqlServer 1.8, 26 bugs fixed, the missing Hangfire 1.8 storage features implemented, 75 Oracle tests (every storage method + four end-to-end scenarios) passing three runs in a row. **J3 done**: `BB.Jobs` core (hosting, storage options, `--migrate`, readiness, definitions, the dispatcher, per-definition retries, overlap lock, timeout, recurring registration, progress, run history in `JOB_RUNS` / `JOB_RUN_EVENTS` / `JOB_SCHEDULES`, history purge, logs, metrics) and `BB.Jobs.Tests` (62 tests, 10 of them end to end on Oracle). **J4 done**: `Sales.Worker` (port 5088, Dockerfile, Helm values, compose with 2 replicas) running `sales.messaging.purge` (daily 02:00 UTC, batched delete of old outbox/inbox rows) and `sales.jobs.history-purge`; job tables in SALES; `Sales.Jobs.View` / `Sales.Jobs.Manage`; fork bug 27 fixed; **J5 done**: `MapJobManagementEndpoints` (every §8 route under `/jobs/{service}`, View/Manage permissions, required `Idempotency-Key` on every POST, input validation from the input type, an audit entry per operator action, OpenAPI with strict number typing) wired into `Sales.Worker` with Swagger, 13 new BB.Jobs tests (9 on Oracle), and every route verified live with a real admin token; **J6 done**: `Web.Bff` routes `jobs-sales*` to the `sales-worker` cluster (prefix `/api` forwarded, so `statusUrl` / `Location` come back under `/api`), "Sales jobs" in the gateway Swagger UI, and `GET /api/jobs/overview` (permission-filtered, concurrent, 3 s per worker, `ok` / `unavailable` / `forbidden`), 24 new `Web.Bff.Tests`, verified live through the new BFF with a signed-in admin and with the worker stopped; **J7 done**: the React **Jobs** module (Administration → Background jobs: overview cards, definitions with run now / run at / pause / resume and a form from the input fields, runs with filters and paging, run details with timeline, attempts, error id, retry / cancel; buttons only from the DTOs' `actions`, `Idempotency-Key` per action, 5 s polling while visible, en/ar RTL), orval `jobs` client, `*` segments in permission rules, 241 frontend tests, verified in the browser through the BFF (run → succeeded, pause/resume, cancel → retry, worker stopped, View only with a rejected POST; no forced-failure run, see J7 As built); **J8 done**: `Inventory.Worker` (port 5072, `inventory.messaging.purge` daily 02:15 UTC and `inventory.jobs.history-purge`, `Inventory.Jobs.View` / `Manage`, Dockerfile, Helm, compose ×2, Web.Bff routes and overview entry), a Development-only diagnostic job `<service>.diagnostics.fail` (never in Production), jobs alerts and dashboard row; the many-pod checks passed (overview with Sales and Inventory, forced failure → error id → Retry → Succeeded in the browser, pod killed mid-run → resumed on the other pod as attempt 2 with the business effect once, rolling restart with queued and scheduled runs → nothing lost or duplicated, Oracle stopped and started → readiness 503 then back, nothing lost, one worker stopped → shown unavailable, compose ×2 per worker → each recurring occurrence once) |
| Date | 2026-12-10 |
| Branch | `feature/background-jobs` (from `main` @ `11043fd`) |
| Scope | Business background jobs with **Hangfire on Oracle**: one **`<Service>.Worker`** deployable per business service, Hangfire tables inside the service's own schema with the `HF_` prefix, a shared **`BB.Jobs`** building block, a job management API in every worker, routing and a cross-service overview in **`Web.Bff`**, and a **Jobs** screen in React (no Hangfire Dashboard) |
| Target | Kubernetes, **several pods** of every worker |
| Related | [CACHING-REALTIME-PLAN.md](CACHING-REALTIME-PLAN.md), [LOGGING-PLAN.md](LOGGING-PLAN.md) (§7 `BackgroundRun`), [METRICS.md](../reference/METRICS.md), [EVENT-COMPATIBILITY.md](../reference/EVENT-COMPATIBILITY.md), [AUDIT-PLAN.md](AUDIT-PLAN.md), [AUTH-PLAN.md](AUTH-PLAN.md), [ROUND3-FIXES.md](../reviews/readiness/ROUND3-FIXES.md) (A-02 `IJobLock`) |

The plan in one paragraph: every business service that needs jobs gets a second deployable, **`Sales.Worker`** next
to `Sales.Api`. The worker is an ASP.NET Core app that hosts the **Hangfire Server** and the service's **job management
API**. It references the service's own `Application` and `Infrastructure` projects, so a job is a thin class that calls
a use case of the same service on the same `SALES` schema. Hangfire's tables live in that schema with the **`HF_`**
prefix (`SALES.HF_JOB`, ...), so each service has its own isolated job store and only its own workers see its jobs.
Everything common (Hangfire + Oracle storage setup, one stable dispatcher, job definitions with stable IDs, run history,
progress, the management endpoints, permissions, logs and metrics) lives in **`BB.Jobs`**, so a worker's `Program.cs`
is a few lines. React never talks to Hangfire: it calls `Web.Bff`, which forwards `/api/jobs/<service>/...` to the
owning worker and offers one overview endpoint that asks every worker at once. The Hangfire Dashboard is not used.

---

## Contents

1. [Decisions](#1-decisions)
2. [Where we start from](#2-where-we-start-from)
3. [Architecture](#3-architecture)
4. [Oracle storage and the Hangfire provider](#4-oracle-storage-and-the-hangfire-provider)
5. [BB.Jobs (new building block)](#5-bbjobs-new-building-block)
6. [The worker project](#6-the-worker-project)
7. [Job definitions, runs and progress](#7-job-definitions-runs-and-progress)
8. [Management API (every worker)](#8-management-api-every-worker)
9. [Web.Bff](#9-webbff)
10. [Frontend: the Jobs module](#10-frontend-the-jobs-module)
11. [Security, permissions and audit](#11-security-permissions-and-audit)
12. [Many pods, upgrades and failure behaviour](#12-many-pods-upgrades-and-failure-behaviour)
13. [Deployment and local run](#13-deployment-and-local-run)
14. [Phases and deliverables](#14-phases-and-deliverables)
15. [Still open](#15-still-open)
16. [Out of scope](#16-out-of-scope)

---

## 1. Decisions

| # | Decision | Why |
|---|---|---|
| D1 | **Hangfire** is the job engine (Hangfire.Core + Hangfire.AspNetCore 1.8.x, LGPL, no Pro features) | Team choice; recurring, delayed and fire-and-forget jobs, retries and multi-server processing out of the box |
| D2 | One **`<Service>.Worker`** deployable per business service that has jobs (`Sales.Worker`, `Inventory.Worker`, later `Payments.Worker`). It is separate from `<Service>.Api`: its own image, Helm release, replicas and resources | Jobs run on the service's business without sharing the API's process, scaling or restarts |
| D3 | The worker **references `<Service>.Application` and `<Service>.Infrastructure`**. The business logic of a job is a normal use case in `<Service>.Application/Features/...`; the job class in the worker only maps input and calls it | No duplicated business rules; the use case is unit-tested like any other and the API can reuse it |
| D4 | Hangfire tables, indexes and sequences live **in the service's own schema** (`SALES`, `INVENTORY`) with the **`HF_` prefix**. `HF_` is reserved for the provider; our own job tables use `JOB_` | Isolation per service with no extra schema or user; names never clash with business tables |
| D5 | Oracle provider: **`BB.Jobs.OracleStorage`**, a vendored and hardened copy of the **`DevDad.Hangfire.Oracle` v1.0.4** source (MIT, upstream commit `6cb2b8c`, namespace `Hangfire.Oracle.Core` kept). The published 1.0.4 package fails on every Oracle version (ORA-01745: the Delayed and Recurring schedulers never run; J1). J2 reviewed the whole fork against Hangfire.SqlServer 1.8, fixed 26 bugs, implemented the missing Hangfire 1.8 storage features and covered every storage method with tests on real Oracle (`BB.Jobs.OracleStorage.Tests`); its README lists every change. Go back to the package only when an upstream release has the fixes and our test suite passes against it three times in a row (rule in the README). Rejected: `TH.Hangfire.Oracle` / fsbflavio (GPL-2.0), `Hangfire.Oracle.Core` 1.3.24 (Hangfire 1.7, ODP.NET 2.19, deprecated `Dapper.Oracle`), `Uinfor.Hangfire.Oracle` (2021), `Hangfire.FluentNHibernateStorage` (NHibernate). Quartz.NET not needed. Decided in J1, hardened in J2, see §14 "As built (phase J1)" and "As built (phase J2)" | Hangfire has no first-party Oracle storage; this is the only MIT, .NET 10, Hangfire 1.8 provider; with the J1 fix it passed the J1 checklist, and after J2 it matches Hangfire.SqlServer's behaviour on every method we test |
| D6 | Hangfire stays behind **our own abstractions** (`BB.Jobs`): job definitions, run IDs, states and the management API never expose Hangfire types | The provider (or engine) can change without touching the BFF, React or the jobs themselves |
| D7 | Hangfire stores **one stable method** for every job: `JobDispatcher.RunAsync(definitionId, inputJson, ...)`. The business job class is resolved from the definition ID at run time | Queued jobs survive renames and rolling upgrades; storage never holds business type names |
| D8 | Every job has a **stable definition ID** `<service>.<area>.<action>` (e.g. `sales.messaging.purge`), English and Arabic names, a typed input record and default settings (schedule, time zone, retries, concurrency) | The UI and the API speak in definitions, not in Hangfire method names |
| D9 | Run history for the UI is our own table **`JOB_RUNS`** (+ `JOB_RUN_EVENTS`) in the service schema, written by a Hangfire state filter. Progress is stored on the run row | Filtering by definition, state and time range with paging (Hangfire's monitoring API pages per state only); history longer than Hangfire's own expiry; survives a provider change |
| D10 | Pause/resume of recurring jobs is ours: **`JOB_SCHEDULES`** (definition ID, paused, paused by/at). Changing the cron from the UI is **not** in v1 | Hangfire has no pause; every replica re-registers recurring jobs at start, so the paused flag must be persisted |
| D11 | `JOB_RUNS`, `JOB_RUN_EVENTS`, `JOB_SCHEDULES` are EF entities configured by `BB.Jobs` and applied in the service's `DbContext` (same pattern as inbox/outbox/idempotency), so they come with the service's normal EF migrations (`Sales.Api --migrate`). The `HF_` objects are created by **`Sales.Worker --migrate`** | One owner per kind of object; follows the existing migration pipeline |
| D12 | The worker hosts **only** jobs, the management API, health/readiness/metrics and the **outbox publisher** (jobs write audit and realtime messages through the outbox). Kafka consumers and manifest publishers stay in the API | No second consumer group member doing API work; no duplicate manifests |
| D13 | The **API is the single publisher** of the service's permissions manifest and realtime topics. The job permissions (`Sales.Jobs.View`, `Sales.Jobs.Manage`) are declared there; the worker only enforces them | The manifest is keyed by service name: two publishers would overwrite each other's lists |
| D14 | A job requested **by the API** (as part of a business transaction) is written to an intra-service outbox table **`JOB_REQUESTS`** in the same transaction; the worker moves it into Hangfire. The API never references Hangfire. Built when the first use case needs it (§15) | Atomic with the business change, decoupled from the engine |
| D15 | `Web.Bff` forwards **`/api/jobs/<service>/{**}`** to `<service>-worker` (YARP, like every service) and adds one BFF-native endpoint **`GET /api/jobs/overview`** that queries every worker concurrently with a timeout | Same routing model as today; one call for the landing page; one worker down never breaks the page |
| D16 | React gets a **`jobs`** module (Administration group). It refreshes by **polling** while visible (5 s); realtime push is a later step | Simple first; the SignalR path exists when needed |
| D17 | Pilot job: **`sales.messaging.purge`**: delete processed `OUTBOX_MESSAGES` and old `INBOX_MESSAGES` rows in batches. Nothing deletes them today. A **`<service>.jobs.history-purge`** job for `JOB_RUNS` ships with `BB.Jobs` | A real, batched, recurring, safe job in the service schema; exercises progress, retries and the UI |
| D18 | Existing `BackgroundService`s (`AuditRetentionJob`, `SnapshotReconciler`, outbox publishers, consumers) stay as they are | Platform services are not business services; moving them is a separate decision (§15) |

---

## 2. Where we start from

- Business services: `Sales`, `Inventory`, `Payments` (`backend/Services/<Service>/src/<Service>.{Api,Application,Contracts,Domain,Infrastructure}`), .NET 10, EF Core with `Oracle.EntityFrameworkCore`, Oracle 23ai (`FREEPDB1` locally).
- Each service has its own Oracle user/schema; the connection uses the **schema owner** (`User Id=SALES`), so the owner can create the `HF_` objects. Production privileges are in §15.
- `Sales.Api --migrate` runs the EF migrations as a Helm pre-install/pre-upgrade Job (round-2 A-09); pods migrate only in Development.
- `SalesDbContext` already applies building-block entity configurations (`InboxMessageConfiguration`, `OutboxMessageConfiguration`, `OutboxLockConfiguration`, `IdempotencyRecordConfiguration`).
- `AddSalesInfrastructure` registers persistence **and** hosted services (Kafka consumer, outbox publisher, cache starter). The worker needs persistence without the Kafka consumers (§6).
- `BB.Application.Jobs.IJobLock` (round-3 A-02): one pod at a time per job name, Oracle-backed.
- `BB.Observability.BackgroundRun` (LOGGING-PLAN §7): its own trace, `labels.job`, and one error log with an error id per failure.
- Permissions: each API declares a manifest (`SalesPermissions.Declare`), published to `authz.permission-manifests.v1` with **key = service name**; checks come from the Kafka snapshot cache (`Platform.Authorization.Client`).
- `Web.Bff` is a YARP gateway: `/api/sales/{**}` → cluster `sales` with `PathRemovePrefix /api/sales`. Its only native endpoints today are auth and client errors.
- Frontend: modules under `frontend/src/modules/<name>` (generated with `npm run generate:module`), registered in `src/app/modules.ts`; API clients generated by orval from each service's OpenAPI document through the BFF.
- Helm: shared chart `backend/deploy/helm/platform-service`, one values file per deployable (`Services/Sales/deploy/helm/values.yaml`).
- Nothing deletes processed outbox or inbox rows today (pilot job, D17).

---

## 3. Architecture

```
 Browser (React, module "jobs")
    │  /api/jobs/overview                      /api/jobs/sales/...          /api/jobs/inventory/...
    ▼                                               │                              │
 Web.Bff ── GET /api/jobs/overview ──fan-out──┐     │ YARP                         │ YARP
    │                                         ▼     ▼                              ▼
    │                                   ┌──────────────────────┐        ┌──────────────────────┐
    │  /api/sales/...                   │ Sales.Worker (N pods) │        │ Inventory.Worker     │
    ▼                                   │  Management API       │        │  (same shape)        │
 Sales.Api (N pods)                     │  Hangfire Server      │        └──────────┬───────────┘
    │  business endpoints               │  JobDispatcher        │                   │
    │  Kafka consumers                  │  Outbox publisher     │                   ▼
    │  JOB_REQUESTS (later, D14) ──────►│  JOB_REQUESTS pump    │             INVENTORY schema
    │                                   └──────────┬────────────┘             (HF_*, JOB_*, ...)
    ▼                                              ▼
 SALES schema: CUSTOMERS, ..., OUTBOX_MESSAGES, INBOX_MESSAGES, JOB_RUNS, JOB_RUN_EVENTS, JOB_SCHEDULES, HF_*
```

Flow of one run:

1. A trigger creates a Hangfire job: a recurring schedule fires, an operator presses **Run now** (or **Run at**), or (later) the API wrote a `JOB_REQUESTS` row.
2. Every Hangfire job is `JobDispatcher.RunAsync(definitionId, inputJson, PerformContext, CancellationToken)`.
3. The dispatcher opens a DI scope, starts a `BackgroundRun` (`labels.job = definitionId`), takes the per-definition lock when the definition forbids overlap, deserializes the input, and calls `IJob<TInput>.ExecuteAsync`.
4. The job calls a use case of `Sales.Application` (same handlers, `IUnitOfWork`, outbox, audit and cache invalidation as the API).
5. A Hangfire state filter writes every state change to `JOB_RUNS` / `JOB_RUN_EVENTS`; the job reports progress through `JobContext`.
6. On failure the dispatcher logs once with an error id, stores the error id and a sanitized message on the run, and rethrows so Hangfire applies the retry policy.

---

## 4. Oracle storage and the Hangfire provider

### Configuration (section `Jobs:Storage` in each worker)

| Setting | Value |
|---|---|
| Connection string | The service's own (`ConnectionStrings:SalesDb`) |
| `SchemaName` | `SALES` / `INVENTORY` (from config, upper case) |
| `TablePrefix` | `HF_` (fixed in `BB.Jobs`, not configurable per service) |
| `PrepareSchemaIfNecessary` | `false` everywhere; objects are created by `--migrate` (Development may run `--migrate` at start, like the API) through `OracleSchemaManager.EnsureSchemaCreated(connection, "HF_", schema, timeout)` |
| Job expiration (Hangfire's own) | 7 days (`Jobs:Storage:JobExpiration`); our history in `JOB_RUNS` is kept longer (§7) |
| `InvisibilityTimeout` | **5 min** (provider default 30 min): how long a job fetched by a killed pod stays invisible before another pod runs it again (J1) |
| `SlidingInvisibilityTimeout` | **1 min** (default 5 min): heartbeat that renews the fetch of a running job; must stay well below `InvisibilityTimeout` |
| `DistributedLockTimeout` | **1 min** (default 10 min): the **lease** of a lock (renewed every third of it), not the wait. A lock held by a killed pod (including Hangfire's own scheduler locks) frees after at most this time |
| `QueuePollInterval` | 5 s (default 15 s): each idle worker thread runs one fetch block per interval |
| Server options | `WorkerCount` 5, `SchedulePollingInterval` 5 s, `CancellationCheckInterval` 5 s (default), `ShutdownTimeout` 30 s (§12) |

### J1 spike: what must be proven on Oracle 23ai before anything else is built

1. Install creates **all** objects in the configured schema with the `HF_` prefix, and nothing in any other schema (check `ALL_OBJECTS` by owner).
2. Two schemas (`SALES`, `INVENTORY`) in one database with the same prefix do not see each other's jobs, servers, locks or recurring jobs.
3. Two worker processes on one schema: a fire-and-forget job runs **once**; a recurring job registered by both with the same ID fires **once** per occurrence.
4. Distributed locks work and are released when a process is killed (kill -9 during a run: the job is requeued after the invisibility timeout and runs again on the other process).
5. Delayed jobs, retries with back-off, requeue of a failed job, delete of a scheduled job.
6. Cancellation: a job deleted while processing receives a cancelled `CancellationToken`.
7. Throughput sanity: 1,000 small jobs with 2 servers × 5 workers; no deadlocks or ORA errors in the logs; note polling-induced load on Oracle.
8. The package's license, target frameworks, dependencies (no vulnerable `Oracle.ManagedDataAccess.Core` pulled in over our pinned version), source availability and last release date.
9. How the provider upgrades its own schema between versions (script, or `PrepareSchemaIfNecessary` once in `--migrate`).

The spike is a throwaway console or test project (`backend/Tests/BB.Jobs.Spike`, not merged) plus a short results section in this document. **Exit:** provider pinned in `Directory.Packages.props`, or the fallback is chosen.

### Fallback (if the spike fails)

In order of preference: (a) another Hangfire Oracle provider that passes the same list (e.g. `fsbflavio/Hangfire.Oracle`); (b) fork the chosen provider into the repository (`BB.Jobs.OracleStorage`) and fix what fails; (c) replace the engine with **Quartz.NET** (first-party Oracle ADO job store, `TablePrefix` supported). Thanks to D6/D7 the management API, BFF and React stay unchanged in every case; only `BB.Jobs` internals change.

**J1 outcome: (b).** No acceptable provider for (a) exists (see D5); the DevDad fork needed a one-line fix and then passed everything. **J2** then reviewed and hardened the whole fork (26 bugs fixed, Hangfire 1.8 features added) and covered it with a permanent Oracle test suite; the J1 checklist items are all part of that suite (§14 "As built (phase J2)").

---

## 5. BB.Jobs (new building block)

`backend/BuildingBlocks/BB.Jobs/` (+ `backend/Tests/BB.Jobs.Tests/`). References Hangfire, `BB.Jobs.OracleStorage` (the vendored provider, D5, built and tested in J2: its own project next to `BB.Jobs`, references `Hangfire.Core`, `Dapper`, `Oracle.ManagedDataAccess.Core`; keeps upstream's `LICENSE` and a `README.md` naming the upstream commit and every local change; tests in `backend/Tests/BB.Jobs.OracleStorage.Tests`), `BB.Application`, `BB.Infrastructure`, `BB.Observability`, `BB.Web`, `Platform.Authorization.Client`, `Platform.Audit.Client`.

| Folder | Content |
|---|---|
| `Definitions/` | `IJob<TInput>`, `JobDefinition` (ID, names en/ar, description en/ar, input type, kind, default cron + time zone, retries, `AllowConcurrent`, timeout, queue), `JobDefinitionRegistry`, `services.AddJob<TJob, TInput>(...)` |
| `Execution/` | `JobDispatcher` (the one method Hangfire stores), `JobContext` (run ID, definition ID, trigger, attempt, operation ID, `ReportProgressAsync`), retry filter that applies the definition's retry count |
| `Scheduling/` | `RecurringJobRegistrar` (hosted service at start: `AddOrUpdate` every recurring definition that is not paused, `RemoveIfExists` for paused ones and for `HF_` recurring jobs whose ID is no longer defined), `IJobScheduler` (run now, run at, requeue, cancel) |
| `History/` | EF entities and configurations `JobRun`, `JobRunEvent`, `JobSchedule`; `JobHistoryStateFilter` (Hangfire `IApplyStateFilter` → `JOB_RUNS` / `JOB_RUN_EVENTS`); `JobHistoryPurgeJob` (`<service>.jobs.history-purge`) |
| `Requests/` (later, D14) | `JobRequest` entity + configuration, `IJobRequests.Add(...)` for the API side, `JobRequestPump` hosted service for the worker side |
| `Management/` | `MapJobManagementEndpoints(serviceName, viewPermission, managePermission)`: every route of §8, DTOs, state mapping, idempotency on POSTs (`BB.Web` `WithIdempotency`), audit of operator actions |
| `Hosting/` | `builder.AddPlatformJobs<TDbContext>(serviceName, configure)`: Hangfire with the Oracle storage, server options, filters, registry, history, metrics, readiness; `--migrate` support for the `HF_` objects |
| `Metrics/` | Prometheus instruments (§12) |

A worker's `Program.cs` should look like this (shape, not final code):

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddPlatformObservability("sales-worker");
builder.Services.AddServiceApiDocs("Sales jobs", "...");
builder.Services.AddSalesApplication();
builder.Services.AddSalesPersistence(builder.Configuration);           // no Kafka consumers (§6)
builder.Services.AddPlatformAuthentication(builder.Configuration);
builder.Services.AddPlatformAuthorization(builder.Configuration);       // enforce only, no manifest (D13)
builder.AddPlatformJobs<SalesDbContext>("sales", jobs => jobs
    .Add<PurgeMessagesJob, PurgeMessagesInput>(SalesJobs.PurgeMessages));

var app = builder.Build();
if (args.Contains("--migrate")) { await app.Services.MigrateJobStorageAsync(); return; }
app.UsePlatformObservability();
app.UseGatewayForwardedHeaders();
app.MapServiceApiDocs("Sales jobs");
app.UsePlatformAuthentication();
app.MapGet("/health", ...).AllowAnonymous();
app.MapPlatformReadiness();
app.MapJobManagementEndpoints("sales", SalesPermissions.JobsView, SalesPermissions.JobsManage);
app.VerifyEveryEndpointRequiresAPermission();
app.Run();
```

Architecture tests (`Solution.ArchitectureTests`): only `BB.Jobs`, `BB.Jobs.OracleStorage`, `*.Worker` and their test projects may reference Hangfire; `*.Api`, `*.Application` and `*.Domain` must not.

---

## 6. The worker project

```
backend/Services/Sales/
  src/Sales.Worker/
    Sales.Worker.csproj        (Microsoft.NET.Sdk.Web; refs Sales.Application, Sales.Infrastructure, BB.Jobs)
    Program.cs
    Jobs/
      SalesJobs.cs             (definition constants: IDs, names, default schedules)
      PurgeMessagesJob.cs      (IJob<PurgeMessagesInput> → calls the use case)
    Properties/launchSettings.json   (http://localhost:5088)
    appsettings.json / appsettings.Development.json
  deploy/
    Dockerfile.worker
    helm/values.worker.yaml
  tests/Sales.Worker.Tests/    (job wiring, input mapping; the use case itself is tested in Sales.Application.Tests)
```

Rules:

- **Business logic is in `Sales.Application`.** Example for the pilot: `Sales.Application/Features/Maintenance/Commands/PurgeMessages/` (command + handler + validator) using a port implemented in `Sales.Infrastructure` (batched `ExecuteDeleteAsync` on `OUTBOX_MESSAGES` where `ProcessedAtUtc < cutoff`, and on `INBOX_MESSAGES` where `HandledAtUtc < cutoff`). Because the purge is identical in every service, the port implementation can live in `BB.Messaging` and each service's handler stays one line; the job and its definition stay per service.
- **Split `AddSalesInfrastructure`** into `AddSalesPersistence` (DbContext + interceptors, repositories, read stores, caching, clock, idempotency store, outbox **publisher**, audit client) and the API-only part (Kafka messaging and consumers). `Sales.Api` calls both; `Sales.Worker` calls only `AddSalesPersistence`. Same split in Inventory.
- `SalesPermissions` moves from `Sales.Api/Permissions` to a place both hosts can reference (`Sales.Application/Permissions` or `Sales.Contracts`); only the API calls `Declare` (D13). Same for realtime topic declarations: the worker writes realtime messages through the outbox but does not publish the topics manifest.
- `Sales.slnf` and `Company.sln` include `Sales.Worker` and its tests.

---

## 7. Job definitions, runs and progress

### Definition

| Field | Example | Notes |
|---|---|---|
| `Id` | `sales.messaging.purge` | Lower case, dot separated, starts with the service name. **Never renamed** once released (stored in runs and schedules) |
| `Name` / `NameAr`, `Description` / `DescriptionAr` | "Purge processed messages" / "حذف الرسائل المعالجة" | Shown in the UI |
| `Input` | `record PurgeMessagesInput(int OlderThanDays = 7, int BatchSize = 1000)` | Serialized as JSON; compatibility rules of EVENT-COMPATIBILITY.md apply (add optional fields only) |
| `Kind` | `Recurring` or `OnDemand` | A recurring definition can also be run on demand |
| `Cron`, `TimeZone` | `0 2 * * *`, `UTC` | Default from code, overridable per environment in `Jobs:Definitions:<id>:Cron` / `:TimeZone`; default time zone `Jobs:TimeZone` (UTC) |
| `Retries` | 3 | Hangfire `AutomaticRetry` per definition; after the last attempt the run stays **Failed** |
| `AllowConcurrent` | `false` | When false, the dispatcher runs through `IJobLock` with the definition ID; a run that finds it held ends as **Skipped** |
| `Timeout` | 30 min | The dispatcher cancels the token after it; the run fails with a timeout reason |
| `Queue` | `default` | `critical` reserved; each worker processes `critical, default` |
| `ManualRun` | `true` | Whether operators may run it now / at a time |

### Run identity and states

- **Run ID** = the Hangfire job ID (string). In React the identity is the pair **(service, runId)**.
- **Operation ID** (GUID) is created when the run is created and kept across retries and requeues; handlers that need exactly-once business effects use it as their idempotency key.
- Trigger: `Recurring`, `Manual`, `Scheduled` (manual with a future time), `Requested` (API, D14), `Retry` (manual requeue).

| Our state | Hangfire state |
|---|---|
| `Scheduled` | Scheduled |
| `Queued` | Enqueued, Awaiting |
| `Running` | Processing |
| `Succeeded` | Succeeded |
| `Skipped` | Succeeded with the "skipped: already running" result |
| `Failed` | Failed |
| `Cancelled` | Deleted |

### Tables (service schema, EF migrations of the service)

`JOB_RUNS`: `RUN_ID` (PK, varchar2 64), `DEFINITION_ID`, `TRIGGER`, `STATE`, `OPERATION_ID`, `INPUT_JSON` (≤ 4,000 chars, never secrets), `REQUESTED_BY` (user ID or null), `CREATED_AT_UTC`, `SCHEDULED_FOR_UTC`, `STARTED_AT_UTC`, `FINISHED_AT_UTC`, `ATTEMPT`, `SERVER_NAME`, `PROGRESS_STEP`, `PROGRESS_DONE`, `PROGRESS_TOTAL`, `PROGRESS_AT_UTC`, `ERROR_ID`, `ERROR_MESSAGE` (sanitized, ≤ 1,000), `TRACE_ID`, `UPDATED_AT_UTC`. Indexes: `(DEFINITION_ID, CREATED_AT_UTC)`, `(STATE, CREATED_AT_UTC)`, `(OPERATION_ID)` (PR 9 review R2: an interrupted submission looks its run up by operation ID).

`JOB_RUN_EVENTS`: `ID`, `RUN_ID`, `AT_UTC`, `STATE`, `ATTEMPT`, `REASON`, `ERROR_ID`. One row per state change (the attempt history in the UI).

`JOB_SCHEDULES`: `DEFINITION_ID` (PK), `PAUSED`, `CHANGED_BY`, `CHANGED_AT_UTC`.

`JOB_SUBMISSIONS` (PR 9 review R2, §8): `ID` (PK, GUID: the key of the Hangfire marker and the audit entry's ID), `CALLER`, `CALLER_NAME`, `ACTION` (`StartRun` / `Retry` / `Cancel`), `REQUEST_KEY_HASH` (SHA-256 of the `Idempotency-Key`), `FINGERPRINT` (SHA-256 of action, target and body), `TARGET` (definition ID or run ID), `DEFINITION_ID`, `OPERATION_ID` (chosen before dispatch), `REQUEST_JSON` (a start's input and run-at time), `TRACE_ID`, `STATE` (`Pending` / `Accepted` / `Rejected`), `RUN_ID`, `RESULT_STATUS` / `RESULT_CODE` / `RESULT_DETAIL` (a rejection), `CREATED_AT_UTC`, `COMPLETED_AT_UTC`. Unique `(CALLER, ACTION, REQUEST_KEY_HASH)`; index `(STATE, CREATED_AT_UTC)`. Finished rows are deleted after `Jobs:Submissions:Retention` (7 days).

Writes come from `JobHistoryStateFilter` when Hangfire applies a state, **inside Hangfire's own Oracle commit** (PR 9 review R3): the filter queues the write with `OracleWriteOnlyTransaction.AddCommand` (an extension of the vendored storage), which runs it on Hangfire's connection and transaction after the job's `HF_JOB` row is locked. The history therefore commits or rolls back with the state it describes. A history write that fails there is undone to a savepoint and the run ID goes into the Hangfire set `bb-jobs:history-repair` in the same commit: a broken history never blocks or repeats a job, and the run is marked for repair. `JobHistoryReconciler` (hosted, every worker pod, `Jobs:History:ReconcileInterval` 30 s, `ReconcileBatchSize` 100) takes marked runs, reads the committed job from Hangfire (state history and the `Jobs.Attempt` parameter) and fixes the row and its events under the same `HF_JOB` row lock, idempotently: the attempt is Hangfire's, not counted again, and attempts with no recorded events are rebuilt from Hangfire's state history (an automatic retry's Failed-then-Scheduled pair is one Failed event). Storage that is not the Oracle fork, or history in another database, falls back to a separate write (two tries) plus the same repair mark.

#### History and Hangfire (PR 9 review R3)

Hangfire is the source of truth for a run's state; `JOB_RUNS` / `JOB_RUN_EVENTS` are its readable projection. They are written in the same commit, and anything that still diverges (a failed history write, a row whose job Hangfire no longer has) is repaired from Hangfire by the reconciler, never the other way round.

Retention: `<service>.jobs.history-purge` (daily, batched) deletes **finished** runs (Succeeded, Skipped, Failed, Cancelled) that finished longer than `Jobs:History:Days` (90) ago, with their events. A Scheduled, Queued or Running run is never purged for its age, so a run scheduled up to 366 days ahead stays visible and cancellable (PR 9 review R3). Before purging, the job reconciles unfinished rows untouched for `Days` with Hangfire: a row whose job Hangfire still has is brought up to date (and kept if still unfinished), one Hangfire no longer has is deleted.

### Progress

`await context.ReportProgressAsync(step: "outbox", done: 4000, total: 12000)`: updates the run row at most every 2 s (and always at the end of a batch). `total` is optional; the UI shows a bar when it is known and a counter otherwise. Resumable jobs commit their checkpoint together with the batch's business changes (same `IUnitOfWork`).

---

## 8. Management API (every worker)

All routes are under **`/jobs/{service}`** in the worker (the BFF forwards `/api/jobs/sales/...` → `/jobs/sales/...`). A request whose `{service}` is not the worker's own name gets 404. One OpenAPI document describes them all, so one generated TS client serves every service. Errors are RFC 7807 problem details.

| Route | Permission | Behaviour |
|---|---|---|
| `GET /jobs/{service}/summary` | View | Counts: running, queued, scheduled, failed (current), succeeded and failed in the last 24 h; live Hangfire servers; `observedAtUtc` |
| `GET /jobs/{service}/definitions` | View | Every definition: ID, names, description, kind, cron, time zone, paused, next run, last run (ID, state, finished at), input fields (name, type, default, required), and the actions the caller may take |
| `GET /jobs/{service}/definitions/{id}` | View | One definition with the same fields |
| `POST /jobs/{service}/definitions/{id}/runs` | Manage | Body `{ input?, runAtUtc? }`. Validates the input against the definition. **202** `{ runId, statusUrl }`. Requires `Idempotency-Key` (same key → same run, also after a lost response or a worker restart: see "Operator actions" below) |
| `POST /jobs/{service}/definitions/{id}/pause` / `resume` | Manage | Recurring only (409 otherwise). 204 once the flag in `JOB_SCHEDULES` and Hangfire's recurring job agree: the definition's schedule row is locked, the flag and the audit entry saved, Hangfire changed, then all of it commits (§12 "Pause and resume") |
| `GET /jobs/{service}/runs` | View | Paging (`page`, `pageSize` ≤ 100) and filters `definitionId`, `state` (multi), `fromUtc`, `toUtc`, `trigger`. Newest first |
| `GET /jobs/{service}/runs/{runId}` | View | Run row + events (attempt history) + progress + `errorId` / sanitized message / `traceId`. Never a stack trace |
| `POST /jobs/{service}/runs/{runId}/retry` | Manage | Failed or Cancelled only (409 otherwise): Hangfire requeue; same run ID and operation ID. 202. `Idempotency-Key` required |
| `POST /jobs/{service}/runs/{runId}/cancel` | Manage | Scheduled, Queued or Running (409 otherwise). A running job gets its token cancelled and stops at its next check. 202 |

Not in v1: change a cron, delete history, bulk actions (§15).

### Operator actions: recorded before dispatch, dispatched once (PR 9 review R2)

Run, run at, retry and cancel go through `JobSubmissionProcessor`. The HTTP idempotency filter (BB.Web) alone was not enough: it saves the response after the handler, so a pod that died after Hangfire took the job left nothing, and a replay after the claim expired created a second run with a new operation ID.

1. **Record.** After the 404 and input checks, the action is committed to `JOB_SUBMISSIONS` (§7) with the caller, action, target, request fingerprint, trace ID and, for a start, the operation ID the run will get. Same caller + action + key with another fingerprint: **422** `idempotency.key-reused`. Already finished: its answer again (202 with the same run ID, or the same 409/404).
2. **Lock.** The row is locked (`SELECT … FOR UPDATE NOWAIT` in its own transaction). Busy (another request, or the reconciler of another pod): **409** `idempotency.in-progress` with `Retry-After: 1`, the same answer the HTTP filter gives.
3. **Reconcile, then dispatch.** Before creating anything, an earlier attempt is looked for: Hangfire's marker hash `bb-jobs:submission:{id}` (written by `JobSubmissionStateFilter` in the transaction that commits the job's state, so it exists exactly when Hangfire accepted the action; expires after 30 days), then for a start a `JOB_RUNS` row with the submission's operation ID that Hangfire still has (or that already ran). Found: that run, nothing dispatched. Not found: the action is handed to Hangfire inside the marker's scope (retry and cancel re-check the run's state rules first).
4. **Complete.** The row moves to `Accepted` (run ID) or `Rejected` (status, code, reason) **in the same transaction as its audit entry** (§11), and commits. If that commit fails after Hangfire accepted the action, the operator still gets the 202 and the row stays pending.

A pending submission is finished by the replay of its key or by `JobSubmissionReconciler` (a hosted service on every worker pod, every `Jobs:Submissions:ReconcileInterval` = 30 s, rows older than `ReconcileAfter` = 10 s, `ReconcileBatchSize` = 50), the same way: the row lock and the marker mean nothing is dispatched twice. A recorded action that never reached Hangfire is carried out by the reconciler (the operator asked for it). Pause and resume need none of this: their `JOB_SCHEDULES` change and audit entry already commit together.

Known edge: the row lock lives in the request's Oracle session. If that session's connection were lost while the request still ran (not a pod death, which ends the session), another pod could take the lock before the first dispatch and, finding no marker yet, dispatch a second time. Hangfire's own transaction cannot hold our row lock, so this window cannot be closed without moving the marker check into the storage.

---

## 9. Web.Bff

### Routes (`ReverseProxy` in appsettings)

Per worker, the same three routes as every service:

| Route | Match | Cluster | Transform |
|---|---|---|---|
| `jobs-sales` | `/api/jobs/sales/{**catch-all}` | `sales-worker` | `PathRemovePrefix /api` |
| `jobs-sales-openapi` | `/api/jobs/sales/openapi/{**catch-all}` | `sales-worker` | `PathRemovePrefix /api/jobs/sales` |
| `jobs-sales-swagger` (Development) | `/api/jobs/sales/swagger/{**catch-all}` | `sales-worker` | `PathRemovePrefix /api/jobs/sales` |

Clusters: `sales-worker` → `http://sales-worker:8080/` (Development: `http://localhost:5088/`). Add "Sales jobs" to the gateway Swagger UI.

### Overview endpoint (BFF-native)

`GET /api/jobs/overview` (`Web.Bff/Jobs/JobsOverviewEndpoints.cs`):

- Config `Jobs:Workers`: list of `{ Service, Cluster, ViewPermission, Name, NameAr }`.
- Keeps only the services whose `ViewPermission` the user has (the BFF already holds the permission snapshot).
- Calls `GET /jobs/{service}/summary` on every remaining worker **concurrently**, with the user's access token (the same token the proxy attaches), a 3 s timeout each, and the platform resilience defaults.
- Returns `[{ service, name, nameAr, status: "ok" | "unavailable" | "forbidden", summary? }]`. A failed or slow worker is `unavailable` with no exception to the browser; it is logged at Warning. A worker that refuses the token (401/403) is `forbidden` (J6).
- Also used by the frontend to know which services have jobs (no hard-coded list in React).

---

## 10. Frontend: the Jobs module

`frontend/src/modules/jobs` (via `npm run generate:module`), placed in the **Administration** group after Audit. Orval: one `jobs` client from `${bffUrl}/api/jobs/sales/openapi/v1.json` (paths `/jobs/{service}/...`, base URL `/api`), plus a small hand-written hook for `/api/jobs/overview`.

| Screen | Route | Content |
|---|---|---|
| Overview | `/jobs` | One card per visible service: running, queued, failed now, failed/succeeded in 24 h, servers; an **Unavailable** badge when the worker did not answer. Click → service page |
| Service | `/jobs/:service` | Tabs **Definitions** and **Runs** |
| Definitions tab | | Table: name, kind, schedule (cron in words + time zone), next run, last run state, paused. Actions (Manage only): **Run now**, **Run at…**, **Pause**/**Resume**. "Run" opens a form built from the definition's input fields |
| Runs tab | | Table with filters (definition, state, trigger, time range), paging, state chips, progress bar |
| Run details | `/jobs/:service/runs/:runId` | State timeline (events and attempts), progress, input, requested by, error message with a copyable **error id** (and trace id), actions **Retry** / **Cancel** when allowed |

- Polling with React Query `refetchInterval: 5000` only while the tab is visible; details poll only while the run is not final.
- Buttons hidden without `<Service>.Jobs.Manage`; the server still enforces it.
- Every POST sends an `Idempotency-Key` generated once per user action.
- All text in English and Arabic (RTL), as the other modules.

---

## 11. Security, permissions and audit

- Permissions per service, declared by the API (D13): `Sales.Jobs.View` ("View background jobs" / "عرض المهام الخلفية"), `Sales.Jobs.Manage` ("Manage background jobs" / "إدارة المهام الخلفية"); same for Inventory.
- The worker authenticates every request (`AddPlatformAuthentication`) and checks the permission per endpoint; `VerifyEveryEndpointRequiresAPermission()` runs at start.
- The worker is reachable only inside the cluster (no ingress); the browser reaches it only through `Web.Bff`.
- Operator actions (run, run at, pause, resume, retry, cancel) are audited through `Platform.Audit.Client` (actor, service, definition, run ID, action, outcome), in the same outbox transaction as the `JOB_SCHEDULES` change where there is one. Since PR 9 review R2, run, run at, retry and cancel record actor, action, target and correlation ID in `JOB_SUBMISSIONS` **before** dispatch, and their audit entry is written in the transaction that completes the submission (§8 "Operator actions"), under the submission's ID (`AuditRecorder.Record(..., entryId, actor, correlationId)`), with the operator as actor and the request's trace ID even when the reconciler writes it later. So an accepted action has exactly one audit entry: a failed audit write leaves the submission pending, and the replay or the reconciler completes it without dispatching again. Delivery to the Audit service is the outbox (at least once) and Audit stores a record under its entry ID, so a redelivery never makes a second record. Rejections found before the submission (unknown definition or run, invalid input, manual run disabled) are audited at once, as before.
- The worker's in-progress answer (`409`, `codes: ["idempotency.in-progress"]`, `Retry-After`) is not a refusal: the React actions keep their `Idempotency-Key`, wait `Retry-After` and send the same request again (§10, `idempotentActionOptions` in `shared/api/idempotency.ts`); any other 4xx ends the action and the next press gets a new key.
- Job input is validated against the definition (type, range) before anything is enqueued. Inputs and error messages shown to users never contain secrets or stack traces; full details are in the logs under the error id.
- Jobs run without a user. When a run was started by an operator, `REQUESTED_BY` is recorded; the job's business writes are attributed to a system actor `job:<definitionId>` (audit `ActorType = System`).

---

## 12. Many pods, upgrades and failure behaviour

| Topic | Rule |
|---|---|
| Replicas | 2+ per worker. Hangfire distributes work through the storage; every replica registers the same recurring IDs (idempotent `AddOrUpdate`) |
| Overlap | `AllowConcurrent = false` (default for recurring) → `IJobLock` per definition ID; the second run ends as **Skipped** |
| At-least-once | A pod killed mid-run → the job is picked up again after Hangfire's invisibility timeout. Jobs must be idempotent: batches with checkpoints, business effects keyed by the operation ID |
| Shutdown | `ShutdownTimeout` 30 s; Kubernetes `terminationGracePeriodSeconds` 45 s; jobs check the token between batches |
| Rolling upgrade | Storage holds only `JobDispatcher.RunAsync(string, string, ...)` (D7). Definition IDs are never renamed; a removed definition makes its queued runs fail with "unknown definition" (no retry); input changes are additive |
| Oracle down | Readiness fails (`AddPlatformDatabaseReadiness`); Hangfire stops fetching; nothing is lost |
| Worker down | The API keeps working; the overview shows the service as unavailable; recurring occurrences missed while every replica was down run once when one comes back (Hangfire's misfire behaviour; documented per job if a job must not catch up) |
| Pause and resume | `JOB_SCHEDULES` holds the decision; Hangfire's recurring job follows it. Every change to Hangfire's recurring job for a definition happens while its `JOB_SCHEDULES` row is locked (`SELECT … FOR UPDATE WAIT 30`, the row created unpaused on first use): the operator's pause/resume and each pod's sync (at start, then every `Jobs:Server:ScheduleSyncInterval` = 1 min) read the flag under that lock and apply it before committing. A sync that overlaps a pause either finishes first (the pause then wins) or waits and applies the paused flag. A sync interrupted halfway is redone by the next round. As a last guard the dispatcher skips a recurring occurrence created after its definition was paused (result `skipped: paused`, state Skipped); occurrences queued before the pause still run (PR 9 review R3) |
| Logs | Every run is a `BackgroundRun`: own trace, `labels.job = <definitionId>`, `labels.job_run_id`, one error log with an error id per failure |
| Metrics | `jobs_runs_total{service,definition,outcome}`, `jobs_run_duration_seconds{service,definition}`, `jobs_queued{service}`, `jobs_failed_current{service}`, `jobs_servers{service}`; Grafana panel and alerts in METRICS.md ("failed runs > 0 for 15 min", "no live server for 5 min", "recurring job did not succeed in 2 × its interval") |

---

## 13. Deployment and local run

- **Image:** `Services/Sales/deploy/Dockerfile.worker` (same base and user as the API's Dockerfile).
- **Helm:** a second release of the shared chart: `helm upgrade --install sales-worker deploy/helm/platform-service -f Services/Sales/deploy/helm/values.worker.yaml`. `migrations.enabled: true` runs `Sales.Worker --migrate` as its pre-install/pre-upgrade Job (the `HF_` objects); no ingress; same secrets as the API for the connection string, Redis and Kafka (outbox publisher). The API release still runs the EF migrations, which now include `JOB_*` and must run first (§15 for ordering).
- **docker-compose.multipod.yml:** `sales-worker` with 2 replicas, same environment as `sales-api`.
- **Local:** `Sales.Worker` on `http://localhost:5088` (`Inventory.Worker` on `http://localhost:5072`); BFF `appsettings.Development.json` clusters point there; HOW-TO-RUN.md and README updated; architecture diagram gets the workers.
- **CI:** builds and tests the new projects (they are in `Company.sln`). The Oracle-backed suites (`BB.Jobs.OracleStorage.Tests`, `BB.Jobs.Tests`, `BB.Messaging.Tests`, `Sales.IntegrationTests`) run in the `backend-oracle` job against a disposable Oracle Free service container, which fails when any of their tests skips (PR 9 review R4).

---

## 14. Phases and deliverables

Each phase ends with build + tests green, an "As built" section added under the phase in this document, and a commit on `feature/background-jobs`.

### Phase J0: This plan

Done when this document is reviewed and committed.

### Phase J1: Provider spike

- The checklist of §4 on the local Oracle 23ai with `SALES` and `INVENTORY`.
- **Done when:** results recorded in this document; provider and version pinned in `Directory.Packages.props` (or the fallback chosen and this plan updated).

#### As built (phase J1, 2026-12-10)

Spike: a throwaway console app (`backend/Tests/BB.Jobs.Spike`, never committed, deleted) that started Hangfire servers as
separate processes on the local Oracle 23ai Free (`FREEPDB1`) with `SchemaName` = `SALES` / `INVENTORY`, `TablePrefix`
= `HF_`, and drove every scenario from an orchestrator process. Spike settings: `QueuePollInterval` 1 s,
`InvisibilityTimeout` 45 s, `SlidingInvisibilityTimeout` 10 s, `DistributedLockTimeout` 30 s, `SchedulePollingInterval`
1 s, `CancellationCheckInterval` 1 s, 5 workers per server. All `HF_` objects were dropped afterwards, so the later phases
start from `HF_`-free schemas (J2's tests use their own random prefixes and drop them too).

**Run 1, published `DevDad.Hangfire.Oracle` 1.0.4: fails.** Install, schema placement, isolation, fire-and-forget all
passed, but `OracleStorageConnection.GetFirstByLowestScoreFromSet` binds `:from` and `:to`, which are Oracle reserved
words: **ORA-01745 on every call** (reproduced with plain ODP.NET; `:fromScore`/`:toScore` work). Hangfire 1.8 calls that
method on every poll of the **DelayedJobScheduler** and the **RecurringJobScheduler** (the provider does not offer the
batched variant), so no delayed job, no retry and no recurring job is ever enqueued. Still present on upstream `main`
(2026-11-21). Item 5 and the recurring part of item 3 fail.

**Run 2, the same v1.0.4 source compiled inside the spike with the one-line fix: every item passes.**

| §4 item | Result (run 2, fixed source) |
|---|---|
| 1. Objects only in the configured schema, `HF_` prefix | **Pass.** 11 tables, 9 sequences, 31 indexes per schema, all with `HF_` in the name (indexes and constraints are `PK_HF_*`, `IX_HF_*`, `UX_HF_*`, so they *contain* `HF_` rather than start with it), plus 7 system LOB segments (`SYS_LOB*`/`SYS_IL*`) for the NCLOB columns. Nothing created in any other owner (`ALL_OBJECTS` by creation time) |
| 2. Two schemas isolated | **Pass.** Job 1 in `SALES` and job 1 in `INVENTORY` ran only on their own schema's server; `Servers()` and recurring jobs listed per schema only; the same lock name held in `SALES` did not block `INVENTORY`, but did block a second `SALES` owner |
| 3. Two processes, one schema | **Pass.** 50 fire-and-forget jobs ran 50 times (25/25 across the two processes, no duplicates). A recurring job (`*/10 * * * * *`) registered by both processes: 7 occurrences in 72 s, one job per occurrence, each run once |
| 4. Locks and kill -9 | **Pass.** A held lock blocks other owners; after the holder process was killed the lock was acquired 26.5 s later (lease 30 s). A job running on a killed process was picked up by the other process 43 s after the kill (`InvisibilityTimeout` 45 s) and succeeded; recurring kept firing on the survivor (max gap 30 s = the lease of Hangfire's scheduler lock). A 70 s job was **not** duplicated although it ran longer than the 45 s invisibility timeout (sliding renewal works) |
| 5. Delayed, retries, requeue, delete | **Pass.** Scheduled +8 s ran after 8.3 s; `AutomaticRetry(Attempts = 2)` gave 3 attempts then `Failed`; `Requeue()` of a failed job ran it again with the same job ID → `Succeeded`; a deleted scheduled job never ran (`Deleted`) |
| 6. Cancellation on delete | **Pass.** `Delete()` of a processing job cancelled its `CancellationToken` 0.1 s later (watcher interval 1 s); state `Deleted`, not restarted elsewhere |
| 7. 1,000 jobs, 2 servers × 5 workers | **Pass.** Enqueue of 1,000 (4 client threads) 9.4 s; all executed 15 s after the first enqueue (~69 jobs/s), 515/485 per server, no duplicates. Server logs: **no ORA- errors, no deadlocks**; the only WARN/ERROR lines were the intentionally failing jobs. Polling load was not measured inside Oracle (the schema users have no `V$` access); by construction each idle worker thread runs one `SELECT ... FOR UPDATE SKIP LOCKED` block per `QueuePollInterval`, each server one delayed and one recurring poll per `SchedulePollingInterval`, plus a heartbeat (30 s), counter aggregation (5 min) and expired-record cleanup (30 min, under a lock) |
| 8. License, frameworks, dependencies, source, release | MIT; `net8.0` + `net10.0`; Oracle 19c+. Depends on `Hangfire.Core` ≥ 1.8.24, `Oracle.ManagedDataAccess.Core` ≥ 23.26.300 (resolves to our pinned **23.26.400**), `Dapper` 2.1.79, `Newtonsoft.Json` 13.0.3; with our central pins `System.Security.Cryptography.Pkcs` resolves to 10.0.16; `dotnet list package --vulnerable` clean. Source on GitHub (`wouternijenhuis/Hangfire.Storage.Oracle`), single maintainer, 1.0.4 released 2026-08-27, last push 2026-12-01. One open issue (#11, schema split on 1.0.3, fixed in 1.0.4: install worked here) |
| 9. Schema install and upgrade | Versioned and idempotent: `OracleSchemaManager.EnsureSchemaCreated(connection, prefix, schema, timeout)` (public; also what `PrepareSchemaIfNecessary` calls) creates what is missing, migrates a 1.0.3 schema in place, records version **2** in `HF_HASH` (`schema:version`) and verifies the result (0.5–0.8 s first time, 0.4 s when present). `OracleSchemaManager.TablesExist(...)` and `GetSchemaVersion(...)` exist for readiness checks. Upstream's upgrade rule: stop the workers, run one instance with the install, then start the rest, which is exactly `Sales.Worker --migrate` as a pre-upgrade Job. `DropSchema` and `Uninstall.sql` delete data: never use them as a rollback |

Versions pinned in `backend/Directory.Packages.props` (not referenced by any project yet): `Hangfire.Core` 1.8.25,
`Hangfire.AspNetCore` 1.8.25 (released 2026-08-28; the spike ran on Hangfire.Core 1.8.25), `Dapper` 2.1.79 (for
`BB.Jobs.OracleStorage`). `DevDad.Hangfire.Oracle` is **not** pinned.

What J2 and J3 must know (status after J2 in brackets):

- **Create `BB.Jobs.OracleStorage`** from DevDad tag `v1.0.4` (commit `6cb2b8c`) with the fix (see §14 J2), and add a regression test for it. [Done in J2, with 25 more bugs fixed and a full test suite.]
- **Timeouts:** the defaults (`InvisibilityTimeout` 30 min, `DistributedLockTimeout` 10 min) mean a pod killed mid-run delays its job by up to 30 min, and a scheduler lock held by a killed pod blocks delayed and recurring scheduling for up to 10 min. Use the values in §4 "Configuration". `DistributedLockTimeout` is the lease, not the wait; the wait is what Hangfire passes to `AcquireDistributedLock`.
- **Missing tables:** with `PrepareSchemaIfNecessary = false` and no `HF_` tables the storage constructs fine and fails at first use with ORA-00942. The worker's readiness should check `OracleSchemaManager.TablesExist` and the schema version.
- **Session schema and pool:** on every connection open the provider runs `ALTER SESSION SET CURRENT_SCHEMA = <SchemaName>`. Keep `SchemaName` equal to the connecting user (our case) so the session change is a no-op. [J2 removed the `ALTER SESSION`: every table is now qualified with the schema. The pool settings below still apply.] It also adds pool settings to the connection string when absent (`Min Pool Size` 5, `Max Pool Size` 100, `Connection Lifetime` 120 s, statement cache 50). That makes it a separate ODP.NET pool from EF's, with ≥ 5 idle sessions per worker pod: set them explicitly in `Jobs:Storage`.
- Serializer: `SetDataCompatibilityLevel(Version_180)`, `UseSimpleAssemblyNameTypeSerializer()`, `UseRecommendedSerializerSettings()` worked. Job IDs are numbers from `HF_JOB_SEQ` (strings in Hangfire's API), so the same run ID can exist in two services, as §7 already assumes ((service, runId)).
- Cron with seconds (6 fields) works; the production definitions use 5 fields.
- Hangfire logging went to the console for the spike; J3 should bridge Hangfire's `LogProvider` to `Microsoft.Extensions.Logging` (`Hangfire.AspNetCore` does this through `AddHangfire`).

### Phase J2: Oracle storage fork, hardened and tested

- `BB.Jobs.OracleStorage`: vendor the DevDad `v1.0.4` source (commit `6cb2b8c`) with its embedded `Install.sql` /
  `Uninstall.sql` and `LICENSE`, namespace `Hangfire.Oracle.Core` kept, and a `README.md` with the origin, every change
  against upstream and the rule for returning to the package.
- Review the whole fork against Hangfire.SqlServer 1.8 (reserved-word binds, schema/prefix SQL, commit atomicity,
  session isolation, UTC, NCLOB, NUMBER mapping, locks, expiration, counters, monitoring, heartbeats, cancellation,
  leaks, Unicode, sequences, several servers) and fix every bug; implement the Hangfire 1.8 storage features it lacks.
- `backend/Tests/BB.Jobs.OracleStorage.Tests` against real Oracle covering every storage method and four end-to-end
  scenarios; isolated random prefixes, cleanup.
- **Done when:** every test passes, the full suite passes three times in a row, the solution builds and
  `dotnet list package --vulnerable` is clean.

#### As built (phase J2, 2026-12-10)

Projects (all in `Company.sln`):

- `backend/BuildingBlocks/BB.Jobs.OracleStorage`: the fork. [README.md](../../backend/BuildingBlocks/BB.Jobs.OracleStorage/README.md)
  is the authoritative list of changes (26 bugs, the 1.8 features, schema version 3, the rule for returning to the
  package).
- `backend/Tests/BB.Jobs.OracleStorage.Tests`: 75 tests, all against Oracle. Each test (or test class) works on its own
  random table prefix `T<5 chars>_` in the user's schema and drops it afterwards; no test ever touches `HF_`. The tests
  run only when `COMPANY_ORACLE_TEST_CONNECTION` is set (skipped otherwise, like the other Oracle tests of the repo;
  CI sets both in its `backend-oracle` job since PR 9 review R4);
  the schema-isolation test also needs `COMPANY_ORACLE_TEST_CONNECTION_2` (a second user). Test collections run
  sequentially (`xunit.runner.json`).
- `backend/Tests/BB.Jobs.OracleStorage.Tests.Host`: a one-server console host that the "kill a server mid-job" test
  starts as a child process (`dotnet exec` with the test assembly's runtime config) and kills.
- `Directory.Packages.props`: `Newtonsoft.Json` 13.0.4 pinned centrally (Hangfire.Core asks for 11.0.1, which has
  GHSA-5crp-9r3c-p9vr, high).

Bugs fixed (details and fixes in the README, numbered the same):

1. Reserved-word binds (`:from`/`:to` → ORA-01745, the J1 bug; `:limit`/`:offset`): every bind is `p`-prefixed.
2. Lock timeouts were not `DistributedLockTimeoutException` (schedulers errored and backed off with two servers).
3. Locks not reentrant per connection.
4. Lock leases on the application clock (clock skew could steal a live lock); now the database clock.
5. Lock renewal timer and `Dispose` raced on one long-held connection.
6. Lock resource column 100 characters (widened to 255, longer names hashed).
7. `UseDbmsLock` mode unsafe (no schema in the name, leaked on failed release, needs a grant we lack): removed.
8. `ALTER SESSION SET CURRENT_SCHEMA` on every open (leaked into the pool, extra round trip): tables are qualified.
9. `UseUtcTime = false` mixed local and UTC; `DateTime.Kind` unspecified: UTC only.
10. State reasons over 100 characters failed the commit (ORA-12899): cut to 99.
11. Lists oldest first and `TrimList` kept the wrong end: newest first.
12. `GetRangeFromSet` ignored the score.
13. A missing hash came back empty instead of `null`.
14. `Heartbeat` of a removed server did not throw `BackgroundServerGoneException`.
15. Non-numeric job ids threw `FormatException`.
16. No `ParametersSnapshot` / `InvocationData`, arguments stored twice, `Job.Queue` lost.
17. Case-sensitive state data.
18. Long and non-Latin values not bound as NCLOB.
19. `MERGE` upserts failed with ORA-00001 under concurrency; duplicate job parameters possible (unique index added).
20. `SERVER.ID` 100 characters (200 now).
21. Fetch ignored queue order; `FETCHED_AT` on the application clock.
22. State data serialized with the application's settings; a deadlock (ORA-00060) failed the commit (now rolled back
    and run again).
23. Monitoring: graphs from state rows (and mismatched hourly keys), mixed enqueued/fetched lists, wrong `EnqueuedAt`,
    job details without parameters and throwing on unloadable jobs, wrong list orders and dates, uncapped counts.
24. Expiration: warnings on every busy run, queue rows of expired jobs left behind, crashed lock rows never removed.
25. Counter aggregation: ORA-00001 / deadlocks with two servers; one `MERGE` per row.
26. `SlidingInvisibilityTimeout >= InvisibilityTimeout` accepted.

Hangfire 1.8 features implemented (all advertised through `HasFeature`): `ExtendedApi`, `Job.Queue`,
`ProcessesInsteadOfComponents` (aggregator and expiration manager as storage-wide `IBackgroundProcess`),
`Connection.GetUtcDateTime`, `Connection.BatchedGetFirstByLowest`, `Connection.GetSetContains`,
`Connection.LimitedGetSetCount`, `Transaction.AcquireDistributedLock`, `Transaction.CreateJob`,
`Transaction.SetJobParameter`, `TransactionalAcknowledge` (`Transaction.RemoveFromQueue` for our fetched jobs),
`Monitoring.AwaitingJobs`, `Monitoring.DeletedStateGraphs`; plus `AddRangeToSet`, `RemoveSet`, every `Expire*` /
`Persist*`, the Awaiting and Retries statistics and `LinearizableReads`.

Coverage (Hangfire functionality → tests → result):

| Functionality | Tests (class: test) | Result |
|---|---|---|
| Connection: job create/read (`CreateExpiredJob`, `GetJobData` with parameters, queue, UTC times, load errors, unknown and non-numeric ids) | StorageConnection: `CreateExpiredJob_and_GetJobData_round_trip_job_parameters_queue_and_times`, `CreateExpiredJob_sets_the_expiration_from_the_given_timespan`, `GetJobData_returns_null_for_unknown_and_non_numeric_ids`, `GetJobData_reports_a_load_exception_for_an_unknown_type` | Pass ×3 |
| Connection: job parameters (insert, overwrite, null, > 4,000 chars Arabic, 16 concurrent writers → one row) | StorageConnection: `SetJobParameter_inserts_overwrites_and_accepts_null_and_large_unicode_values`, `SetJobParameter_from_many_threads_keeps_one_row` | Pass ×3 |
| Connection: `GetStateData` (current state, reason cut, case-insensitive data) | StorageConnection: `GetStateData_returns_the_current_state_with_case_insensitive_data` | Pass ×3 |
| Connection: `FetchNextJob` (queue order, token, invisibility, requeue, dispose, remove, 8 concurrent fetchers) | StorageConnection: `FetchNextJob_takes_queues_in_the_given_order_and_honours_the_token`, `A_fetched_job_is_invisible_until_requeued_or_disposed_and_gone_after_removal`, `Concurrent_fetchers_never_get_the_same_job` | Pass ×3 |
| Connection: distributed locks (reentrant, exclusive, timeout type, > 255-char names, released on dispose, lease renewal, takeover of an expired lease) | StorageConnection: `AcquireDistributedLock_is_reentrant_on_one_connection_and_exclusive_across_connections`, `AcquireDistributedLock_accepts_resource_names_longer_than_the_column`, `Disposing_the_connection_releases_its_locks`, `A_lock_lease_is_renewed_while_held_and_taken_over_after_it_expires` | Pass ×3 |
| Connection: servers (`AnnounceServer` with a 186-character id, `Heartbeat`, `RemoveServer`, `RemoveTimedOutServers`, gone server) | StorageConnection: `Servers_are_announced_heartbeated_removed_and_timed_out` | Pass ×3 |
| Connection: sets (`GetAllItemsFromSet`, lowest score single and batched, `GetSetCount` single and limited, `GetSetContains`, `GetRangeFromSet`, `GetSetTtl`) — includes the J1 ORA-01745 regression | StorageConnection: `Set_reads_cover_items_scores_ranges_counts_contains_and_ttl` | Pass ×3 |
| Connection: hashes, lists, counters, `GetUtcDateTime`, `CreateWriteTransaction`, feature flags | StorageConnection: `Hash_reads_cover_entries_values_counts_and_ttl`, `List_reads_are_newest_first`, `GetCounter_sums_raw_and_aggregated_rows`, `GetUtcDateTime_is_the_database_utc_clock`, `CreateWriteTransaction_returns_an_oracle_transaction`, `Storage_advertises_the_hangfire_18_features` | Pass ×3 |
| Transaction: job (`ExpireJob`, `PersistJob`, `SetJobState`, `AddJobState`, reason cut, Unicode state data) | WriteOnlyTransaction: `ExpireJob_and_PersistJob_set_and_clear_the_expiration`, `SetJobState_sets_the_current_state_and_AddJobState_only_adds_history`, `State_reasons_are_cut_to_the_column_and_state_data_keeps_unicode` | Pass ×3 |
| Transaction: `AddToQueue`, counters (±, with/without expiry) | WriteOnlyTransaction: `AddToQueue_makes_the_job_fetchable`, `Counters_increment_and_decrement_with_and_without_expiration` | Pass ×3 |
| Transaction: sets (`AddToSet` with score, `AddRangeToSet`, `RemoveFromSet`, `RemoveSet`), hashes (`SetRangeInHash`, `RemoveHash`), lists (`InsertToList`, `RemoveFromList`, `TrimList`), every `Expire*` / `Persist*` | WriteOnlyTransaction: `Set_writes_add_update_score_remove_range_and_whole_set`, `Hash_writes_upsert_and_remove`, `List_writes_insert_remove_every_occurrence_and_trim_newest_first`, `Set_hash_and_list_expiration_and_persistence` | Pass ×3 |
| Transaction: `CreateJob`, `SetJobParameter` (written only by the commit) | WriteOnlyTransaction: `CreateJob_and_SetJobParameter_are_written_by_the_commit` | Pass ×3 |
| Transaction: commit atomicity (a failing 4th command leaves nothing), rollback on dispose, commit twice | WriteOnlyTransaction: `A_failing_command_rolls_back_every_command_of_the_commit`, `Disposing_without_commit_applies_nothing_and_releases_the_locks`, `Commit_twice_is_rejected` | Pass ×3 |
| Transaction: deadlock victim (real ORA-00060) rolled back and run again | WriteOnlyTransaction: `A_commit_chosen_as_deadlock_victim_is_rolled_back_and_run_again` | Pass ×3 |
| Transaction: `AcquireDistributedLock` (held until commit, reentrant with the connection), `RemoveFromQueue` (transactional acknowledge, failed commit keeps the job queued, no requeue after) | WriteOnlyTransaction: `AcquireDistributedLock_holds_until_commit_and_is_reentrant_with_the_connection`, `RemoveFromQueue_acknowledges_the_fetched_job_with_the_commit` | Pass ×3 |
| Monitoring: `GetStatistics` (every field, raw + aggregated counters) | MonitoringApi: `GetStatistics_counts_states_counters_sets_servers_and_queues` | Pass ×3 |
| Monitoring: Processing / Scheduled / Succeeded / Failed / Deleted lists and counts (paging, order, DTO fields), dashboard cap, unloadable jobs | MonitoringApi: `State_lists_page_order_and_fill_their_dtos`, `Counts_and_pages_are_capped_by_the_dashboard_limit`, `Jobs_that_cannot_be_loaded_are_listed_with_their_load_exception` | Pass ×3 |
| Monitoring: `Queues`, `EnqueuedJobs`, `FetchedJobs`, `EnqueuedCount`, `FetchedCount` | MonitoringApi: `Queue_lists_split_waiting_and_fetched_rows_in_queue_order` | Pass ×3 |
| Monitoring: `AwaitingJobs`, `AwaitingCount` (parent state) | MonitoringApi: `Awaiting_jobs_are_listed_with_their_parent_state` | Pass ×3 |
| Monitoring: `JobDetails`, `Servers`, the six timelines (daily and hourly succeeded / failed / deleted) | MonitoringApi: `JobDetails_has_parameters_history_newest_first_and_times`, `Servers_lists_every_announced_server`, `Timelines_read_the_daily_and_hourly_stats_counters` | Pass ×3 |
| Components: expiration manager (every table, batches of 3, queue rows, cascades, crashed locks, busy lock skipped) | Component: `Expiration_manager_removes_expired_rows_of_every_table_and_keeps_the_rest`, `Expiration_manager_skips_quietly_while_another_server_holds_its_lock` | Pass ×3 |
| Components: counter aggregator (per key, batches of 10, totals, longest expiry, Arabic key; two servers at once) | Component: `Counter_aggregator_merges_rows_per_key_keeps_totals_and_the_longest_expiration`, `Counter_aggregators_on_two_servers_never_lose_or_double_count`, `Storage_wide_processes_are_the_aggregator_and_the_expiration_manager` | Pass ×3 |
| E2E 1: fire-and-forget, delayed, recurring (cron with time zone `Asia/Riyadh`, update, `TriggerJob`, `RemoveIfExists`, a seconds cron fired by the scheduler) | Scenario1: `Fire_and_forget_jobs_run_once_and_succeed`, `Delayed_jobs_wait_for_their_time_then_run`, `Recurring_jobs_keep_their_time_zone_update_trigger_and_remove`, `The_recurring_scheduler_fires_a_seconds_cron_on_schedule` | Pass ×3 |
| E2E 2: continuations (awaiting state, `OnlyOnSucceededState`, `OnAnyFinishedState`), retries with delays, `Requeue`, delete of scheduled / enqueued / processing (token fires), `DisableConcurrentExecution` across two servers | Scenario2: `Continuations_wait_in_awaiting_state_and_follow_their_options`, `Automatic_retries_wait_their_delay_and_then_succeed`, `A_failed_job_runs_again_after_Requeue`, `Deleting_scheduled_enqueued_and_processing_jobs_stops_them`, `DisableConcurrentExecution_never_overlaps_runs_across_workers_and_servers` | Pass ×3 |
| E2E 3: queue order and foreign queues, job parameters (client filter + later), custom state filter writing in the state transaction, expiration of finished jobs, arguments > 12,000 chars, Arabic and emoji arguments | Scenario3: `A_server_takes_its_queues_in_order_and_ignores_other_queues`, `Job_parameters_set_at_creation_and_later_reach_the_job`, `A_custom_state_filter_sees_every_state_and_writes_in_the_state_transaction`, `Finished_jobs_expire_and_are_removed_by_the_expiration_manager`, `Large_and_Arabic_arguments_reach_the_job_unchanged` | Pass ×3 |
| E2E 4: two servers on one schema (200 jobs, no duplicates, both servers used); two schemas with the same prefix isolated (jobs, servers, locks) | Scenario4: `Two_servers_on_one_schema_run_every_job_exactly_once`, `Two_schemas_are_isolated_even_with_the_same_prefix` | Pass ×3 |
| E2E 4: a server process killed mid-job (recovered by another server after the 10 s invisibility timeout, not before); a 12 s job with a 4 s invisibility timeout and 1 s sliding renewal not taken twice | Scenario4: `A_job_of_a_killed_server_is_recovered_after_the_invisibility_timeout`, `A_long_job_keeps_its_fetch_alive_beyond_the_invisibility_timeout` | Pass ×3 |
| E2E 4: graceful shutdown (a short job finishes within `StopTimeout`; a long job is cancelled, requeued and finished by the next server) | Scenario4: `Graceful_shutdown_lets_a_short_job_finish_before_the_server_leaves`, `Graceful_shutdown_cancels_a_long_job_requeues_it_and_another_server_finishes_it` | Pass ×3 |
| E2E 4: stress 1,200 jobs on 2 servers × 10 workers (each once, queue empty, counters right) | Scenario4: `Stress_1200_jobs_on_two_servers` | Pass ×3 |
| E2E 4: idempotent install (three installs + two storages: same objects, version 3); upgrade of a 1.0.3 schema with data (columns widened, duplicate parameters merged, unique index, old payload readable and runnable) | Scenario4: `The_schema_install_is_idempotent`, `A_103_schema_with_data_is_upgraded_in_place` | Pass ×3 |

Results (2026-12-10, Oracle 23ai Free in Docker, one developer laptop): three full runs in a row on the final code,
**75 passed, 0 failed, 0 skipped** each time (2.52, 2.44 and 2.44 minutes). The stress test enqueued 1,200 jobs in
about 2.5 s and finished them all in 12.5–14.0 s. An earlier series found one flaky assertion (a delayed job may start
up to one second early because Hangfire scores scheduled jobs in whole seconds); the test now allows that, and the series
was repeated from the start. `dotnet build backend/Company.sln -c Release`: 0 warnings, 0 errors. A Debug build of the
whole solution only fails while the service APIs run from their Debug `bin` folders (file locks), not on code.
`dotnet list package --vulnerable --include-transitive`: no vulnerable packages. No `HF_` objects were created in
either schema, and no `T?????_` test objects were left behind.

Not supported, and why:

- `UseDbmsLock = true`: unsafe as written (bug 7) and our users have no `DBMS_LOCK` grant; `Validate()` rejects it.
- `UseUtcTime = false`: Hangfire itself works in UTC; mixing produced wrong expirations (bug 9); `Validate()` rejects it.
- `Transaction.RemoveFromQueue` for fetched jobs that are not ours (another storage or queue provider): throws
  `NotSupportedException`; Hangfire never does this when it relies on the feature flag.
- Not tested: Oracle versions other than 23ai Free (the SQL is 19c-compatible: `FETCH FIRST`, `SKIP LOCKED`,
  `SYS.ODCINUMBERLIST`); a real network partition between a pod and Oracle (only process kill); the Hangfire Dashboard
  (out of scope, §16).

Notes for J3:

- Call `OracleStorageOptions.Validate()` (now public) in `BB.Jobs`'s options validation at startup; the §4 values pass
  (`SlidingInvisibilityTimeout` 1 min < `InvisibilityTimeout` 5 min). Leave `UseUtcTime` and `UseDbmsLock` at their
  defaults.
- Serializer: `SetDataCompatibilityLevel(Version_180)`, `UseSimpleAssemblyNameTypeSerializer()`,
  `UseRecommendedSerializerSettings()` (what the tests use).
- Hangfire's own job expiration (§4, 7 days) is `JobStorage.JobExpirationTimeout` on the storage instance.
- `--migrate`: `OracleSchemaManager.EnsureSchemaCreated(connection, "HF_", schema, timeout)` installs or upgrades to
  version 3 and is idempotent. Readiness: `OracleSchemaManager.GetSchemaVersion(connection, "HF_", schema) ==
  OracleSchemaManager.CurrentSchemaVersion`.
- The storage no longer changes the session schema; it still adds `Min Pool Size` 5, `Max Pool Size` 100,
  `Connection Lifetime` and the statement cache to the connection string when absent (J1 note): set them explicitly.
- A lock timeout is `DistributedLockTimeoutException` (our `DistributedLockAcquisitionException` derives from it):
  the overlap lock in `BB.Jobs` can catch Hangfire's type. Locks are reentrant per `IStorageConnection`.
- The storage-wide processes run on every server and coordinate with the locks `locks:expirationmanager` and
  `locks:counters:aggregate` (intervals `JobExpirationCheckInterval` 30 min, `CounterAggregationInterval` 5 min).
- The architecture test "Hangfire only in `BB.Jobs`, `BB.Jobs.OracleStorage` and `*.Worker`" must also allow
  `BB.Jobs.OracleStorage.Tests` and `BB.Jobs.OracleStorage.Tests.Host`.
- A change to the fork needs a test in `BB.Jobs.OracleStorage.Tests` and a line in its README.
- Running the suite: set `COMPANY_ORACLE_TEST_CONNECTION` (and `_2` for the isolation test) and run
  `dotnet test backend/Tests/BB.Jobs.OracleStorage.Tests`; about 3–4 minutes.

### Phase J3: BB.Jobs core

- Use `BB.Jobs.OracleStorage` as built and tested in J2 (read the J2 "Notes for J3" first); no changes to the fork without a test in `BB.Jobs.OracleStorage.Tests` and a line in its README.
- `BB.Jobs` project: hosting (`AddPlatformJobs<TDbContext>`), Oracle storage options, `--migrate` of the `HF_` objects, definitions and registry, `JobDispatcher`, retry filter, overlap lock, `RecurringJobRegistrar`, `JobContext` and progress, history entities + state filter, history purge job, logs and metrics.
- `BB.Jobs.Tests`: dispatcher (unknown definition, input errors, skipped on lock, timeout, failure with error id), registrar (paused, removed definitions), state mapping. Integration tests against Oracle where the other building blocks have them.
- Architecture test: Hangfire referenced only by `BB.Jobs`, `BB.Jobs.OracleStorage`, `*.Worker` and the storage's test projects (`BB.Jobs.OracleStorage.Tests`, `.Tests.Host`).
- **Done when:** a test host runs a recurring, a delayed and a fire-and-forget job end to end on Oracle and `JOB_RUNS` shows them.

#### As built (phase J3, 2026-12-10)

Projects (both in `Company.sln`; CI runs `dotnet test Company.sln`, so no CI change; no solution filter needs them
until J4 adds `Sales.Worker` to `Sales.slnf`):

- `backend/BuildingBlocks/BB.Jobs` (namespace `BB.Jobs.*`), folders as in §5 except `Management/` (J5) and
  `Requests/` (later):
  - `Definitions/`: `IJob<TInput>`, `JobDefinition` (record: `Id`, `Name`/`NameAr`, `Description`/`DescriptionAr`,
    `Kind` OnDemand/Recurring, `Cron`, `TimeZone`, `Retries` 3, `RetryDelaysSeconds`, `AllowConcurrent` false,
    `Timeout` 30 min, `Queue` `default`/`critical`, `ManualRun`), `JobsBuilder.Add<TJob, TInput>(definition)` (the job
    class is scoped), `JobDefinitionRegistry`. The registry checks every definition at startup and reports all errors
    at once: id `<service>.<area>.<name>` (lower case, dashes, at most 100 characters, prefixed with the service), names,
    retries 0–10, delays, timeout, queue, a 5- or 6-field cron for recurring and none for on-demand, a known time zone, no
    duplicates, and no `Jobs:Definitions` override for an unknown id. `Jobs:Definitions:<id>:Cron|TimeZone` overrides the
    code's schedule; `Jobs:TimeZone` (default `UTC`) is the default time zone.
  - `Execution/`: `JobDispatcher.RunAsync(definitionId, inputJson, PerformContext?, CancellationToken)`, the one method
    Hangfire stores (`DispatcherJob.Create`). It runs every job inside a `BackgroundRun` (own trace, scope label `job`,
    `job_run_id` scope field) and deserialises and validates the input (`System.Text.Json` web defaults +
    DataAnnotations; at most 4,000 characters). Non-concurrent definitions run through `IJobLock` (`EfJobLock`, wait
    zero); a run that does not get the lock ends as **Skipped** (a Succeeded Hangfire state with the result
    `JobDispatcher.SkippedResult`). It enforces the definition's timeout with a linked token (→ `JobTimeoutException`)
    and logs a failure once with an error id (`BackgroundRun.Fail`, next step "retried automatically (retry n of m)" or
    "no automatic retry is left"). The id and a safe message travel to the history on the exception (`Exception.Data`)
    and, for a retry, through `JobFailureHandoff` (retry filter → history filter by job id; Hangfire's election
    `CustomData` is null for a worker's state change, found on Oracle). A cancel (Hangfire's token) is not a failure.
    `JobContext.ReportProgressAsync(step, done, total, flush)` is throttled to `Jobs:History:ProgressInterval` (2 s) and
    flushed at the end. `JobContext.Detached(...)` lets a test or a use case run a job without Hangfire.
    `DefinitionRetryFilter` replaces Hangfire's global `AutomaticRetry(10)`: per definition `Attempts = Retries`, its
    delays, `Fail` when exceeded, never for `UnknownJobDefinitionException` / `JobInputException`; jobs that are not the
    dispatcher's get no retry. `JobRunCreationFilter` gives every run an `OperationId` and a trigger.
  - `Scheduling/`: `RecurringJobRegistrar` (hosted service; at start, retried every `RegistrationRetryDelay` until it
    works): `AddOrUpdate` for every recurring definition not paused in `JOB_SCHEDULES`, removal of every other id in
    the `recurring-jobs` set (paused, removed, or now on-demand), an Error log naming missing `JOB_LOCK` rows.
    `IJobScheduler` (`Enqueue`, `Schedule`, `Retry` from Failed/Cancelled, `Cancel` from Scheduled/Queued/Running), all
    by run id = Hangfire job id, with `JobRunRequest(Trigger, RequestedBy, OperationId)` as the seam J5 calls.
  - `History/`: `JobRun`, `JobRunEvent`, `JobSchedule` + `ApplyJobHistory()` (EF configurations for `JOB_RUNS`,
    `JOB_RUN_EVENTS`, `JOB_SCHEDULES`: §7 columns, enums as strings, UTC conversions, `INPUT_JSON` NCLOB, indexes
    `IX_JOB_RUNS_DEFINITION`, `IX_JOB_RUNS_STATE`, `IX_JOB_RUN_EVENTS_RUN`). `JobStateMapper` (Scheduled → Scheduled,
    Enqueued/Awaiting → Queued, Processing → Running, Succeeded → Succeeded or Skipped, Failed → Failed, Deleted →
    Cancelled). `JobHistoryStateFilter` (last filter, `IApplyStateFilter`) upserts the run and adds one event per state;
    it counts attempts in the job parameter `Jobs.Attempt`, writes "Retry attempt n of m: <safe message>" on retries, and
    never throws (one retry, then an Error log with an error id). `JobHistoryPurgeJob` is the
    `<service>.jobs.history-purge` definition, registered by `AddPlatformJobs` for every worker (daily
    `Jobs:History:PurgeCron` 02:30, keeps `Jobs:History:Days` 90, batches of 1,000, progress "runs"). A run that is not
    final is kept until its last update is also older than the cutoff.
  - `Hosting/`: `AddPlatformJobs<TDbContext>(serviceName, configure)` on `IHostApplicationBuilder`; `JobsOptions`
    (`Jobs:Storage|Server|History|TimeZone|Definitions`, checked at start by `JobsOptionsValidator`, which calls
    `OracleStorageOptions.Validate()`); the storage (`OracleStorage` on `ConnectionStrings:<Service>Db` or
    `Jobs:Storage:ConnectionStringName`, the schema = `Jobs:Storage:SchemaName` or the connection's user, prefix `HF_`,
    the §4 values, `PrepareSchemaIfNecessary` off, `JobExpirationTimeout` 7 days, and `Min Pool Size` 1 / `Max Pool
    Size` 20 / `Connection Lifetime` 120 s set explicitly); the Hangfire 1.8 serializer settings; Hangfire's logs through
    `Microsoft.Extensions.Logging` (Hangfire.AspNetCore's provider); job activation from DI scopes; a server on
    `critical` + `default` (`Jobs:Server`: 5 workers, polling 5 s, cancellation check 5 s, stop 15 s, shutdown 30 s; the
    host's shutdown timeout is raised to cover it); `IServiceProvider.MigrateJobStorageAsync()` for `--migrate`
    (`OracleSchemaManager.EnsureSchemaCreated`, idempotent, logs the version before and after); the readiness check
    `jobs-storage` (tag `ready`; Unhealthy until the `HF_` schema is at `CurrentSchemaVersion`, "Run the worker with
    --migrate"). `PlatformJobs`: `HistoryPurgeId`, `LockNames`, `DefaultConnectionStringName`.
  - `Metrics/`: meter `Company.Jobs` — `company.jobs.runs` (counter; `service`, `definition`, `outcome` =
    succeeded|skipped|failed|timeout|cancelled), `company.jobs.run.duration` (histogram, s), and the gauges
    `company.jobs.queued`, `company.jobs.failed.current`, `company.jobs.servers` (sampled from the monitoring API every
    `StatisticsInterval` 15 s; one warning per outage).
  - `BB.Observability.LogFields.JobRunId` (`job_run_id`) added.
- `backend/Tests/BB.Jobs.Tests`: 62 tests. Unit tests (no database): dispatcher (success with
  progress and log scopes, unknown definition with an error id, invalid inputs, skipped when the lock is held
  elsewhere or ran recently, the lock used only for non-concurrent definitions, timeout, safe failure messages,
  cancellation not a failure, own trace), registrar (registers non-paused, pause/resume, removes stale and on-demand
  ids, missing locks, cron override), definitions and registry rules, state mapping, retry policy, failure hand-off,
  `JobContext` throttling, input JSON, and hosting (§4 storage values, connection/schema/pool, filters and the
  Hangfire→ILogger bridge, services/readiness/shutdown time, options validation, metrics). 10 Oracle tests on a real
  worker host (`Oracle/JobsOnOracleTests`, run when `COMPANY_ORACLE_TEST_CONNECTION` is set, each on its own
  `J<5 chars>_` prefix for the Hangfire objects and the four JOB tables, dropped afterwards): **the "done when"
  scenario** (a recurring job every 2 s through the real `JOB_LOCK`, a fire-and-forget job and a job delayed by 3 s,
  with triggers, states, events, progress, trace, server, operation id and requester checked in `JOB_RUNS` /
  `JOB_RUN_EVENTS`), automatic retry with an error id and no exception detail in the history, Failed after retries
  then an operator retry, unknown definition and bad input failed at once without retries, Skipped through
  `JOB_LOCK`, timeout, operator cancel of a running job, paused recurring definition not registered, history purge in
  batches, `--migrate` + readiness (Unhealthy before, Healthy after, idempotent, nothing left after the drop).
  Results: BB.Jobs.Tests 62/62 on Oracle, three runs in a row (about 45 s each); BB.Jobs.OracleStorage.Tests 75/75 (fork unchanged);
  Solution.ArchitectureTests 94/94; `dotnet build backend/Company.sln -c Release` 0 warnings, 0 errors;
  `dotnet list package --vulnerable --include-transitive` clean for all 82 projects.
- `Solution.ArchitectureTests/HangfireRulesTests.cs`: only `BB.Jobs`, `BB.Jobs.OracleStorage`, `*.Worker`,
  `BB.Jobs.Tests`, `BB.Jobs.OracleStorage.Tests` and `.Tests.Host` may reference a `Hangfire.*` package or the fork
  (csproj text, found on disk); no product assembly outside them compiles against Hangfire; `*.Api`, `*.Application`
  and `*.Domain` reference neither Hangfire nor `BB.Jobs` (csproj text and assembly references).

Deviations from the plan, and why:

- Metric names are `company.jobs.*` (Prometheus `company_jobs_runs_total`, ...) instead of `jobs_*` in §12, following
  [METRICS.md](../reference/METRICS.md): every meter of the repo is `Company.*` with `company.` instruments.
- `BB.Jobs` does not reference `BB.Web`, `Platform.Authorization.Client` or `Platform.Audit.Client` yet: they serve
  only the management endpoints (J5), which add them.
- `AddPlatformJobs` extends `IHostApplicationBuilder` (works for `WebApplicationBuilder` and test hosts).
- There is no "migrate at start" option. Like the APIs, a worker migrates when run with `--migrate`, and in Development
  its `Program.cs` calls `MigrateJobStorageAsync()` before `Run()` (J4).
- `AllowConcurrent` defaults to **false** for every definition (safer with several pods); a definition that may overlap
  says so. Every non-concurrent definition, and the purge job, needs a `JOB_LOCK` row.
- History writes are not in Hangfire's transaction: the state filter writes through the service's DbContext (its own
  connection) while Hangfire applies the state, retries once, and logs on failure. A history row can therefore show a
  state Hangfire then rolls back (rare: Hangfire's own commit failing); the next state change corrects it.
- The attempt number is counted by BB.Jobs (`Jobs.Attempt` job parameter, written in Hangfire's transaction when the
  run starts), not taken from Hangfire's `RetryCount`, so an operator retry of a Failed run counts as the next attempt.
- A delayed run or an automatic retry goes **Scheduled → Running** in `JOB_RUN_EVENTS`, without Queued: Hangfire
  1.8's delayed scheduler puts a due job straight into its queue on this storage (no Enqueued state is applied, so no
  filter sees it). `JOB_RUNS` therefore shows Scheduled until a worker takes the run; the UI (J7) can show "due" for a
  Scheduled run whose `SCHEDULED_FOR_UTC` has passed. Operator retries (`IJobScheduler.Retry`) do go through Queued.
- The table prefix `HF_` is fixed (`JobStorageSettings.HangfireTablePrefix`); the property that changes it is internal
  and exists only for the tests' isolated prefixes.

Notes for J4:

- `SalesDbContext` must apply `modelBuilder.ApplyJobHistory()` and `new JobLockConfiguration(PlatformJobs.LockNames("sales",
  definitions))` (the definitions are code constants, e.g. a `SalesJobs` class); the EF migration then creates the
  three tables and seeds `JOB_LOCK`. Because `ApplyJobHistory` lives in `BB.Jobs`, `Sales.Infrastructure` references
  `BB.Jobs` (allowed by the architecture test: only `*.Api`, `*.Application`, `*.Domain` may not), or the worker
  owns a derived context — decide in J4; `Sales.Api` must not reference `BB.Jobs`.
- `Program.cs`: `builder.AddPlatformJobs<SalesDbContext>("sales", jobs => jobs.Add<...>(...))`;
  `if (args.Contains("--migrate")) { <EF migrate>; await app.Services.MigrateJobStorageAsync(); return; }`; in
  Development call both before `Run()`. Map `MapPlatformReadiness()` so `jobs-storage` is checked.
- Connection string: `ConnectionStrings:SalesDb` (from `PlatformJobs.DefaultConnectionStringName("sales")`). The
  storage has its own pool (`Min` 1, `Max` 20) on top of EF's: size the database sessions for both per pod.
- The registrar logs `Recurring job <id> registered: <cron> (<zone>)` per definition and an Error if a `JOB_LOCK` row
  is missing; check both in the first local run.
- The seams for J5: `IJobScheduler` (+ `JobRunRequest`), `JobDefinitionRegistry` (list/describe), `JobSchedule`
  (`Change(paused, by, at)`, then a new sync: `RecurringJobRegistrar.SyncAsync`, internal today, gets a public
  entry point in J5), and `JOB_RUNS` /
  `JOB_RUN_EVENTS` for reads. `JOB_REQUESTS` is not built.
- Tests that start and dispose several worker hosts in one process (e.g. `WebApplicationFactory` in
  `Sales.Worker` tests) must reset Hangfire's static log provider after each host (`LogProvider.SetCurrentLogProvider(null)`,
  as `BB.Jobs.Tests`' `HangfireLogs.Reset()` does); otherwise Hangfire logs through the disposed host's logger factory
  and throws `ObjectDisposedException`.
- Running the tests: set `COMPANY_ORACLE_TEST_CONNECTION` and run `dotnet test backend/Tests/BB.Jobs.Tests`; each Oracle
  test works on its own `J<5 chars>_` prefix (Hangfire objects and the four JOB tables) and drops it.

### Phase J4: Sales.Worker and the pilot job

- Split `AddSalesInfrastructure` (§6); move `SalesPermissions` and add `Sales.Jobs.View` / `Sales.Jobs.Manage` to the manifest.
- EF migration in Sales for `JOB_RUNS`, `JOB_RUN_EVENTS`, `JOB_SCHEDULES`.
- `PurgeMessages` use case in `Sales.Application` (+ tests) and the purge port; `sales.messaging.purge` job (daily 02:00 UTC); `sales.jobs.history-purge`.
- `Sales.Worker` project, Dockerfile, Helm values, compose entry, launch settings, solution and filter entries.
- **Done when:** the worker starts locally and in compose with 2 replicas, the recurring job runs once per occurrence, processed outbox/inbox rows older than the cutoff are gone, and logs/metrics show the run.

#### As built (phase J4, 2026-12-10)

Built:

- **Registration split.** `AddSalesInfrastructure` is now `AddSalesPersistence(configuration).AddSalesKafkaConsumers()`.
  - `AddSalesPersistence` is used by both hosts. It covers the DbContext and its interceptors, repositories, read
    stores, caching, the clock, idempotency, audit, the purge port, and the Kafka *producer* with the outbox publisher.
    The outbox publisher needs the producer, so the producer is not API-only.
  - `AddSalesKafkaConsumers` is API-only: `InventoryWarehouseEventsConsumer`.
  - Sales.Api registers the same services as before. Only the order of its hosted services changed.
- **Permissions.**
  - The codes are constants in `Sales.Application/Permissions/SalesPermissions.cs`, which both hosts reference.
    `Sales.Jobs.View` and `Sales.Jobs.Manage` are new.
  - The declaration (EN/AR names and descriptions) stays in the API as `Sales.Api/Permissions/SalesPermissionManifest`.
    The worker calls `AddPlatformAuthorization` without declaring anything, so it publishes no manifest (D13).
  - `frontend/src/modules/sales/permissions.ts` gained `jobs.view` / `jobs.manage`.
  - `SalesRealtimeTopics` moved to `Sales.Infrastructure/Realtime`.
  - `Platform.Notification.Client` gained `AddPlatformRealtimeNotifier` (registry and notifier, no topic-manifest
    publisher). The worker needs `IRealtimeNotifier` for the shared handlers. `AddPlatformRealtime` = that + the
    manifest publisher.
- **Job history in SALES.**
  - `SalesDbContext` applies `ApplyJobHistory()` and `JobLockConfiguration(SalesJobs.LockNames)`.
  - Migration `20261210130307_AddJobHistory` creates `JOB_LOCK`, `JOB_RUNS`, `JOB_RUN_EVENTS` and `JOB_SCHEDULES` and
    seeds the lock rows `sales.messaging.purge` and `sales.jobs.history-purge`. Sales had no `JOB_LOCK` table before.
- **Purge use case.**
  - `BB.Application.Messaging.IMessagePurge` (port).
  - `BB.Messaging.Retention.EfMessagePurge<TDbContext>`, registered with `AddMessagePurge<TDbContext>()`. It deletes in
    batches with `ExecuteDeleteAsync`, oldest first: published outbox rows (`PROCESSED_AT_UTC` set and before the
    cutoff), then inbox rows handled before the cutoff. A context without the entity returns 0.
  - `Sales.Application/Features/Maintenance/Commands/PurgeMessages`: command `(OlderThanDays = 7, BatchSize = 1000)`,
    validator (days 1–3650, batch 1–10,000) and handler. The handler loops over batches until a batch comes back
    short, reports progress after every batch (step `outbox` / `inbox`) and checks the token between batches.
- **Jobs.**
  - `Sales.Infrastructure/Jobs/SalesJobs.cs` defines `sales.messaging.purge` (recurring `0 2 * * *` UTC, 3 retries,
    1 h timeout, EN/AR names and descriptions). `sales.jobs.history-purge` comes from BB.Jobs (`30 2 * * *`).
  - `Sales.Worker/Jobs/PurgeMessagesJob` binds `PurgeMessagesInput(OlderThanDays, BatchSize)`; its DataAnnotations
    ranges equal the command's. It runs the handler, reports progress (flushing at the end of each step), throws
    `JobInputException` (no retry) on invalid input, and logs the counts.
- **`Sales.Worker`** (Web SDK, http://localhost:5088):
  - `SalesWorkerHost.AddSalesWorker` registers observability, application, persistence, authentication, authorization
    (permission cache, no manifest), the realtime notifier and `AddPlatformJobs<SalesDbContext>("sales", ...)`.
  - `UseSalesWorker` maps `/health`, `/health/ready` (Oracle, permission cache, `jobs-storage`) and `/metrics`, and
    runs `VerifyEveryEndpointRequiresAPermission`.
  - `Program.cs`: `--migrate` runs the SALES EF migration and then `MigrateJobStorageAsync`, and exits. Development
    runs both on start.
  - Config: `appsettings.json` (Kafka `ClientId` `sales-worker`, `Jobs:TimeZone` UTC, history 90 days) and
    `appsettings.Development.json`.
- **Deploy.**
  - `Services/Sales/deploy/Dockerfile.worker`.
  - `deploy/helm/values.worker.yaml`: 2 fixed replicas, no autoscaling, own Secret and Kafka user,
    `terminationGracePeriodSeconds: 45`. The chart gained the `terminationGracePeriodSeconds` value (default 30) and
    its README a row for the worker.
  - KafkaUser `sales-worker` in `deploy/kafka/kafka-users.yaml`: write audit and realtime, read the permission
    snapshot, group prefix `sales-worker-`.
  - `sales-worker` in `docker-compose.multipod.yml` with `deploy.replicas: 2`.
  - CI image matrix entry.
  - `Company.sln` and `Sales.slnf` entries; `DeployRulesTests` now checks `values*.yaml`.
- **Tests.**
  - `Sales.Worker.Tests` (14):
    - the container is complete (ValidateOnBuild) and resolves the job;
    - definitions, and a cron override through config;
    - the `JOB_LOCK` seed rows equal `SalesJobs.LockNames`;
    - the worker's hosted services: the outbox publisher and the registrar, but no Kafka consumers, lag monitor or
      manifest publishers;
    - the endpoints pass the permission check;
    - input JSON defaults, ranges and mapping;
    - the job runs the use case with progress;
    - bad input gives `JobInputException`.
    - Each host resets Hangfire's log provider on dispose.
  - `Sales.Application.Tests` `PurgeMessagesCommandHandlerTests`: batches and progress, cutoff, invalid input,
    validator limits, cancellation between batches.
  - `Sales.ArchitectureTests` `JobBoundaryTests`: the manifest declares the four permissions with Arabic names, and
    building the SALES model loads no Hangfire assembly.
  - `BB.Messaging.Tests` `MessagePurgeTests`: SQLite, plus one Oracle test on its own tables.
- **Fork bug 27** (`BB.Jobs.OracleStorage` README):
  - Hangfire 1.8's `Worker` always calls `RemoveFromQueue()` after a state change, even when the transactional
    acknowledge already removed the row. The fork then logged "no longer owned" as a Warning on every run.
  - `FetchedJobContext.RemoveFromQueue` is now a no-op after a committed acknowledge. A new test in
    `WriteOnlyTransactionTests` covers both the quiet case and a really lost fetch.

Decisions:

- **Reference decision.** `Sales.Infrastructure` references `BB.Jobs`. The alternative, a worker-owned derived
  `DbContext`, would split the EF migration history of one schema (D11). `Sales.Api`, `Sales.Application` and
  `Sales.Domain` still reference neither Hangfire nor `BB.Jobs` directly (`HangfireRulesTests`).
  - The Hangfire DLLs now reach Sales.Api's output transitively but are never loaded: the job-history configuration
    only touches EF types (`JobBoundaryTests`).
  - Consequence: `SalesJobs` (the definitions) lives in `Sales.Infrastructure/Jobs`, not in the worker as §6 had it,
    because the DbContext seeds `JOB_LOCK` from it. The job classes (`IJob<T>`) stay in the worker.
- **Migration order in Helm (§15).** The worker's `--migrate` applies the SALES EF migrations and then `HF_*`, so its
  hook needs nothing from the API release and both steps are idempotent. The pipeline deploys `sales-api` first and
  `sales-worker` after it, one release at a time, so two migration Jobs never run against SALES at once. A worker on
  an older image than the API meets a schema it already knows (migrations stay backward compatible for one release,
  as for the API pods). There is no readiness wait for the tables and no umbrella release.
- **Fixed replica count for workers.** Two pods, no HPA: throughput is set by Hangfire's worker count, not by CPU.

Verification (Windows, local Oracle 23ai / Kafka / Redis / Elasticsearch, Release build, Development):

- First start: `HF_` migrated 0 → 3 and `AddJobHistory` applied. The registrar logged
  `Recurring job sales.jobs.history-purge registered: 30 2 * * * (UTC)` and
  `Recurring job sales.messaging.purge registered: 0 2 * * * (UTC)`, with no missing-`JOB_LOCK` error. `/health` was
  OK, `/health/ready` Healthy (Oracle, permission cache, `jobs-storage`), and `/metrics` showed `company_jobs_*`.
- Purge, on seeded rows (outbox: 2,500 published 10 days ago and 300 published 2 days ago; inbox: 1,200 / 200):
  - The first run deleted the 2,500 + 1,200 old rows in batches of 1,000.
  - It kept the 300 + 200 recent rows and the real rows (15 outbox, 19 inbox).
  - `JOB_RUNS` / `JOB_RUN_EVENTS` show Queued ("Triggered by recurring job scheduler") → Running → Succeeded, with
    progress per step. `JOB_LOCK.LAST_RUN_UTC` was updated.
- Two replicas (two processes on 5088/5089, both crons overridden to every minute):
  - First session: 8 occurrences × 2 definitions gave exactly 16 runs, no duplicates and no errors. All 16 ran on one
    process; the other was Ready and counted in `company_jobs_servers` = 2.
  - That session logged the bug 27 warning 16 times.
  - After the fork fix, a second session (one process with text logs, one with ECS): 9 occurrences × 2 = 18 runs,
    one each, split 9/9 between the two servers, with no Warning or Error.
  - The logs carry `labels.job` (`sales.messaging.purge`, `sales.jobs.history-purge`, and `jobs-recurring-registration`
    for the registrar) and `labels.job_run_id`.
- Compose (`docker-compose.multipod.yml`, image from `Dockerfile.worker`, Production, `deploy.replicas: 2`, both crons
  every minute through `Jobs__Definitions__<id>__Cron`):
  - Both containers were Ready (`/health/ready` 200 Healthy) and `company_jobs_servers` was 2.
  - 6 occurrences × 2 = 12 runs, one each, 9 on one replica and 3 on the other.
  - No Warning or Error except ASP.NET Data Protection's two start-up warnings. These are not specific to the worker:
    authentication starts Data Protection, and Sales.Api has no Redis key ring either.
  - A restart without the override registered the 02:00 / 02:30 schedules again.
- `dotnet build backend/Company.sln -c Release`: 0 warnings, 0 errors. `dotnet test Company.sln -c Release` with the Oracle test connection: 912 passed in 35 projects, 0 failed, 1 skipped (the existing two-user Oracle test). This includes Sales.Worker.Tests 14, Sales.Application.Tests 12, Sales.ArchitectureTests 14, Sales.IntegrationTests 11, BB.Jobs.Tests 62, BB.Jobs.OracleStorage.Tests 75, BB.Messaging.Tests 44, Platform.Notification.Client.Tests 19 and Solution.ArchitectureTests 94.
  `dotnet list package --vulnerable --include-transitive`: no vulnerable package in any of the 84 projects. Frontend
  `npm run typecheck` and the Sales module tests (17) pass.

Deviations:

- `SalesJobs` is in `Sales.Infrastructure/Jobs`, not `Sales.Worker` (see the reference decision).
- The worker has no OpenAPI/Swagger yet: it has no endpoints of its own until J5.
- The Kafka producer is registered by the persistence part, not the API-only part (the outbox publisher needs it).
- Sales.Api's hosted services start in a slightly different order (persistence first, then the consumers).
- The chart's grace period became a value, a small change outside the Sales folder.
- Compose verified with only `certs-init` and the two workers (`--no-deps`): the workers need Oracle, Kafka and
  Redis, but no other container until J5 adds endpoints that are called through Web.Bff.

Notes for J5:

- The worker already has authentication, the permission cache and `VerifyEveryEndpointRequiresAPermission`. Add
  `AddServiceApiDocs` / Swagger together with `MapJobManagementEndpoints`.
- Permission codes are `SalesPermissions.JobsView` / `JobsManage` in `Sales.Application.Permissions`. Sales.Api
  declares them; the worker must never declare a manifest.
- `PurgeMessagesInput` is the first input with DataAnnotations ranges. The run form (J7) can read them from the
  definition's input schema.
- `WorkerTestHost` in `Sales.Worker.Tests` builds the real host on an empty content root with in-memory config. Reuse
  it, or a `WebApplicationFactory`, for the endpoint tests, and keep the Hangfire log-provider reset.
- SQL on `JOB_RUNS`: `TRIGGER` is a reserved word in Oracle; quote it.

### Phase J5: Management API

- `MapJobManagementEndpoints` with every route of §8, idempotency, permission checks, audit, OpenAPI.
- Integration tests: permissions (401/403), 404 for another service, 409 rules, idempotent POSTs, paging and filters, run details without stack traces.
- **Done when:** every route works through Swagger on the worker.

#### As built (phase J5, 2026-12-10)

Built:

- **`BB.Jobs/Management`** (BB.Jobs now references BB.Web, Platform.Authorization.Client and Platform.Audit.Client):
  - `JobManagementEndpoints.MapJobManagementEndpoints(serviceName, viewPermission, managePermission)` maps the group
    `/jobs/{service}` (tag `Jobs`) and returns it. At map time it fails fast if the registry, the store, the permission
    checker, the idempotency store or `AuditRecorder` is missing, or if `serviceName` is not the one given to
    `AddPlatformJobs`. A group filter answers 404 (`jobs.service.not-found`) for any other `{service}`.
  - GETs need View **or** Manage; POSTs need Manage and `Idempotency-Key` (`WithIdempotency(required: true)`).
  - `JobManagementDtos.cs` (shapes below), `JobInputSchema` (input fields from a definition's input type, and strict
    input reading), `IJobManagementStore` / `EfJobManagementStore<TDbContext>` (queries on `JOB_RUNS`,
    `JOB_RUN_EVENTS`, `JOB_SCHEDULES`; pause flag and its audit entry in one `SaveChanges`), `JobRunStates` (the
    effective-state rule), `JobRunAttempts` (attempts from events).
  - `AddPlatformJobs` also registers the store, `IRecurringJobSync` (the registrar's sync, called after pause/resume)
    and sets `JsonNumberHandling.Strict` on the HTTP JSON options (no numbers as strings, also in OpenAPI).
  - `JobRunState`, `JobTrigger`, `JobKind` serialize by name (`JsonStringEnumConverter<T>` on the enums). `JobInput`
    also writes and reads enums in input by name.
- **`BB.Web`:** `WithIdempotency(required: true)` answers 400 "Idempotency-Key is required." without the header and
  marks the header required in OpenAPI. The default stays optional (create endpoints elsewhere are unchanged).
- **`Platform.Audit.Client`:** `AuditRecorder` (scoped) writes an `AuditEntryRecorded` through the same outbox and
  limits as the interceptor, for changes that are not an EF entity change (here: operator actions). The actor and
  correlation logic moved to `Capture/AuditContext` and is shared with the interceptor. The caller saves.
- **`Sales.Worker`:** `AddServiceApiDocs("Sales jobs", ...)`, `MapServiceApiDocs`,
  `MapJobManagementEndpoints(SalesJobs.Service, SalesPermissions.JobsView, SalesPermissions.JobsManage)`, then
  `VerifyEveryEndpointRequiresAPermission()`. Still no manifest.

Routes (all under `/jobs/{service}`, errors are RFC 7807 with a `codes` array, validation errors are
`ValidationProblemDetails` with `errors`):

| Route | Success | Errors |
|---|---|---|
| `GET /summary` | 200 `JobsSummaryDto` | 401, 403, 404 |
| `GET /definitions` | 200 `JobDefinitionDto[]` (registry order) | 401, 403, 404 |
| `GET /definitions/{id}` | 200 `JobDefinitionDto` | 404 `jobs.definition.not-found` |
| `POST /definitions/{id}/runs` | 202 `JobRunAcceptedDto`, `Location` = `statusUrl` | 400 `jobs.input.invalid` (errors `input` / `input.<field>`, `runAtUtc`), 400 no key, 409 `jobs.definition.manual-run-disabled`, 422 same key + other body |
| `POST /definitions/{id}/pause`, `/resume` | 204 (also when already in that state) | 409 `jobs.definition.not-recurring` |
| `GET /runs` | 200 `PagedResult<JobRunDto>` `{ items, totalCount, page, pageSize }` | 400 `jobs.runs.invalid-query` |
| `GET /runs/{runId}` | 200 `JobRunDetailsDto` | 404 `jobs.run.not-found` |
| `POST /runs/{runId}/retry` | 202 `JobRunAcceptedDto` (same run ID) | 409 `jobs.run.not-retryable` |
| `POST /runs/{runId}/cancel` | 202 `JobRunAcceptedDto` | 409 `jobs.run.not-cancellable` |

> Since ERROR-HANDLING-PLAN.md E3 the `jobs.*` codes above are numbered `JOB` codes (`VAL-JOB-…`, `BUS-JOB-…`; list in
> [ERROR-CATALOG.md](../reference/ERROR-CATALOG.md)), errors are RFC 9457 Problem Details through `ToProblem()`, and the
> run-at field key is `RunAtUtc`.

- `StartJobRunRequest { input?: object, runAtUtc?: date-time }`. No `runAtUtc` (or one within a minute) = run now
  (trigger `Manual`); a later one = `Scheduled` (at most 366 days ahead; past times are rejected). Run-at uses the
  same manual-run switch as run now.
- `GET /runs` query: `page` (default 1), `pageSize` (default 20, 1–100), `definitionId`, `state` (repeat for several),
  `trigger`, `fromUtc` (inclusive), `toUtc` (exclusive), on `CREATED_AT_UTC`. Order: created desc, run ID desc.
- **State rule:** a run stored as `Scheduled` whose `scheduledForUtc` has passed is shown and filtered as `Queued`
  (Hangfire's scheduler moves it within seconds; the UI must not show "scheduled" for a time in the past).
- DTOs:
  - `JobsSummaryDto { service, running, queued, scheduled, failed, succeededLast24Hours, failedLast24Hours, servers,
    observedAtUtc }`. `failed` = runs whose current state is Failed (not retried since); `servers` = live Hangfire servers.
  - `JobDefinitionDto { id, name, nameAr, description, descriptionAr, kind, cron, timeZone, manualRun,
    allowConcurrent, retries, timeoutSeconds, queue, paused, pausedBy, pausedAtUtc, nextRunAtUtc,
    lastRun { runId, state, createdAtUtc, finishedAtUtc }, inputFields[], actions { run, runAt, pause, resume } }`.
  - `JobInputFieldDto { name, type (integer|number|boolean|string|array|object), format (date-time|date|duration|uuid),
    required, nullable, default, minimum, maximum, minLength, maxLength, allowedValues }`. Ranges come from
    `[Range]`, `[StringLength]`, `[MinLength]`, `[MaxLength]`; enums list their names.
  - `JobRunDto { runId, definitionId, definitionName, definitionNameAr, trigger, state, operationId, requestedBy,
    createdAtUtc, scheduledForUtc, startedAtUtc, finishedAtUtc, attempt, progress { step, done, total, atUtc },
    errorId, errorMessage }`.
  - `JobRunDetailsDto` = the same + `maxAttempts, traceId, serverName, input, updatedAtUtc, events[] { atUtc, state,
    attempt, reason, errorId }, attempts[] { attempt, startedAtUtc, endedAtUtc, outcome, errorId, message },
    actions { retry, cancel }`. `errorMessage` is the safe message already stored by J3; no stack trace anywhere.
  - `actions` are what the caller may do now (permission + state), so the UI needs no rules of its own.
- **Input validation:** the body must be an object; unknown fields, `null` for a non-nullable field, missing required
  fields, wrong JSON types (strict: `"5"` is not a number, enums only by name) and DataAnnotations failures are
  400 with one entry per field. Missing fields take the input type's defaults.
- **Idempotency:** all five POSTs. The key is per user + method + path; the same key returns the first response
  (`Idempotent-Replayed: true`), so a repeated run-now gives the same run.
- **Audit (D-audit):** every operator action writes one entry through `AuditRecorder` (service `sales`, actor = the
  user, correlation = the trace):
  - accepted run → entity `JobRun` / run ID, `Created`, with `Action` (RunNow/RunAt), `Outcome` Accepted,
    `Definition`, `Trigger`, `RunAtUtc`, `Input`;
  - retry / cancel → `JobRun` `Updated` with `Action`, `Outcome`, `State` old → new;
  - pause / resume → `JobSchedule` / definition ID `Updated` with `Paused` old → new (or `Outcome` NoChange);
  - rejected requests (400 input, 409) → `Updated` on `JobDefinition` / `JobRun` / `JobSchedule` with
    `Outcome` Rejected and `Reason`.
  `JOB_RUNS.REQUESTED_BY` holds the user ID (`sub`) for manual, run-at and retried runs.

Tests:

- `BB.Jobs.Tests` +13 (75): `JobManagementTests` (4, input schema, due-state rule, attempts) and
  `Oracle/JobManagementApiTests` (9, on a real Oracle with a TestServer host, `JobsApiTestHost`): 401/403, View vs
  Manage, 404 for another service, missing key, every 409, idempotent run (same key → same run, one Hangfire job),
  input errors (each audited as Rejected), run-at then cancel/retry rules, a failed run with its safe message and
  error ID then retry keeping run ID and operation ID, cancel of a running job fires its token, pause/resume surviving
  a registrar sync, paging and every filter, due `Scheduled` shown as `Queued`, summary counts, one audit entry per
  action. The Hangfire log-provider reset is kept.
- `Sales.Worker.Tests` +3 (17): every route's permission, the OpenAPI document (10 paths and operation IDs, tag,
  required `Idempotency-Key`, 401/403/404 responses, integers typed as `integer`, enums as names, query parameters),
  Swagger UI, 401 without a token.
- `BB.Web.Tests` +1 (15): a required key refuses requests without one.
- Full `Company.sln` Release build: 0 warnings. `dotnet test Company.sln` with the Oracle connection: all green except
  `BB.Caching.Tests.RedisDownTests.Memory_still_caches_hits` and
  `BB.Observability.Tests.ElasticsearchUnavailableTests` (timing under the full parallel run; both pass on their own,
  code not touched by J5). `dotnet list package --vulnerable --include-transitive`: none.

Live run (2026-12-10; `dotnet run` of Identity, AuthZ, Web.Bff, Sales.Api, Sales.Worker on 5088 and the Vite
frontend; `admin` signed in through the login page, and the access token was taken from Web.Bff's
`POST /bff/auth/refresh`; curl straight to the worker):

- Without a token or with a bad one: 401 on every route. Swagger UI (`/swagger`) and `/openapi/v1.json` answer 200,
  with the 10 paths and operation IDs.
- `admin` alone: 403 everywhere, because Platform Administrator grants no business permission. The AuthZ catalog only
  got `Sales.Jobs.View` / `Sales.Jobs.Manage` once Sales.Api started and published its manifest. A Sales.Worker alone
  never declares them (D13).
- Temporary role "J5 jobs check" assigned to admin (deleted afterwards; then 403 again):
  - **View only:** `GET summary` / `definitions` 200, `POST .../runs` 403, and every `actions` flag false.
  - **View + Manage** (same token, about 3 s after the role change):
    - `summary` 200 (`succeededLast24Hours` 48, `servers` 1).
    - `definitions` 200: both definitions, with input fields and their ranges. The purge has `olderThanDays` 1–3650,
      default 7, and `batchSize` 1–10,000, default 1000.
    - `/jobs/inventory/summary` 404 `jobs.service.not-found`.
  - **Run now** `{olderThanDays: 7, batchSize: 500}` → 202 run 61. The same key again gave the same 202 and run 61.
    Polling showed `Queued`, then `Succeeded` about a second later, with progress step `inbox`. The details had 3
    events, 1 attempt, `requestedBy` = admin's `sub`, a trace ID, the input, no error and no stack trace.
  - **Rejected requests:**
    - Input with an unknown field, `olderThanDays: 0` and `batchSize: "5"` → 400 `jobs.input.invalid` with
      `input.extra`. Errors come back in stages (shape, then the first type error, then ranges), so this reply named
      only the unknown field.
    - No `Idempotency-Key` → 400.
    - `pageSize=500` → 400 `jobs.runs.invalid-query`.
  - **Run at** +1 h → 202 run 62 (`Scheduled`):
    - retry → 409 `jobs.run.not-retryable`;
    - cancel → 202, and cancel again → 409 `jobs.run.not-cancellable`;
    - retry → 202 with the same run 62 and the same operation ID; it ran to `Succeeded`.
    - Its events: Scheduled → Cancelled ("Cancelled by `<sub>`") → Queued ("Retried by `<sub>`") → Running →
      Succeeded.
  - **Pause** → 204: `paused` true, `pausedBy` admin, `nextRunAtUtc` null, actions `resume` only. **Resume** → 204:
    `nextRunAtUtc` back to 02:00 UTC.
  - `GET /runs?definitionId=…&state=Succeeded&state=Cancelled&trigger=Manual&pageSize=5` → run 61 only.
- **Audit:** 9 `AuditEntryRecorded` rows in the SALES outbox, all published to Kafka:
  - run 61 Created/RunNow (the replayed request wrote none);
  - the rejected input, on `JobDefinition`;
  - run 62 Created/RunAt;
  - retry Rejected, cancel Accepted, cancel Rejected, retry Accepted;
  - pause and resume on `JobSchedule`.
- Not exercised live: cancelling a *running* job and retrying a *failed* one. The purge finishes in about 100 ms on
  this data and does not fail on valid input. Both are covered end to end on Oracle in `JobManagementApiTests`.

Deviations from §8:

- `Idempotency-Key` is required on all five POSTs (§8 named only run and retry), so a double click never pauses,
  resumes or cancels twice with two audit entries.
- `POST .../runs` also answers 400 for invalid input and 409 when the definition has manual runs turned off.
- The audit store only keeps `Created` / `Updated` / `Deleted` with property changes, so an operator action is
  recorded as a change of `JobRun` / `JobSchedule` / `JobDefinition` with `Action`, `Outcome` and `Reason` as
  properties. If writing the audit entry fails after Hangfire already accepted the action, the 202/204 is still
  returned and the failure is logged with an error ID (the action happened; a 500 would make the client retry it).

Notes for J6:

- The worker's OpenAPI is `GET /openapi/v1.json` (Swagger UI at `/swagger`), title "Sales jobs". Through the gateway:
  `/api/jobs/sales/openapi/v1.json`. Paths are `/jobs/{service}/...` with `service` a path parameter, operation IDs
  `GetJobsSummary`, `ListJobDefinitions`, `GetJobDefinition`, `StartJobRun`, `PauseJobDefinition`,
  `ResumeJobDefinition`, `ListJobRuns`, `GetJobRun`, `RetryJobRun`, `CancelJobRun`.
- The overview reads `GET /jobs/{service}/summary` → `JobsSummaryDto` (above); 401/403 from a worker mean "no
  access", anything else failing means `unavailable`.
- Token: the worker validates the user's own access token (`Authorization: Bearer`, issuer = Identity) and checks the
  permission against its snapshot cache; the BFF forwards the same token it attaches to every proxied route. The
  worker needs `sub` (it becomes `REQUESTED_BY` and the audit actor).
- `statusUrl` / `Location` use the request's `PathBase`, so behind the gateway set the forwarded prefix
  (`X-Forwarded-Prefix: /api`) or the URL comes back as `/jobs/sales/runs/{runId}`; the frontend may also build the
  URL from `runId` itself.

### Phase J6: Web.Bff

- YARP routes and clusters for `sales-worker`; Swagger UI entry.
- `GET /api/jobs/overview` with permission filtering, concurrent calls, timeout and `unavailable`.
- `Web.Bff.Tests`: one worker slow/down → the others still returned; a user without View gets an empty list.
- **Done when:** the routes and the overview work through the BFF with a signed-in user.

#### As built (phase J6, 2026-12-10)

Built:

- **Routes** (`ReverseProxy` in `Web.Bff/appsettings.json`), the same transforms as every service (`RequestHeadersCopy`
  carries the user's `Authorization` and `Idempotency-Key`; `X-Forwarded` Set; `X-Gateway` / `X-Upstream-Service:
  sales-worker` on the response). Proxy failures go through `ProxyErrorMiddleware` like every route (502/503/504
  problem with an `errorId`).

  | Route | Match | Auth | Transform | `X-Forwarded-Prefix` |
  |---|---|---|---|---|
  | `jobs-sales` | `/api/jobs/sales/{**catch-all}` | token (`default`) | `PathRemovePrefix /api` | `/api` |
  | `jobs-sales-openapi` | `/api/jobs/sales/openapi/{**catch-all}` | anonymous | `PathRemovePrefix /api/jobs/sales` | `/api` |
  | `jobs-sales-swagger` | `/api/jobs/sales/swagger/{**catch-all}` | anonymous | `PathRemovePrefix /api/jobs/sales` | `/api` |

  The prefix is `/api` on all three (not the removed prefix as on the other services), because the worker's paths
  already start with `/jobs/sales`: the worker's `PathBase` becomes `/api`, so `statusUrl` / `Location` are
  `/api/jobs/sales/runs/{runId}` and the OpenAPI server URL is `<gateway>/api`. The swagger route is listed like the
  other services' (§9 named it "Development"; the worker only serves `/swagger` in Development anyway).
- **Cluster** `sales-worker`: `http://sales-worker:8080/` (appsettings.json; the docker-compose service and the Helm
  release have that name, port 8080), `http://localhost:5088/` (appsettings.Development.json).
- **Gateway Swagger UI** (Development): "Sales jobs" → `/api/jobs/sales/openapi/v1.json`.
- **`Web.Bff/Jobs/`**: `JobsOverviewOptions` (section `Jobs`), `JobsOverviewContracts` (DTOs below),
  `JobsOverviewEndpoints` (`AddJobsOverview`, `MapJobsOverviewEndpoints`, `JobsOverviewService`):
  - Config: `Jobs:OverviewTimeout` (default `00:00:03`) and `Jobs:Workers[]` `{ Service, Cluster, ViewPermission,
    ManagePermission?, Name, NameAr }`; today one entry: `sales`, `sales-worker`, `Sales.Jobs.View`,
    `Sales.Jobs.Manage`, "Sales", "المبيعات". The start fails on a broken entry (service not a lowercase slug or listed
    twice, cluster not in `ReverseProxy:Clusters`, missing names or permission, timeout outside 0–30 s).
  - `GET /api/jobs/overview` requires a token; 503 "Permissions loading" until the BFF's permission copy is ready (as
    `/bff/auth/me`); `Cache-Control: no-store`.
  - A worker is listed when the user has its `ViewPermission` **or** `ManagePermission` in the BFF's snapshot (the
    worker's GETs accept either). No visible worker → `[]` and no call.
  - The address is a live destination of the worker's **YARP cluster** (`IProxyStateLookup`), so the overview and the
    proxy share one address and its health; no second address setting. Unknown cluster or no live destination →
    `unavailable` + Warning.
  - All calls start together (`Task.WhenAll`), each `GET {destination}jobs/{service}/summary` with the request's own
    `Authorization: Bearer ...` header, a linked token cancelled after the timeout, no redirects, no cookies.
  - 200 → `ok` with the summary; 401/403 → `forbidden` (logged at Information); any other status, an unreadable body,
    a connection error or the timeout → `unavailable` with one Warning (`JobsService`, `Cluster`, `Destination`,
    `Reason` or `TimeoutMs`, `ElapsedMs`). An `ok` answer slower than half the timeout also logs a Warning ("answered
    slowly"). The browser going away cancels everything without a log. Never a 5xx because of a worker.
  - Route name `GetJobsOverview`, tag `Jobs`. **Web.Bff publishes no OpenAPI document**, so the DTO is written down here
    for J7 (below).
- **docker-compose.multipod.yml**: no change. The containers run as Production, so Web.Bff takes the
  `http://sales-worker:8080/` cluster from appsettings.json, which is the compose service name; the worker already
  trusts the container network for `X-Forwarded-*`.
- **Helm** (`Services/Sales/deploy/helm/values.worker.yaml`): `ForwardedHeaders__KnownNetworks__0: "10.0.0.0/8"` (the
  BFF's value), so the worker applies Web.Bff's `X-Forwarded-Prefix` in Kubernetes; without it only loopback is
  trusted and the links lose `/api`. Web.Bff's own values need nothing: the cluster address is in appsettings.json.

Overview DTO (camelCase JSON, order = `Jobs:Workers` order):

```ts
type JobsOverviewItem = {
  service: string;            // "sales": the {service} of /api/jobs/{service}/...
  name: string;               // English display name
  nameAr: string;             // Arabic display name
  status: 'ok' | 'unavailable' | 'forbidden';
  summary: JobsSummary | null; // only when status === 'ok'
};
type JobsSummary = {          // the worker's JobsSummaryDto, unchanged
  service: string; running: number; queued: number; scheduled: number; failed: number;
  succeededLast24Hours: number; failedLast24Hours: number; servers: number; observedAtUtc: string; // ISO UTC
};
// GET /api/jobs/overview -> 200 JobsOverviewItem[] | 401 | 503 problem (permissions loading)
```

Tests (`Web.Bff.Tests` +24, 75 in all; the jobs tests passed four runs in a row):

- `JobsRoutesTests` (9): Web.Bff's real appsettings(.Development).json with only the cluster address replaced by a
  Kestrel fake worker that uses the workers' forwarded-header handling: `/api/jobs/sales/summary` → `/jobs/sales/summary`
  with the token, prefix `/api` and `PathBase` `/api`, response headers; query strings unchanged; run now keeps
  `Idempotency-Key` and its `Location` / `statusUrl` come back as `/api/jobs/sales/runs/61`; no token → 401 without
  calling the worker; OpenAPI public with server URL `http://localhost/api`; Swagger public; `/api/jobs/overview` not
  taken by the proxy; a stopped worker → 502 problem with an error id and cluster `sales-worker` in the log; the
  production / Development cluster addresses and the `Jobs:Workers` entry.
- `JobsOverviewTests` (15): one worker hanging and one stopped still return the others in order (one Warning each, no
  Error); no View → `[]` and no call; only readable services listed, Manage alone is enough, every call carries the
  token; 401/403 → `forbidden` without a Warning; 500, 404 and a broken body → `unavailable` with a Warning; four
  workers of 800 ms answer in under 2.4 s (concurrent); three hanging workers are all cut at the 700 ms timeout together
  (under 1.8 s); no token → 401; permission copy not ready → 503; `no-store`; five broken configurations stop the start.
- Full `Company.sln` Release build: 0 warnings. `dotnet list package --vulnerable --include-transitive`: none.

Live run (2026-12-10). The J5 processes were still running (Identity, AuthZ, Sales.Api, Sales.Worker on 5088, the old
Web.Bff on 5016, Vite) and the old Web.Bff could not be stopped from this session, so the new build ran next to it:
Web.Bff (Release) on **5116** with `ReverseProxy:Clusters:sales-worker` pointed at a second Sales.Worker (Release,
**5188**) started for the check, so that worker could be stopped later. `admin` was still signed in on
http://localhost:5173; a tab on http://localhost:5116 refreshed the session there (the refresh cookie is per host, the
key ring is shared) and made every call from the page, so the token never left the browser.

- Before any role: `/api/jobs/overview` → `[]`; `/api/jobs/sales/summary` → 403 from the worker
  (`X-Upstream-Service: sales-worker`).
- Temporary role "J6 jobs check" (`Sales.Jobs.View` + `Sales.Jobs.Manage`) created and assigned through
  `/api/authz/...`; about 5 s later:
  - `/api/jobs/overview` → 200 in 199 ms: `[{ service: "sales", name: "Sales", nameAr: "المبيعات", status: "ok",
    summary: { servers: 2, succeededLast24Hours: 50, ... } }]` (2 servers: the J5 worker and the check's worker).
  - `/api/jobs/sales/summary` 200; `/definitions` 200 (both definitions, actions run/runAt/pause, input fields);
    `/runs?pageSize=3` 200 (totalCount 50); `/runs?definitionId=sales.messaging.purge&state=Succeeded&state=Failed`
    200.
  - Run now `sales.messaging.purge` `{olderThanDays: 7, batchSize: 500}` → 202, `Location` and `statusUrl`
    `/api/jobs/sales/runs/81`; the same key again → 202 run 81. Polling `statusUrl` through the gateway: Queued →
    Succeeded (events Queued, Running, Succeeded; 1 attempt; `requestedBy` = admin's `sub`; progress step `inbox`).
  - No `Idempotency-Key` → 400; `/api/jobs/inventory/summary` → 404; no token → 401 on `/api/jobs/sales/summary` and
    on the overview.
  - `/api/jobs/sales/openapi/v1.json` 200 without a token: "Sales jobs", 10 paths, server `http://localhost:5116/api`.
    `/api/jobs/sales/swagger/index.html` 200; the gateway's `/swagger` lists "Sales jobs".
- **Worker stopped** (the check's worker on 5188): `/api/jobs/overview` → 200 `[{ service: "sales", status:
  "unavailable", summary: null }]` after 3.0 s, with one Warning "worker sales did not answer within 3000 ms (cluster
  sales-worker, destination http://localhost:5188/)". On Windows a refused loopback connection is retried for about
  2 s, so it ended at the timeout rather than as a refusal. `/api/jobs/sales/summary` → 502 problem
  "The service could not be reached." with an error id.
- Afterwards the role was removed from admin and deleted (404 on read); `/bff/auth/me` showed no jobs permission and
  the overview was `[]` again. The check's Web.Bff and worker were stopped; the J5 processes were left as they were.

Deviations from §9:

- Status `forbidden` added (401/403 from a worker), so the UI can tell "no access" from "worker down".
- `ManagePermission` (optional) in `Jobs:Workers`: View **or** Manage shows the service, matching the worker.
- No "platform resilience defaults": the solution has no HTTP resilience package. Each call has only its timeout and
  no retry (a retry inside 3 s would only delay the page; the UI polls every 5 s).
- Web.Bff has no OpenAPI document, so the overview's type is the hand-written DTO above (as §10 already planned).
- The swagger route exists in every environment, like the other services' swagger routes.

Notes for J7:

- **Orval** (`frontend/orval.config.ts`): one `jobs` entry, input `${bffUrl}/api/jobs/sales/openapi/v1.json` (public,
  no token), output `src/shared/api/generated/jobs/` like the others. **Do not reuse `service('jobs', ...)` as is**: it
  sets `baseUrl: '/jobs'` and the worker's paths already start with `/jobs/{service}/...`, which would give
  `/api/jobs/jobs/sales/...`. Use the same options with `baseUrl: ''` (httpClient still adds `VITE_API_BASE_URL`
  `/api`), and pass `service` as the path parameter: one client serves every worker. The document's own server URL is
  `<gateway>/api`, which matches.
- **Paths** (browser, through Vite or the ingress): `GET /api/jobs/overview`; `GET /api/jobs/{service}/summary`,
  `/definitions`, `/definitions/{id}`, `/runs`, `/runs/{runId}`; `POST /api/jobs/{service}/definitions/{id}/runs`,
  `/definitions/{id}/pause`, `/definitions/{id}/resume`, `/runs/{runId}/retry`, `/runs/{runId}/cancel` (every POST
  with `Idempotency-Key`). `statusUrl` / `Location` already include `/api`; building `/api/jobs/{service}/runs/{runId}`
  from `runId` is the same.
- **Which services:** only from `/api/jobs/overview` (hand-written hook, DTO above). Its list is already filtered by
  permission, in configuration order, with names in both languages; show `unavailable` as the badge and `forbidden` as
  "no access". An empty list means the user sees no job service: hide the menu entry or show an empty state.
- **Permissions:** `Sales.Jobs.View` (read) and `Sales.Jobs.Manage` (actions); in general `<Service>.Jobs.View` /
  `<Service>.Jobs.Manage` with the service name in PascalCase (later `Inventory.Jobs.*`). The menu entry can check
  "any `*.Jobs.View` or `*.Jobs.Manage`" in `/bff/auth/me`, or rely on the overview. Buttons: use each DTO's `actions`
  rather than checking permissions in React.
- A new worker (J8) needs: its cluster in both appsettings files, three `jobs-<service>*` routes like `jobs-sales*`
  (prefix `/api`), a `Jobs:Workers` entry, a Swagger UI line, and `ForwardedHeaders__KnownNetworks__0` in its Helm
  values. React needs nothing (the orval client and the overview already cover it).

### Phase J7: Frontend Jobs module

- Module, orval `jobs` client, overview, service page (definitions, runs), run details, run form from input fields, actions, polling, permissions, en/ar.
- Unit tests for the pages and the run form; browser check of: overview with one worker stopped, run now → progress → succeeded, a forced failure → retry, pause/resume, a user with View only (no buttons, POST rejected).
- **Done when:** all of the above verified in the browser through the BFF.

#### As built (phase J7, 2026-12-10)

What was built (`frontend/`):

- **Orval `jobs` client**: one entry in `orval.config.ts`, input `${bffUrl}/api/jobs/sales/openapi/v1.json`, output
  `src/shared/api/generated/jobs/`, same options as the other services but `baseUrl: ''` (the paths already start with
  `/jobs/{service}/...`; httpClient adds `/api`). `service` is a path parameter, so one client serves every worker.
  `npm run generate:api` now needs `Sales.Worker` running (the document comes from it through Web.Bff).
- **Overview hook** (hand-written, no OpenAPI in Web.Bff): `modules/jobs/shared/api/jobsOverview.ts`
  (`useJobsOverviewQuery`, `GET /jobs/overview`).
- **Module `jobs`** (made with `npm run generate:module` / `generate:feature`), `navSection: 'common:nav.administration'`,
  listed after `audit` in `app/modules.ts`, so the menu shows **Background jobs** after Security events.
  - Routes: `/jobs` (overview), `/jobs/:service` (tabs Definitions / Runs, `?tab=runs`), `/jobs/:service/runs/:runId`
    (run details); each lazy, `handle.permission` = `['*.Jobs.View', '*.Jobs.Manage']`.
  - **Overview**: one card per service from the overview list (Running, Queued, Failed now, Scheduled, Succeeded/Failed
    in 24 h, Servers, observed at), an **Unavailable** badge with a short text, **No access** for `forbidden` (no link),
    an empty state, a load error with retry.
  - **Definitions tab**: name (by language) + description + id, kind, schedule in words (`describeCron`: every minute,
    every N minutes, hourly, daily, weekly with day lists or ranges, monthly; else the raw cron) with the cron and time
    zone, next run, last run (state chip + link), Active/Paused. Buttons only from the DTO's `actions`: Run now, Run
    at…, Pause (confirmed, danger) / Resume. After a start, an alert with "Open run #id".
  - **Run form** (`RunJobDialog`): one control per input field (number, text, select from `allowedValues`, checkbox,
    datetime-local, JSON textarea), hints for range and default, client checks for type, range, required, allowed
    values, uuid, lengths and JSON; Run at… also needs a future time at most 366 days ahead. Empty optional fields are
    left out, so the server's defaults apply. A 400 with field errors is shown on the fields.
  - **Runs tab**: filters in the URL (definition, several states, trigger, from/to dates as a UTC range, page), "Clear
    filters", table with run link, job, trigger, state chip, progress bar, created, finished, attempt; paging (20).
    A Scheduled run whose time has passed shows **Due** ("due since …").
  - **Run details**: state chip, due text, "Updates every few seconds" while not final; Retry / Cancel only from
    `actions` (Cancel confirmed, with its own text for a Running run); a Failed alert with the message, a copyable
    **error id** and trace id; sections Progress, Run (definition, trigger, requested by or "system", attempt of max,
    created/scheduled/started/finished, server, operation id, trace id), Input (labelled values), Timeline (events with
    attempt and reason) and Attempts (start, end, outcome, error id). 404 → "Run not found".
  - **Actions**: every POST sends `Idempotency-Key`, made once per user action (`useIdempotencyKeys`) and kept for a
    retry of the same action; a new key after success or any 4xx. A start invalidates runs, definitions and the
    overview; pause/resume the definitions; retry/cancel runs, definitions and the overview; a 409 refetches the run.
  - **Polling**: 5 s, `refetchIntervalInBackground: false` (only while the tab is visible); run details stop once the
    run is final; no polling while a query has failed and has no data yet (`pollInterval`, see below).
  - **i18n**: `shared/i18n/locales/{en,ar}/jobs.json` (states incl. Due, triggers, kinds, schedule phrases with Arabic
    plural forms, every label, hint and error, `inputFields.olderThanDays|batchSize`). Ids, crons and numbers are in
    `<bdi dir="ltr">` / LTR blocks inside RTL pages.
- **Permissions**: `shared/auth/permissions.tsx` now matches `*` as one whole segment in route and menu rules
  (`matchesPermission`), so the menu entry and routes need no service list and a new worker (J8) needs no React
  change. `has()` / `hasAll()` / `<Can>` stay exact.

Tests: 31 files, 241 tests (the jobs module 63 in 7 files: cron, runState, polling, runInput, overview, service jobs,
run details; plus `permissions.test.tsx` and two new Sidebar tests). `npm run typecheck`, `npm run lint` (ESLint +
stylelint), `npm test` and `npm run build` pass.

Browser check (Vite on 5175 → a Web.Bff built from this branch on 5116 → Sales.Worker on 5188, Sales.Api and the rest
as they were; admin signed in; screenshots in the session notes folder `J7-screenshots/`, 01–21):

- Before any role: `/jobs` → 403 page and no menu entry (01).
- Temporary role **"J7 jobs check (manage)"** (`Sales.Jobs.View` + `Sales.Jobs.Manage`) created and assigned to admin
  in the Roles / User roles screens: the menu shows **المهام الخلفية / Background jobs** after Security events; the
  overview card in Arabic RTL (02).
- Definitions in English with schedule in words, cron, UTC, next/last run, buttons Run now / Run at… / Pause (03).
- Run now: `olderThanDays = 0` → "Must be at least 1." (04); 1 / 50 → alert "Open run #101" (05); run #101 Queued →
  Running → **Succeeded**, progress `inbox` 19 done, attempt 1 of 4, input, timeline and attempts (06).
- Runs tab in Arabic RTL with chips and progress (07).
- Pause `sales.jobs.history-purge` → confirm dialog (08) → Paused, next run "—" (09); Resume → Active, next run back
  (10).
- Run at… `sales.messaging.purge` +1 h (11) → run #102 Scheduled with only **Cancel** (12) → confirm (13) →
  **Cancelled** with **Retry** (14) → Retry → Queued → Running → **Succeeded**; the timeline shows "Cancelled by …",
  "Retried by …" (15).
- Sales.Worker stopped: overview card **غير متاحة / Unavailable** with its text (16, after the BFF's 3 s timeout plus
  Windows' refused-connection retry); service page: the unavailable alert, and the definitions load error with an
  error reference and Try again (17).
- **View only**: manage role replaced by **"J7 jobs check (view)"** (`Sales.Jobs.View`) (20): definitions without any
  button (18), run details without Retry/Cancel. **POST rejected**: with Manage, the Run now dialog was opened; Manage
  was then revoked in a second tab; submitting gave `POST /api/jobs/sales/definitions/sales.messaging.purge/runs` →
  **403** and the dialog showed "Could not start the run" (19).
- Cleanup: both temporary roles revoked from admin and deleted; `/jobs` → 403 and no menu entry again (21). My
  Vite, Web.Bff and Sales.Worker were stopped; the processes that were already running were left as they were.

Fixed during the browser check:

- With the worker down, the definitions tab showed skeletons for good: React Query v5 puts a query without data back
  to `pending` on every refetch, so the 5 s polling kept hiding the error. `pollInterval` (module `shared/lib`) turns
  polling off while a query has failed and has no data (Try again, a refocus or an action's invalidation fetches it
  again); once it has data, polling goes on through failures. Test added.
- In RTL the visually hidden "Actions" header of the definitions table escaped the table's scroll box and added a
  45 px horizontal page scroll; it now sits in a positioned span.

Deviations:

- **No forced-failure run in the browser.** The purge never fails on valid input, and a temporary Oracle trigger to
  make it fail was not allowed in this session. Retry was checked on a cancelled run (same endpoint and button). The
  failed-run screen (error alert, copyable error id and trace id, failed attempts) is covered by
  `run-details.test.tsx` only.
- "Restart Web.Bff": the running Web.Bff (5016) and Sales.Worker (5088) could not be stopped from this session, so (as
  in J6) a Release Web.Bff of this branch ran on 5116 with the `sales-worker` cluster pointed at a Release
  Sales.Worker on 5188, and a second Vite on 5175 used `BFF_URL=http://localhost:5116`.
- Temporary roles were made through the app's own Roles / User roles screens, not by direct API calls.
- `*` segment matching in permission rules (above) instead of a hand-kept service list.
- Module-shared code cannot import generated types (ESLint boundary), so `modules/jobs/shared/lib/types.ts` has small
  structural types (`RunState`, `RunTrigger`, `JobsSummary`, ...) that the generated DTOs satisfy.
- The run form shows all client-side errors at once on submit (not field by field), then live after the first submit.
- The cron describer is hand-written (no library); a cron it does not know is shown raw.
- Timeline reasons ("Cancelled by …", "Retry attempt 1 of 3: …") come from the server in English and are shown as
  they are in Arabic too.

Notes for J8:

- React needs nothing for `Inventory.Worker`: the overview lists it once `Jobs:Workers` has it, the menu and routes
  match `Inventory.Jobs.*` through `*.Jobs.*`, and the one orval client serves `/jobs/inventory/...`. Only add
  `inputFields.<name>` translations in `jobs.json` if Inventory's jobs have input fields with new names (otherwise
  the name is humanized).
- Orval still generates from the Sales document; if a later worker adds endpoints, generate from the BB.Jobs contract
  (every worker shares it).
- The overview takes about 3–5 s to show a stopped worker (3 s timeout; on Windows a refused loopback connection is
  retried for about 2 s). Proxied calls to a stopped worker return 502, which the UI shows as a load error.
- Many-pod check: open run details during the pod kill to see the attempt and server change in the timeline.

### Phase J8: Inventory.Worker and many-pod verification

- `Inventory.Worker` with `inventory.messaging.purge` and `inventory.jobs.history-purge`, same steps as J4; Inventory permissions; BFF routes and `Jobs:Workers` entry.
- Many-pod run in `docker-compose.multipod.yml`: 2 replicas per worker; kill a pod during a run (run resumes and the business effect happens once); rolling restart with queued and scheduled jobs; Oracle stopped and started; a worker stopped (overview shows it unavailable).
- Docs: README, HOW-TO-RUN, architecture diagram, METRICS.md.
- **Done when:** the overview shows Sales and Inventory, the checks above pass, and the results are recorded here.

#### As built (phase J8, 2026-12-10)

What was built:

- **Inventory permissions.** `InventoryPermissions` moved to `Inventory.Application/Permissions` (the worker needs the
  codes, and must not reference the API) with `Inventory.Jobs.View` / `Inventory.Jobs.Manage`. Inventory.Api declares
  all four in `InventoryPermissionManifest` (EN/AR names and descriptions) and stays the only publisher (D13).
  `InventoryRealtimeTopics` moved to `Inventory.Infrastructure/Realtime` (git mv) for the same reason.
- **Inventory.Infrastructure**, split as in J4: `AddInventoryInfrastructure` = `AddInventoryPersistence` (DbContext,
  outbox, idempotency, `IJobLock`, `AddMessagePurge<InventoryDbContext>()`) + the API-only part. `InventoryDbContext`
  maps the job history (`ApplyJobHistory`) and seeds `JOB_LOCK` from `InventoryJobs.LockNames`. Migration
  `20261210162325_AddJobHistory` (`JOB_RUNS`, `JOB_RUN_EVENTS`, `JOB_SCHEDULES`, two `JOB_LOCK` rows).
- **Jobs.** `InventoryJobs` (in `Inventory.Infrastructure/Jobs`, like `SalesJobs`): `inventory.messaging.purge`,
  recurring daily **02:15 UTC** (a quarter of an hour after Sales' purge, so the two never load Oracle in the same
  minute), retries 3, timeout 1 h; `inventory.jobs.history-purge` (02:30 UTC) comes from BB.Jobs. The use case
  `PurgeMessagesCommand` (+ handler, validator) is a copy of Sales' in `Inventory.Application/Features/Maintenance` on
  the same generic purge port (`IMessagePurge`); Inventory has no inbox yet, so its inbox step deletes 0 rows.
- **Inventory.Worker** (`http://localhost:5072`, free before; Inventory.Api is 5071): the same host as Sales.Worker
  (`AddInventoryWorker` / `UseInventoryWorker`, `--migrate`, `/health`, `/health/ready`, `/metrics`, management API
  `MapJobManagementEndpoints("inventory", Inventory.Jobs.View, Inventory.Jobs.Manage)`, Swagger "Inventory jobs", no
  Kafka consumers, no manifest). `Dockerfile.worker`, Helm `values.worker.yaml` (2 fixed replicas, grace 45 s, own
  Secret and Kafka user, migrations hook, forwarded headers from the pod network), KafkaUser `inventory-worker` (writes
  `inventory.warehouses.v1`, audit and realtime through the outbox, reads the permission snapshot, group prefix
  `inventory-worker-`), `inventory-worker` ×2 in `docker-compose.multipod.yml`, CI image matrix entry, `Company.sln`
  and `Inventory.slnf`, chart README row.
- **Web.Bff.** Cluster `inventory-worker` (`http://inventory-worker:8080/`; Development `http://localhost:5072/`), routes
  `jobs-inventory`, `jobs-inventory-openapi`, `jobs-inventory-swagger` (the Sales routes with the names changed), the
  `Jobs:Workers` entry (`inventory`, Inventory / المخزون, after Sales) and "Inventory jobs" in the gateway Swagger UI.
- **Diagnostic job** (BB.Jobs, every worker): `<service>.diagnostics.fail` ("Diagnostics: fail on purpose" / "تشخيص:
  فشل متعمد", on demand, 2 automatic retries 5 s apart, concurrent, timeout 15 min). Input `FailTimes` (0–20, default 3),
  `Message` (≤ 200), `DurationSeconds` (0–600, progress every second). Attempts `1..FailTimes` throw a
  `JobFailedException` (a safe message, so it is shown), later ones succeed. Registered by `AddPlatformJobs` only when
  `JobDiagnostics.IsEnabled`: on in Development (unless `Jobs:Diagnostics:Enabled=false`), off in other environments
  unless `Jobs:Diagnostics:Enabled=true`, and **never in Production**: there `Enabled=true` stops the worker at start
  with an error, so it cannot be switched on by mistake.
- **Frontend.** No module change (as J7 planned): `inventory/permissions.ts` gained the jobs codes, `jobs.json` (en/ar)
  the labels `failTimes`, `message`, `durationSeconds`.
- **Metrics (§12).** `observability/metrics/alerts.yaml` and the PrometheusRule gained the group `company-jobs`:
  `JobRunsFailed` (Hangfire's Failed jobs > 0 for 15 min), `JobServerMissing` (no live job server, or every worker pod
  down, for 5 min, critical), `JobNotSucceeding` (a definition had attempts in 2 days but none succeeded, i.e. twice the
  daily interval). Tests in `alerts.test.yaml` (promtool: all pass). The dashboard got a **Background jobs** row
  (attempts by outcome, p95 duration, queued / failed / servers). `prometheus.local.yml` scrapes both workers.
  `MetricsDeployRulesTests` now accepts the exporter's `_total` and histogram suffixes. METRICS.md documents it.
- **Docs.** README (services table, full diagram text), HOW-TO-RUN (ports, run commands, diagnostic job, images,
  migrations, many pods), backend README, `docs/architecture/architecture-full.svg` (each business service box now shows its worker,
  `/api/jobs/{service}` on the gateway line), METRICS.md.

Tests (totals after J8): Inventory.Worker.Tests 21 (new: wiring, crons, `JOB_LOCK` seed, hosted services, endpoint
permissions, input, management API surface, diagnostics per environment), Inventory.Application.Tests 18 (purge
handler added), Inventory.ArchitectureTests 14 (`JobBoundaryTests`: manifest with 4 permissions, job tables in the
model without Hangfire), Sales.Worker.Tests 21 and BB.Jobs.Tests 96 (diagnostic job: fails `FailTimes` attempts then
succeeds, registered in Development, never in Production, Production with `Enabled=true` fails at start, other
environments only when asked), Web.Bff.Tests 85 (clusters per environment, overview order, inventory routes, run now
`Location` under `/api/jobs/inventory`, public OpenAPI/Swagger, overview with both services), Solution.ArchitectureTests
94 (the metrics rule now knows `_total` and histogram suffixes).

Verification (Windows, local Oracle 23ai / Kafka / Redis, Release builds; screenshots in the session notes folder
`J8-screenshots/`, 01–07). The UI checks ran on **two local processes per worker** (Sales.Worker on 5088/5089,
Inventory.Worker on 5072/5073, Development, one Oracle schema each), behind a Web.Bff of this branch (5016, both
destinations per cluster) and Vite (5174), with the admin signed in. The temporary role **"J8 jobs check (manage)"**
(Sales + Inventory Jobs View/Manage) was created and given to admin in the Roles / User roles screens, and revoked and
deleted at the end (`/jobs` → 403 again). The **packaged** check ran in `docker-compose.multipod.yml`.

- **First start:** `HF_` in INVENTORY migrated 0 → 3, `AddJobHistory` applied; registrar: `inventory.messaging.purge
  registered: 15 2 * * * (UTC)` and `inventory.jobs.history-purge ... 30 2 * * *`; no `JOB_LOCK` error; `/health/ready`
  Healthy on every process. `Inventory.Jobs.*` appeared in the permission catalog (published by Inventory.Api).
- **Overview shows Sales and Inventory** (01): both cards `ok`, Inventory with 2 servers.
- **Forced failure in the browser** (02–04): `inventory.diagnostics.fail`, `FailTimes` 3, run #1. Attempts 1 and 2
  failed and were retried automatically (error ids `MK3B-RYB8`, `CV87-MC4C`); attempt 3 ended **Failed** with error id
  `T6GG-7GEP` and trace id `b4e0d4a6…3434`, both copyable; the worker log has "failed; no automatic retry is left".
  **Retry** → Queued ("Retried by …") → attempt 4 **Succeeded**, on the other process, same run id and operation id.
- **Purge business effect:** run inventory #2 (batch 1, 7 days) deleted exactly the 3,000 seeded old outbox rows and kept
  the 200 recent ones and the real rows.
- **Kill a pod during a long run** (05, 06): 30,000 old rows seeded; run inventory #21 (`batchSize` 1) running on the
  5072 process, which was killed (`Stop-Process`, no shutdown) after 1,896 rows. After Hangfire's invisibility timeout
  the 5073 process picked it up as **attempt 2** (16:42:40 UTC, 5 min after the start) and finished it: **Succeeded**,
  30,000 old rows deleted in total (once: rows already deleted stay deleted, the rest are deleted by attempt 2), the 200
  recent and the real rows kept. Run details show "Attempt 2 of 4", the new server, and the timeline Queued → Running
  (attempt 1) → Running (attempt 2) → Succeeded.
- **Rolling restart with queued and scheduled jobs** (Sales): 3 runs scheduled 5 min ahead and 12 started now (45 s
  each, 10 running, 2 queued). Ctrl+C to the first process (graceful): Hangfire gave its 5 running jobs the 15 s
  `StopTimeout`, then cancelled and **re-queued** them ("will be re-queued"); a new process on the same port took them at
  once as attempt 2. Then the second process was stopped the same way (its 5 jobs had just finished) and replaced. All 15
  ended **Succeeded**, each with exactly one Succeeded event; 15 Hangfire jobs for 15 runs; the 3 scheduled runs ran at
  their time on the new processes.
- **Oracle stopped and started:** 12 runs (Sales and Inventory: 4 running 90 s jobs and 2 scheduled 4 min ahead each).
  `docker stop company-oracle` for about a minute: `/health/ready` 503 on all four processes, `/health` 200, no restart.
  Running jobs went on ("Could not save the progress of the job run; the run goes on"), Hangfire's schedulers logged
  the outage. 10 s after `docker start` every process was Ready again; the schedulers "recovered from the Failed
  state". All 12 runs **Succeeded once** (the running ones on attempt 1, their end written when Oracle was back; the
  scheduled ones on time).
- **One worker stopped** (07): both Sales processes stopped → the overview shows Sales **Unavailable** and Inventory
  `ok` with its numbers; `/api/jobs/sales/...` 502, `/api/jobs/inventory/...` fine. Sales restarted afterwards.
- **Compose, packaged** (images from both `Dockerfile.worker`, Production, `deploy.replicas: 2`, only `certs-init` and
  the two workers with `--no-deps`, every recurring cron overridden to every minute): all 4 containers Ready
  (`/health/ready` 200), `company_jobs_servers` 2 per service. 7 occurrences × 2 definitions = **14 runs per service, one
  each**, no duplicates. `docker kill` of the Sales container that had run the first 8 runs: the other container ran
  every later occurrence (6 runs). No warning or error but ASP.NET Data Protection's two start-up warnings (as in J4).
  Afterwards each worker was started once without the override, so the stored schedules are the daily ones again.
- `dotnet build backend/Company.sln -c Release`: 0 warnings, 0 errors. `dotnet test Company.sln -c Release` with the
  Oracle test connection: 1,017 passed in 36 projects, 1 skipped (the existing two-user Oracle test), 2 failed in
  projects J8 did not touch: `BB.Observability.Tests.ElasticsearchUnavailableTests` (the known J5 timing flake) and
  `BB.Caching.Tests.RedisDownTests.Memory_still_caches_hits`; both projects then passed alone twice (79/79, 42/42).
  `dotnet list package --vulnerable --include-transitive`: no vulnerable package in any of the 86 projects. Frontend
  `npm run typecheck`, `npm run lint`, `npm test` (31 files, 241 tests) and `npm run build` pass. promtool: the alert
  rules check and every rule test pass.

Deviations:

- **The UI checks ran on two local processes per worker, not in compose.** The compose containers validate tokens
  against `identity-api` inside Docker, while the signed-in admin's token comes from the local Identity; the multipod
  stack has its own Identity and nginx, which would mean a second admin sign-in. The local pair gives the same
  behaviour (one Oracle schema, two Hangfire servers); compose was used for the packaged Production images and their
  recurring jobs.
- The pod kill was a hard kill of a process (and, in compose, `docker kill`), and the rolling restart a Ctrl+C (the
  SIGTERM equivalent) to one process at a time, not a Kubernetes rollout.
- The diagnostic job lives in BB.Jobs and is added to every worker as `<service>.diagnostics.fail`, not only to Sales.
- `InventoryPermissions` moved from Inventory.Api to Inventory.Application, and `InventoryRealtimeTopics` to
  Infrastructure, so the worker can use them without referencing the API (the J4 pattern).
- Inventory's purge use case is a copy of Sales' (shared port `IMessagePurge` in BB.Messaging); a shared use case
  would put a MediatR handler into a building block.
- `JobNotSucceeding` uses a fixed 2-day window (twice the daily interval of every recurring job today) rather than each
  definition's own interval (see §15).
- The error ids were checked in the UI and the worker log only; the Elasticsearch lookup was not done in this session.

Seen during the checks (also in §15):

- After an operator Retry of a run that used all its retries, run details show "Attempt 4 of 3".
- An attempt lost with its pod shows no outcome ("—") in the Attempts table; "abandoned" would be clearer.
- The UI language went back to Arabic on full page loads in this browser profile (not investigated; may be the
  profile's language setting).
- The jobs meter's own `service` attribute (`sales`) meets the scrape's `service` label (`sales-worker`); Prometheus keeps
  the scrape's and renames the meter's to `exported_service`. The rules and the dashboard group by the scrape's label.
- Flaky under the full parallel run, green alone: `Audit.IntegrationTests.RetentionJobTests...in_batches_and_keeps_the_rest`
  (also failed once alone, then passed twice), `BB.Caching.Tests.RedisDownTests.Memory_still_caches_hits` and
  `BB.Observability.Tests.ElasticsearchUnavailableTests` (the known J5 timing flake).

#### As built (PR 9 review R2, 2026-12-11)

Findings 2, 8 and 5 of the review of pull request 9 (its file left the repository on 13 December 2026; in the repository's history at `a0b0f0e`).

- **Durable submissions (finding 2).** `JOB_SUBMISSIONS` (`BB.Jobs/Management/JobSubmission.cs`, applied by `ApplyJobHistory()`), migration `AddJobSubmissions` in Sales and Inventory (also adds `IX_JOB_RUNS_OPERATION`); `EfJobSubmissionStore` (record, `FOR UPDATE NOWAIT` lock, complete), `JobSubmissionMarker` + `JobSubmissionStateFilter` (the Hangfire hash written in the job's state transaction), `JobSubmissionProcessor` (§8 steps), `JobSubmissionReconciler` (hosted, `Jobs:Submissions`). `StartRun`, `Retry` and `Cancel` use the processor; `AuditDoneAsync` is gone. Retry and cancel are submissions too: a retry creates work, and a replayed cancel or retry should get its first answer, not a 409 about the state it caused.
- **Audit intent (finding 8).** The submission row is the intent; the entry is written with the completion, under the submission's ID. `AuditRecorder.Record` takes an optional `entryId`, `actor` and `correlationId`; `AuditRecorder.CurrentActor()` is public.
- **In-progress code (finding 5).** `BB.Web` `IdempotencyProblems`: `idempotency.in-progress` (409, `Retry-After: 1`) and `idempotency.key-reused` (422), used by the HTTP filter and by the processor. Frontend: `ApiError.retryAfterMs`, `isIdempotencyInProgress`, `idempotentActionOptions` (up to 5 in-progress retries after `Retry-After`, then the error with the key kept) in `useDefinitionActions` and `useRunActionMutation`. orval `jobs` client regenerated (only the start route's description changed).
- **Tests.** `JobSubmissionRecoveryTests` (Oracle, real Hangfire server; a hook throws at the boundary and the HTTP claim is kept as a dead pod leaves it, 2 s claim timeout): start interrupted after Hangfire accepted → 409 in progress, then the replay gets the same run, one `JOB_RUNS` row, one execution, one audit entry, and 422 for another body both from the HTTP store and, after it forgot the key, from the submission; start interrupted before dispatch → the reconciler runs it once, the replay gets that run, the audit entry has the operator and the request's trace ID; retry interrupted after dispatch → replay is 202, attempt 2, no third attempt; audit write broken after an accepted run → 202, nothing audited, restored → one reconciler round writes exactly one entry, the run is not reapplied. Three of the four fail (duplicate run, or 409) with the marker and operation-ID lookup turned off. `BB.Web.Tests` check the codes and `Retry-After`; Vitest: lost answer → in-progress 409 → 202 with one key, a new key after success, a new key after a business 409, the key kept when the retries run out.
- Applied to the local SALES and INVENTORY schemas with each worker's `--migrate`; `Sales.Worker` then ran its reconciler rounds against the table without errors.

#### As built (PR 9 review R3, 2026-12-11)

Findings 3, 6 and 7 of the review of pull request 9 (its file left the repository on 13 December 2026; in the repository's history at `a0b0f0e`). No migration: the new behaviour uses the existing tables (`JOB_SCHEDULES` rows are created on first use).

- **History in Hangfire's commit (finding 7).** Vendored storage: `OracleWriteOnlyTransaction.AddCommand(jobId, description, Action<OracleCommitContext>)` and `OracleCommitContext` (connection, transaction, `AddToSet`); README "Extension for BB.Jobs". `JobHistoryStateFilter` queues the history write there when the storage is the fork and `IJobHistoryStore.SharesHangfireDatabase`; a failed write is undone to the savepoint `BB_JOBS_HISTORY` and marks the run in `bb-jobs:history-repair`. The attempt is always Hangfire's `Jobs.Attempt` parameter. `JobHistoryReconciler` (`BB.Jobs/History/JobHistoryReconciler.cs`, hosted; `Jobs:History:ReconcileInterval` 30 s, `ReconcileBatchSize` 100) repairs marked runs inside a Hangfire commit of the same job; `CommittedJob` reads the committed job (`History/CommittedJob.cs`); `IJobHistoryStore.Repair` / `JobRun.Repair` fix the row and events idempotently. `JobHistoryHooks` are test seams (before/after a history write).
- **Terminal-only retention (finding 3).** `PurgeBatchAsync` deletes finished runs by finish time; `JobHistoryPurgeJob` first reconciles unfinished rows untouched for `Days` (`StaleRunsAsync` → `JobHistoryReconciler.Repair`): updated and kept, or deleted when Hangfire no longer has the job (log event "Reconciled").
- **Cross-pod schedule sync (finding 6).** `JobScheduleRows.LockAsync` (row lock, row created unpaused on first use); `IJobScheduleStore.SyncAsync(definitionId, apply)` (lock, read, apply, commit) replaces `GetPausedAsync`; `RecurringJobRegistrar` syncs per definition at start (retried) and every `Jobs:Server:ScheduleSyncInterval` (1 min); pause/resume (`EfJobManagementStore.SetPausedAsync`) applies Hangfire's change under the row lock before committing (`RecurringJobRegistrar.Apply`). `JobDispatcher` skips a recurring occurrence created after the pause (`PausedResult` = `skipped: paused`, `IJobScheduleStore.PausedSinceAsync`, log events 6 and 7). `RecurringJobSyncHooks` is the test seam. The API description of pause is unchanged, so the generated frontend client is too.
- **Tests (Oracle).** `HistoryRetentionTests` (180 days ahead, clock +91 days), `HistoryConsistencyTests` (Hangfire rollback after a history write; terminal state with failed history writes repaired without a second attempt), `ScheduleSyncAcrossPodsTests` (two replicas on one schema: a held startup sync overlapping a pause; the dispatcher guard), `WriteOnlyTransactionTests.AddCommand_…` in the storage tests. `JobsTestHost` can join another host's table prefix as a second replica; `JobsApiCalls` has the shared API helpers. The four acceptance tests fail with the old logic restored.
- **Checked, not closed.** §15 "Lost attempts in run details" (needs an "Abandoned" event state in the API and UI) and "Run details after an operator retry" (a display decision): the reconciliation keeps attempt numbers right but changes neither.
- **Verification.** Release `dotnet build` of `backend` clean (0 warnings). With `COMPANY_ORACLE_TEST_CONNECTION` set, nothing skipped: BB.Jobs.Tests 106/106, BB.Jobs.OracleStorage.Tests 83/83, Web.Bff.Tests 85/85, Solution.ArchitectureTests 96/96, Sales.Worker.Tests 21/21, Inventory.Worker.Tests 21/21. Frontend not touched.

#### As built (PR 9 review R4, 2026-12-11)

The review's merge check: CI runs the Oracle-backed tests and fails on skips.

- **Job.** `backend-oracle` in `.github/workflows/ci.yml`: Oracle Free 23 (`gvenzl/oracle-free:23-slim-faststart`) as a service container with a health check (`healthcheck.sh`; healthy once the PDB is open and `APP_USER` exists), random admin password, throwaway CI-only users `SALES` (`APP_USER`) and `INVENTORY` (`createAppUser`, as in HOW-TO-RUN.md). `Sales.Api --migrate` (Development settings, Elasticsearch off) migrates `SALES` for `Sales.IntegrationTests`; the other suites create and drop their own prefixed tables. The four projects (`BB.Jobs.OracleStorage.Tests`, `BB.Jobs.Tests`, `BB.Messaging.Tests`, `Sales.IntegrationTests`) run one after another, each writing `TestResults/oracle/<project>.trx` (uploaded as `backend-oracle-test-results`).
- **Fail on skips.** `.github/scripts/oracle-test-report.py` reads the TRX files, writes a per-project table to the job summary and fails when a project has no TRX, executed nothing, or skipped anything. A new Oracle test project must be added to `ORACLE_TEST_PROJECTS` in the job.
- **Verification.** The same steps against a fresh local container: 83 + 106 + 44 + 11 executed, 0 skipped, 0 failed (about 160 + 122 + 14 + 10 s). Without the variable, the report fails on the 7 skipped `BB.Messaging.Tests`. The workflow YAML parses; `actionlint` was not available locally.

---

## 15. Still open

| Item | Notes |
|---|---|
| Upstream fix of the Oracle provider | Report the ORA-01745 bug (and offer the fix) to `wouternijenhuis/Hangfire.Storage.Oracle`, with the team's OK. J2 fixed 25 more bugs in the fork (README of `BB.Jobs.OracleStorage`); offer those too. Replace the fork with the package only under the README's rule (an upstream release with the fixes, and `BB.Jobs.OracleStorage.Tests` passing against it three times in a row). Upstream is a single maintainer: the vendored copy is also our insurance |
| Production Oracle privileges | Locally the app connects as the schema owner. If production uses a less privileged runtime user, `--migrate` must run as the owner and the runtime user needs DML on `HF_*` / `JOB_*` and access to the provider's sequences |
| Migration order in Helm | **Decided in J4.** The worker's `--migrate` hook applies the service's EF migrations (incl. `JOB_*`) and then `HF_*`, so it does not depend on the API release; the pipeline deploys `<service>-api` first and `<service>-worker` after it, one release at a time, so two migration Jobs never run against one schema together. No readiness wait, no umbrella release |
| `JOB_REQUESTS` (D14) | Build when the first API use case must start a job inside its transaction: EF entity in the service DbContext, `IJobRequests.Add` in Application, pump in the worker (poll 2 s, `IJobLock`, mark rows as moved) |
| First business job per service | The pilot is housekeeping (D17). Pick the first real business job for Sales, Inventory and Payments with the team |
| Changing a cron from the UI | Not in v1 (D10). Would add `CRON` / `TIME_ZONE` override columns to `JOB_SCHEDULES` and an audited endpoint |
| Realtime instead of polling | Workers write a "jobs changed" realtime message through the outbox; React invalidates queries (CACHING-REALTIME-PLAN §6). After J7 |
| Platform jobs | `AuditRetentionJob`, `SnapshotReconciler` could move to the same model (an `Audit.Worker`) later |
| Payments.Worker | When Payments has its first job |
| Submission lock and a lost DB connection | §8 "Operator actions", known edge: a request whose Oracle session dies while the request goes on could let another pod dispatch the same submission. Closing it needs the marker check inside the Hangfire storage transaction |
| All input errors in one reply | `JobInputSchema.Read` reports in stages: shape (unknown/null/missing fields), then the first JSON type error, then DataAnnotations ranges. The J7 form checks the same rules first; a per-field type check before deserializing would list everything at once |
| Run details after an operator retry | Retrying a run that used all its automatic retries shows "Attempt 4 of 3" (seen in J8). Show the operator attempts apart (e.g. "Attempt 4 (retry by operator)") or the max as attempts so far. Checked in R3: the history reconciliation keeps Hangfire's attempt number, so the numbers stay right, but the display question is unchanged |
| Lost attempts in run details | An attempt whose pod died has no outcome ("—") in the Attempts table. Record "Abandoned" when a later attempt of the same run starts on another server. Checked in R3: the reconciler rebuilds missing attempts from Hangfire's state history, but a lost attempt still has no outcome there; "Abandoned" needs a new event state in the API and the UI |
| `JobNotSucceeding` per interval | The alert uses a fixed 2-day window (twice the daily interval of today's jobs). A `company_jobs_last_success_timestamp_seconds{definition}` gauge and each definition's interval would make it exact for any cron, and also catch a job that never runs |
| Jobs meter `service` attribute | `Company.Jobs` instruments carry `service` (`sales`), which Prometheus renames to `exported_service` because the scrape sets `service` (`sales-worker`). Dropping the attribute (the scrape label is enough) would avoid the rename |
| Many-pod check in Kubernetes | J8 used two local processes per worker and compose with 2 replicas. Repeat the pod kill and a real `helm upgrade` rollout in the first cluster (grace 45 s, `StopTimeout` 15 s, `ShutdownTimeout` 30 s) |
| UI language on full page loads | In J8 the app came back in Arabic on every full page load in the browser pane's profile. Not investigated; check that the chosen language is kept (i18n detector / storage) |
| Flaky tests | `Audit.IntegrationTests.RetentionJobTests` (failed once alone in J8, then passed), `BB.Caching.Tests.RedisDownTests.Memory_still_caches_hits` (full run only, J8) and `BB.Observability.Tests.ElasticsearchUnavailableTests` (parallel timing, J5) |

---

## 16. Out of scope

- The Hangfire Dashboard (not deployed, not referenced).
- Hangfire Pro (batches, continuations across batches).
- Cross-service jobs or workflows (a job only touches its own service's schema; other services are reached through events or their APIs).
- Moving Kafka consumers or outbox publishing out of the APIs.
- A generic job/workflow designer in the UI.
