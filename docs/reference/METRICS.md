# Metrics

Round 3, item 5 (A-08). Every .NET service and Web.Bff exports OpenTelemetry metrics in the Prometheus format.
One Grafana dashboard shows them per service, and Prometheus alert rules watch the outbox, Kafka consumer lag, the
background jobs (background jobs plan §12, phase J8) and Integration and the gRPC spread (integration plan §15, phase I9).

## What is measured

| Area | Series (Prometheus names) | Source |
|---|---|---|
| Requests per route: rate, latency, errors | `http_server_request_duration_seconds_*` (labels `http_route`, `http_request_method`, `http_response_status_code`) | ASP.NET Core meter `Microsoft.AspNetCore.Hosting` |
| Failed answers by error code | `company_http_server_failures_total` (labels `error_code`: the catalog code, `http_response_status_code`) | BB.Observability `FailureMetrics` (meter `Company.Http`, every service, worker, gateway and Web.Bff): one count per distinct code of every Problem Details answer the host writes itself (Web.Bff counts its own answers, not a service's problem it passes on). A counter of its own rather than an `error.code` tag on `http.server.request.duration`, whose buckets would multiply per code and route; the codes are a closed list from the catalogs, so the label stays bounded ([ERROR-HANDLING-PLAN.md](../plans/ERROR-HANDLING-PLAN.md) §10, E5). Read it as `sum by (error_code) (rate(company_http_server_failures_total[5m]))`; the request line in Elasticsearch has the route, the code and the error id together |
| Calls to other services | `http_client_request_duration_seconds_*` | `System.Net.Http` |
| Runtime | `dotnet_*` (CPU, memory, GC, thread pool, exceptions), `kestrel_*` | `System.Runtime`, Kestrel |
| Oracle connection pool | `odp_number_of_active_connections`, `odp_number_of_free_connections`, `odp_number_of_pooled_connections`, …; `company_db_pool_max_size` | ODP.NET meter `Oracle.ManagedDataAccess.Core` (switched on by `PlatformDatabase.EnableConnectionPoolMetrics`); BB.Infrastructure |
| Outbox backlog | `company_outbox_pending`, `company_outbox_oldest_pending_age_seconds` (label `outbox`) | BB.Messaging `OutboxPublisher` (every pod, every 15 s) |
| Kafka consumer lag | `company_kafka_consumer_lag` (labels `consumer_group`, `topic`, `partition`) | BB.Messaging `KafkaConsumerLagMonitor` (admin client, every 30 s) |
| Permission cache | `company_permission_cache_age_seconds`, `company_permission_cache_ready`, `company_permission_cache_entries` | Platform.Authorization.Client |
| Internal gRPC calls | `grpc_server_calls_total`, `grpc_server_call_duration_seconds_*` (labels `service`, `method`, `status`, `pod` = the answering pod); `grpc_client_calls_total`, `grpc_client_call_duration_seconds_*` (labels `target`, `method`, `status`, `pod` = the caller) | BB.Grpc meter `Company.Grpc` ([INTEGRATION-PLAN.md](../plans/INTEGRATION-PLAN.md) §5.3: calls per pod show the spread; panel "gRPC calls / s per answering pod", alert `GrpcPodImbalance`) |
| Integration calls | `integration_calls_total` (labels `connection`, `operation`, `direction`: Sync, AsyncAttempt, InboundQuery; `outcome`: Success, Rejected, Invalid, Disabled, NotConfigured, Unavailable, Timeout, Forbidden), `integration_call_duration_seconds_*` (`connection`, `operation`), `integration_circuit_state` (`connection`, `operation`; 0 closed, 1 open, 2 half-open, 3 isolated; per pod) | Integration meter `Company.Integration` (Integration.Api and Integration.Worker) |
| Integration inbound | `integration_inbound_total` (labels `partner`, `event`, `outcome`: webhooks on the Gateway, mapping on the worker, partner queries) | `Company.Integration` |
| Integration backlog | `integration_async_pending` (labels `operation`, `state`: Pending, WaitingRetry, Paused, Failed), `integration_inbound_failed_current` | Integration.Worker `IntegrationBacklogMonitor` (every worker pod, every 30 s; an operation seen once keeps reporting 0) |
| Cache hits and misses | `fusioncache_cache_hit_total`, `fusioncache_cache_miss_total` (also `fusioncache_memory_*`, `fusioncache_distributed_*`) | FusionCache meter `ZiggyCreatures.Caching.Fusion` |
| Background jobs | `company_jobs_runs_total` (labels `definition`, `outcome`: succeeded, skipped, failed, timeout, cancelled), `company_jobs_run_duration_seconds_*` (label `definition`), `company_jobs_queued`, `company_jobs_failed_current`, `company_jobs_servers` | BB.Jobs `JobsMetrics` (meter `Company.Jobs`, the workers only; the three gauges are Hangfire's numbers for the service's schema, read by every pod every `Jobs:Server:StatisticsInterval`) |
| Workflow | Counted by the pod that did the work: `workflow_trigger_duration_seconds_*`, `workflow_command_retries_total`, `workflow_start_refused_total`, `workflow_messages_expired_total`. Read from the database: `workflow_cases` (labels `definition`, `status`), `workflow_jobs_backlog` and `workflow_jobs_oldest_seconds` (label `type`), `workflow_tasks_oldest_seconds` and `workflow_tasks_allocated` (labels `definition`, `queue`), `workflow_tasks_overdue`, `workflow_incidents_open`, `workflow_messages_kept`, `workflow_timers_lag_seconds` | Workflow `WorkflowMeasurements` and `WorkflowMetricsCollector` (meter `Company.Workflow`; the collector reads committed rows once a minute on every pod) |

The platform's own instruments are on meters named `Company.*` (`Company.Messaging`, `Company.Database`,
`Company.Authorization.Client`, `Company.Jobs`, `Company.Grpc`, `Company.Integration`, `Company.Http`, `Company.Workflow`). `BB.Observability.Metrics.PlatformMetrics` exports every meter named `Company.*`, so a
new instrument only needs a meter with that prefix.

The instruments of the Workflow meter are named `workflow.*`, so their series do not start with `company_`. The
architecture test that checks the series used by the alerts reads only `company_*` names: it does not check the
three Workflow rules below.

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
- **Jobs:** the job instruments carry their own `service` attribute (`sales`, `inventory`). The scrape sets `service`
  too (`sales-worker`), so Prometheus keeps the scrape's value and renames the instrument's to `exported_service`.
  Rules and panels group by `service`, i.e. by worker. `company_jobs_failed_current` counts Hangfire jobs in the
  Failed state (no retry left); it drops when an operator retries or cancels them.
- **gRPC `pod`:** BB.Grpc tags every call with its own `pod` (the host name). The scrape sets `pod` too (the
  ServiceMonitor in Kubernetes, `pod: local` in `prometheus.local.yml`), so Prometheus keeps the scrape's value and
  renames the instrument's to `exported_pod`. In Kubernetes both are the same pod. The panel prefers `exported_pod`
  (`label_replace`) and the alert groups by `service, pod, exported_pod`, so both work with or without the rename;
  `service` is the scrape's (the deployment) and the gRPC service name is `exported_service`.
- **Integration failures:** `Rejected` (the vendor said no) and `Invalid` (the caller's input) are answers;
  `Disabled` is an operator's choice. The failure ratio counts `Unavailable`, `Timeout`, `Forbidden` and
  `NotConfigured`.
- **Integration backlog:** `Failed` async requests and inbound messages stay until an operator replays them (or the
  history purge removes them after 90 days), so their alerts stay on until then, like `JobRunsFailed`.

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
  ports (`observability/metrics/prometheus.local.yml`, including `Sales.Worker` 5088, `Inventory.Worker` 5072 and
  Integration's Api 5081, Worker 5082 and Gateway 5083), and
  loads the alert rules.
- **Grafana** at <http://localhost:3000> opens read-only without signing in: Dashboards → Company → Company services.

## Alerts

Source: `backend/observability/metrics/alerts.yaml`. `deploy/observability/prometheus-rule.yaml` carries the same
groups, and `Solution.ArchitectureTests` fails when the two differ or when a `company_*` or `integration_*` series they
use does not exist in the code.

| Alert | Fires when | Severity |
|---|---|---|
| `OutboxBacklogGrowing` | there are more unsent rows than 5 minutes earlier, for 5 minutes | warning |
| `OutboxStuck` | the oldest unsent row is older than 5 minutes, for 5 minutes | critical |
| `KafkaConsumerLagGrowing` | a group's lag on a topic is higher than 5 minutes earlier, for 5 minutes | warning |
| `PermissionCacheStale` | the permission snapshots have not been confirmed for 5 minutes, for 5 minutes | warning |
| `HighServerErrorRate` | more than 5% of a service's requests answer 5xx, for 10 minutes | warning |
| `OracleConnectionPoolNearlyFull` | more than 90% of a pod's pool is in use, for 5 minutes | warning |
| `JobRunsFailed` | a worker has job runs that failed with no retry left, for 15 minutes | warning |
| `JobServerMissing` | a worker has no live job server (or every pod of it is down), for 5 minutes | critical |
| `JobNotSucceeding` | a job definition had attempts in the last 2 days but none succeeded (twice the daily interval of the recurring jobs) | warning |
| `IntegrationCallFailureRate` | more than 20% of a (connection, operation)'s calls fail (Unavailable, Timeout, Forbidden, NotConfigured), at least 0.01 calls/s, for 10 minutes | warning |
| `IntegrationCircuitOpen` | a (connection, operation)'s sync circuit is open on a pod for 5 minutes (isolated is not alerted) | warning |
| `IntegrationAsyncRequestsFailed` | an operation has async requests in `Failed`, for 5 minutes | warning |
| `IntegrationInboundFailed` | partner messages in `Failed` (mapping failed), for 5 minutes | warning |
| `GrpcPodImbalance` | one pod of a gRPC target answers more than twice its peers' average for 15 minutes (targets with more than 1 call/s) | warning |
| `WorkflowTimersStuck` | the oldest due workflow timer is more than 5 minutes late, for 5 minutes | critical |
| `WorkflowJobsNotTaken` | the oldest open job of a job type is older than an hour, for 15 minutes | warning |
| `WorkflowIncidentsOpen` | the service has open workflow incidents, for 30 minutes | warning |

The rules have unit tests (`alerts.test.yaml`): a growing backlog or lag fires, while a flat or shrinking one does not;
failed jobs, missing job servers and a job that keeps failing fire, a job that fails once and then succeeds does not;
a 33% Unavailable share fires and the same share of Rejected does not; an isolated circuit does not; a pod with 10 calls/s
against peers at 2 fires, an even spread, a single pod and a quiet target do not.
The three Workflow rules have no unit tests yet.
Run them from `backend/observability/metrics`:

```
docker run --rm -v "$PWD:/rules" --entrypoint promtool prom/prometheus:v3.5.0 test rules /rules/alerts.test.yaml
```

## The dashboard

`deploy/observability/dashboards/company-services.json` is generated by `make_dashboard.py` in the same folder. Edit
the script and run `python make_dashboard.py company-services.json`. It has one row each for requests, runtime, the
Oracle pool, messaging, caches, background jobs (attempts by outcome, p95 attempt duration, queued / failed /
servers) and integration (calls by outcome, failure ratio, p95 duration, gRPC calls per answering pod, circuit state,
async requests by state and inbound failures), and a service picker that reads the `service` label.
