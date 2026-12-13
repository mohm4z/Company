# Background jobs

Scheduled and on-demand work that runs outside a user request. Design: [docs/plans/BACKGROUND-JOBS-PLAN.md](../../../docs/plans/BACKGROUND-JOBS-PLAN.md).
Reference: `Sales.Worker`, `Sales.Infrastructure/Jobs/SalesJobs.cs`, `Sales.Application/Features/Maintenance`.

---

## 1. Where jobs run

- Each business service that has jobs gets **one worker host**: `<Svc>.Worker` (an ASP.NET Core app), on the
  service's **own schema**, using `BB.Jobs` (Hangfire with `BB.Jobs.OracleStorage`). At least 2 pods.
- The API host never runs jobs; a business service's worker never runs Kafka consumers and never publishes the permission or realtime
  manifests (it enforces the same permission constants and may write realtime changes through the outbox).
- Only `BB.Jobs`, `BB.Jobs.OracleStorage` and `*.Worker` projects reference Hangfire; Api, Application and Domain never
  reference Hangfire or `BB.Jobs` (`HangfireRulesTests`).
- Do not use `BackgroundService` timers, `Task.Delay` loops or Quartz for business work.
- Platform services that already run their own background processing keep it: Audit's `AuditRetentionJob`
  (`BackgroundService` + `IJobLock`, [BACKGROUND-JOBS-PLAN.md](../../../docs/plans/BACKGROUND-JOBS-PLAN.md) D18) and Workflow's
  `WorkflowWorker` rounds in the API host ([WORKFLOW-PLAN.md](../../../docs/plans/WORKFLOW-PLAN.md) section 5.11; the outside scheduler is still
  open, [WORKFLOW-STATUS.md](../../../docs/status/WORKFLOW-STATUS.md) items 41–42); Integration has its own
  `Integration.Worker` on `BB.Jobs`. New work in those services follows the service's existing model; a business
  service always uses `<Svc>.Worker` ([architecture.md «Which template applies where»](architecture.md#21-which-template-applies-where)).

## 2. Anatomy of a job

| Piece | Where | Rule |
|---|---|---|
| Use case | `<Svc>.Application/Features/<Area>/Commands/<Verb>/` | The job's logic is an ordinary command + handler (+ validator), testable without Hangfire |
| Definition | `<Svc>.Infrastructure/Jobs/<Svc>Jobs.cs` | A `JobDefinition` with `Id`, `Name`/`NameAr`, `Description`/`DescriptionAr`, `Kind`, `Cron` + `TimeZone = "UTC"`, `Retries`, `Timeout` |
| Job class | `<Svc>.Worker/Jobs/<Name>Job.cs` | `IJob<TInput>`: maps input to the command, calls the handler, reports progress |
| Input | same file | `sealed record <Name>Input` with defaults and `[Range]` attributes |
| Registration | `<Svc>WorkerHost.AddJobs` | `jobs.Add<PurgeMessagesJob, PurgeMessagesInput>(SalesJobs.PurgeMessages)` |
| Lock rows | `<Svc>DbContext` | `JobLockConfiguration(<Svc>Jobs.LockNames)` + a migration when a definition is added |

## 3. Rules

1. **Job ids** are `<svc>.<area>.<action>` (`sales.messaging.purge`). They are stored in runs and schedules: **never
   rename** one after release.
2. **Inputs are contracts**: stored as JSON with every queued run. After release only add optional members (the event
   compatibility rules apply).
3. A job body is thin: input → command → handler → progress. Business rules stay in the use case.
4. Work in **batches that commit one by one**, so a retried or resumed run only does what is left. A killed pod's run
   resumes on another pod.
5. Report progress (`context.ReportProgressAsync(step, count, flush)`), at least at the end of each step.
6. Bad input is a `JobInputException` (never retried; `new JobInputException(result.Errors)` when the use case refused
   the input); other exceptions are retried up to `Retries`. A use case's refusal that is not about the input:
   `result.ThrowIfFailed()` (a `JobFailedException(Result)`, shown with its English messages and codes).
7. Non-concurrent jobs are protected by a `JOB_LOCK` row; anything else that only one pod may do uses `IJobLock`.
8. Times are UTC cron expressions.
9. Every table that only grows has a purge job; every service gets `<svc>.jobs.history-purge` automatically.
10. Logs carry `labels.job`; failures get an error id and an error code (docs/plans/ERROR-HANDLING-PLAN.md section 7, E5): the
    run (`JOB_RUNS.ERROR_CODE`, `errorCode` in the run DTOs) and the failure line (`error.code`) record the first code of a
    refused `Result` (`JobFailedException` / `JobInputException` with errors), `VAL-JOB-0001` for an input BB.Jobs refused,
    `BUS-JOB-0002` for a definition the worker does not have, and `SYS-PLT-0001` for anything else (timeouts included).
    Job metrics and the `JobRunsFailed` / `JobServerMissing` / `JobNotSucceeding` alerts apply automatically.

## 4. Management API and screen

- Every worker serves the same management API under `/jobs/<svc>/...` (definitions, runs, run now / at, pause, resume,
  retry, cancel), routed by Web.Bff as `/api/jobs/<svc>/...`.
- Read needs `<Svc>.Jobs.View` or `<Svc>.Jobs.Manage`; actions need `<Svc>.Jobs.Manage`, a **required**
  `Idempotency-Key`, and are audited. The permissions are declared in the API host's manifest.
- The frontend's **Administration → Background jobs** (`modules/jobs`) shows every service through one generated client.
  Its route and menu entry open for **`*.Jobs.View` OR `*.Jobs.Manage`** of any service (`anyJobsAccess` in
  `modules/jobs/permissions.ts`, used by `routes.tsx` and `nav.ts`). Its first page reads `GET /api/jobs/overview`
  (Web.Bff), which lists **only the workers registered in Web.Bff's `Jobs:Workers`**, and of those only the ones whose
  read permissions the user holds: the entry's `ViewPermission`, or its `ManagePermission` when set
  (`JobsOverviewOptions.ReadPermissions`). The buttons then follow each DTO's `actions`.

**Adding a job to an existing worker** needs nothing in Web.Bff: the worker already serves it and the overview already
lists the service.

**Onboarding a new worker** (a service's first job) also registers it in Web.Bff, in the same pull request:

1. YARP routes `jobs-<svc>`, `jobs-<svc>-openapi`, `jobs-<svc>-swagger` and a cluster `<svc>-worker` in
   `backend/BFF/Web.Bff/appsettings.json` (copy the `jobs-sales*` routes and the `sales-worker` cluster), and the
   cluster address in `backend/BFF/deploy/helm/values.yaml`
   (`ReverseProxy__Clusters__<svc>-worker__Destinations__primary__Address: "http://<svc>-worker/"`).
2. An entry in `Jobs:Workers` of the same file (`JobsOverviewOptions`, validated at start: a broken entry stops
   Web.Bff):

   ```json
   {
     "Service": "inventory",
     "Cluster": "inventory-worker",
     "ViewPermission": "Inventory.Jobs.View",
     "ManagePermission": "Inventory.Jobs.Manage",
     "Name": "Inventory",
     "NameAr": "المخزون"
   }
   ```

   `Service` is lowercase, unique and the `{service}` of `/api/jobs/{service}/...`; `Cluster` must name a
   `ReverseProxy:Clusters` entry; `ViewPermission`, `Name` and `NameAr` are required; `ManagePermission` is optional
   (a user holding only Manage then sees the service too).

3. Check: a test in `backend/Tests/Web.Bff.Tests/JobsRoutesTests.cs` like
   `Api_jobs_integration_reaches_the_integration_worker_and_the_overview_lists_it_for_its_permission`, and by hand, with
   Web.Bff and the worker running, `GET /api/jobs/overview` as a user holding `<Svc>.Jobs.View` returns an item with
   `"service": "<svc>"` and `"status": "ok"` (a user without the permission does not see it).

## 5. Deployment

- `deploy/Dockerfile.worker` and `deploy/helm/values.worker.yaml` (own Kafka user `<svc>-worker`, `migrations.enabled:
  true`, `autoscaling.enabled: false`, `terminationGracePeriodSeconds: 45`).
- `dotnet <Svc>.Worker.dll --migrate` runs the service's EF migrations, then the Hangfire `HF_` objects.
- Deploy the API release first and the worker after it, never both releases of one service at once.

## 6. Checklist: a new job

1. Command + handler + validator in Application, with tests.
2. `JobDefinition` in `<Svc>Jobs` (both languages), added to `All`.
3. Job class and input record in the worker; registered in `AddJobs`.
4. Migration for the new `JOB_LOCK` row.
5. Worker tests: wiring and input mapping (copy `Sales.Worker.Tests`).
