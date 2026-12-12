# Metrics

Round 3, item 5 (A-08). Every .NET service and Web.Bff exports OpenTelemetry metrics in the Prometheus format.
One Grafana dashboard shows them per service, and Prometheus alert rules watch the outbox, Kafka consumer lag and the
background jobs (background jobs plan §12, phase J8).

## What is measured

| Area | Series (Prometheus names) | Source |
|---|---|---|
| Requests per route: rate, latency, errors | `http_server_request_duration_seconds_*` (labels `http_route`, `http_request_method`, `http_response_status_code`) | ASP.NET Core meter `Microsoft.AspNetCore.Hosting` |
| Calls to other services | `http_client_request_duration_seconds_*` | `System.Net.Http` |
| Runtime | `dotnet_*` (CPU, memory, GC, thread pool, exceptions), `kestrel_*` | `System.Runtime`, Kestrel |
| Oracle connection pool | `odp_number_of_active_connections`, `odp_number_of_free_connections`, `odp_number_of_pooled_connections`, …; `company_db_pool_max_size` | ODP.NET meter `Oracle.ManagedDataAccess.Core` (switched on by `PlatformDatabase.EnableConnectionPoolMetrics`); BB.Infrastructure |
| Outbox backlog | `company_outbox_pending`, `company_outbox_oldest_pending_age_seconds` (label `outbox`) | BB.Messaging `OutboxPublisher` (every pod, every 15 s) |
| Kafka consumer lag | `company_kafka_consumer_lag` (labels `consumer_group`, `topic`, `partition`) | BB.Messaging `KafkaConsumerLagMonitor` (admin client, every 30 s) |
| Permission cache | `company_permission_cache_age_seconds`, `company_permission_cache_ready`, `company_permission_cache_entries` | Platform.Authorization.Client |
| Workflow: what waits | `company_workflow_timers_due`, `company_workflow_timers_oldest_due_age_seconds` (timer lag), `company_workflow_timers_failed`, `company_workflow_jobs_open` and `company_workflow_jobs_oldest_age_seconds` (label `job_type`), `company_workflow_tasks_waiting` and `company_workflow_tasks_oldest_waiting_age_seconds` (labels `definition`, `queue`), `company_workflow_tasks_overdue_open`, `company_workflow_incidents_open` (label `kind`), `company_workflow_messages_kept`, `company_workflow_backlog_sample_age_seconds` | Workflow meter `Company.Workflow`, from `BacklogSampler` (every pod, every 30 s) |
| Workflow: what a pod did | `company_workflow_cases_started_total`, `_completed_total`, `_cancelled_total` (label `definition`), `company_workflow_trigger_duration_seconds_*` (label `outcome`), `company_workflow_pipeline_retries_total`, `company_workflow_tasks_allocated_total` (labels `definition`, `queue`), `company_workflow_tasks_overdue_total`, `company_workflow_messages_expired_total`, `company_workflow_rounds_runs_total` (labels `round`, `outcome`: completed, partial, deferred, failed) | Workflow meter `Company.Workflow` |
| Cache hits and misses | `fusioncache_cache_hit_total`, `fusioncache_cache_miss_total` (also `fusioncache_memory_*`, `fusioncache_distributed_*`) | FusionCache meter `ZiggyCreatures.Caching.Fusion` |
| Background jobs | `company_jobs_runs_total` (labels `definition`, `outcome`: succeeded, skipped, failed, timeout, cancelled), `company_jobs_run_duration_seconds_*` (label `definition`), `company_jobs_queued`, `company_jobs_failed_current`, `company_jobs_servers` | BB.Jobs `JobsMetrics` (meter `Company.Jobs`, the workers only; the three gauges are Hangfire's numbers for the service's schema, read by every pod every `Jobs:Server:StatisticsInterval`) |

The platform's own instruments are on meters named `Company.*` (`Company.Messaging`, `Company.Database`,
`Company.Authorization.Client`, `Company.Jobs`). `BB.Observability.Metrics.PlatformMetrics` exports every meter named `Company.*`, so a
new instrument only needs a meter with that prefix.

Gauges such as the outbox backlog and the consumer lag are reported by every pod of a service with the same value.
Read them with `max by (...)`, as the dashboard and the alerts do.

### Notes on the sources

- **Consumer lag** comes from the brokers: the group's committed offsets against the partitions' latest offsets. The
  monitor has its own admin client, so the lag keeps growing when a consumer is stuck. It covers the inbox group
  (`Kafka:ConsumerGroupId`) and Notification's `notification-realtime` group (`AddKafkaConsumerLag`). The
  permission-snapshot and topic-manifest consumers commit no offsets; the permission cache age covers the first.
- **Oracle pool:** ODP.NET tags each pool measurement with the process and the connection string without its password.
  A view drops every tag, so the database user and host never reach Prometheus.
- **Outbox:** each pod counts the unsent rows at most every 15 s, whether or not it holds the publish lock. The gauge
  stays current even when the pod that holds the lock is the stuck one.
- **Workflow:** readiness says a pod can serve, not that work moves. A growing `company_workflow_timers_oldest_due_age_seconds`
  with ready pods means the timers round is stuck or too slow; `company_workflow_rounds_runs_total{outcome="failed"}` and
  `{outcome="partial"}` say which round; `company_workflow_backlog_sample_age_seconds` grows when a pod cannot read the
  backlog at all. The ages are counted against the clock at scrape time, so they grow between two samples. The same
  view, read at the moment of the call, is `GET /v1/operations/backlog` (permission `Workflow.Operations.Read`).
- **Jobs:** the job instruments carry their own `service` attribute (`sales`, `inventory`). The scrape sets `service`
  too (`sales-worker`), so Prometheus keeps the scrape's value and renames the instrument's to `exported_service`.
  Rules and panels group by `service`, i.e. by worker. `company_jobs_failed_current` counts Hangfire jobs in the
  Failed state (no retry left); it drops when an operator retries or cancels them.

## The endpoint

`GET /metrics` on the service's own port (`containerPort`, 8080). It is answered only to direct requests. A request
with forwarding headers (`X-Forwarded-For`, `X-Forwarded-Host`, `X-Forwarded-Proto`, `Forwarded`) came through the
ingress or Web.Bff's proxy and is not served. That keeps Web.Bff's own metrics, and every service's
`/api/<service>/metrics`, unreachable from outside. Scrapes get no request log line.

The exporter package `OpenTelemetry.Exporter.Prometheus.AspNetCore` is still a beta upstream: the ASP.NET Core
Prometheus exporter has never had a stable release. If that becomes a problem, switch to the OTLP exporter and an
OpenTelemetry Collector. The instruments and names stay the same.

## Kubernetes

- **Scraping:** the Helm chart (`deploy/helm/platform-service`) creates a `ServiceMonitor` per service.
  - Settings: `metrics.serviceMonitor`; add the labels your Prometheus selects on in `labels`, e.g.
    `release: kube-prometheus-stack`.
  - It sets the `service` label from `app.kubernetes.io/name`. Every panel and alert groups by that label.
  - Without the Prometheus Operator, set `metrics.serviceMonitor.enabled: false`. The pods then get
    `prometheus.io/*` annotations, and your scrape config must set `service` itself.
  - The frontend sets `metrics.enabled: false`.
- **Alert rules and dashboard:** `kubectl apply -k backend/deploy/observability -n monitoring`. This applies the
  `PrometheusRule` and a ConfigMap with the dashboard, labelled `grafana_dashboard: "1"` for Grafana's sidecar.

## Locally

```
docker compose -f backend/docker-compose.metrics.yml up -d
```

- **Prometheus** at <http://localhost:9090> scrapes the services you run with `dotnet run`, on their launchSettings
  ports (`observability/metrics/prometheus.local.yml`, including `Sales.Worker` 5088 and `Inventory.Worker` 5072), and
  loads the alert rules.
- **Grafana** at <http://localhost:3000> opens read-only without signing in: Dashboards → Company → Company services.

## Alerts

Source: `backend/observability/metrics/alerts.yaml`. `deploy/observability/prometheus-rule.yaml` carries the same
groups, and `Solution.ArchitectureTests` fails when the two differ or when a `company_*` series they use does not
exist in the code.

| Alert | Fires when | Severity |
|---|---|---|
| `OutboxBacklogGrowing` | there are more unsent rows than 5 minutes earlier, for 5 minutes | warning |
| `OutboxStuck` | the oldest unsent row is older than 5 minutes, for 5 minutes | critical |
| `KafkaConsumerLagGrowing` | a group's lag on a topic is higher than 5 minutes earlier, for 5 minutes | warning |
| `PermissionCacheStale` | the permission snapshots have not been confirmed for 5 minutes, for 5 minutes | warning |
| `HighServerErrorRate` | more than 5% of a service's requests answer 5xx, for 10 minutes | warning |
| `OracleConnectionPoolNearlyFull` | more than 90% of a pod's pool is in use, for 5 minutes | warning |
| `WorkflowTimersStuck` | the oldest due Workflow timer is more than 5 minutes late, for 5 minutes | critical |
| `WorkflowRoundFailing` | runs of a Workflow background round end with an error, for 10 minutes | warning |
| `WorkflowJobsNotTaken` | the oldest open job of a type is older than 30 minutes, for 5 minutes | warning |
| `WorkflowIncidentsOpen` | Workflow incidents stay open, for 15 minutes | warning |
| `WorkflowBacklogNotRead` | no Workflow pod has read the backlog for 5 minutes, for 5 minutes | warning |
| `JobRunsFailed` | a worker has job runs that failed with no retry left, for 15 minutes | warning |
| `JobServerMissing` | a worker has no live job server (or every pod of it is down), for 5 minutes | critical |
| `JobNotSucceeding` | a job definition had attempts in the last 2 days but none succeeded (twice the daily interval of the recurring jobs) | warning |

The rules have unit tests (`alerts.test.yaml`): a growing backlog or lag fires, while a flat or shrinking one does not;
failed jobs, missing job servers and a job that keeps failing fire, a job that fails once and then succeeds does not.
The five `Workflow*` rules have none yet.
Run them from `backend/observability/metrics`:

```
docker run --rm -v "$PWD:/rules" --entrypoint promtool prom/prometheus:v3.5.0 test rules /rules/alerts.test.yaml
```

## The dashboard

`deploy/observability/dashboards/company-services.json` is generated by `make_dashboard.py` in the same folder. Edit
the script and run `python make_dashboard.py company-services.json`. It has one row each for requests, runtime, the
Oracle pool, messaging, caches and background jobs (attempts by outcome, p95 attempt duration, queued / failed /
servers), and a service picker that reads the `service` label.
