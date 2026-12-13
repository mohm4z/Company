# Recipe H. A new background job

**A job in a service that already has a worker:** [background-jobs.md «Checklist: a new job»](../background-jobs.md#6-checklist-a-new-job) only. The jobs
screen already lists the service.

**A service's first job (onboarding a new worker):** background-jobs.md «Checklist: a new job», plus:

1. The worker host `<Svc>.Worker` (copy `Sales.Worker`: `<Svc>WorkerHost`, `Program.cs` with `--migrate`),
   `Add<Svc>Persistence` split from the API-only registrations, `ApplyJobHistory()` and `JobLockConfiguration` in the
   `DbContext`.
2. `<Svc>.Jobs.View` / `<Svc>.Jobs.Manage` in the API host's permission manifest (English and Arabic).
3. `Dockerfile.worker`, `values.worker.yaml`, a `<svc>-worker` Kafka user, the CI image, the next dev port in
   `launchSettings.json`.
4. Web.Bff: routes `jobs-<svc>*`, cluster `<svc>-worker` (appsettings and Helm values), **and** the `Jobs:Workers`
   entry with `Service`, `Cluster`, `ViewPermission`, `ManagePermission`, `Name`, `NameAr`
   ([background-jobs.md «Management API and screen»](../background-jobs.md#4-management-api-and-screen)). Without that entry the worker's API works, but the
   jobs screen never shows the service.
5. Verify: a `JobsRoutesTests` case, and `GET /api/jobs/overview` as a user with `<Svc>.Jobs.View` lists `<svc>` with
   status `ok`.
