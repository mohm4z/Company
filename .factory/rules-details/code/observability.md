# Observability: logs, error ids, traces, metrics, alerts

What every service must emit so a problem can be found from the user's reference number to the line of code.
Binding rules: Article 9 below. Design: [docs/plans/LOGGING-PLAN.md](../../../docs/plans/LOGGING-PLAN.md),
[docs/reference/METRICS.md](../../../docs/reference/METRICS.md).

---

## Article 9. Observability is part of the feature

9.1 Code logs with `ILogger<T>` and **message templates** only, never string interpolation. *Enforced by:* `CA2254` as
an error in `Directory.Build.props`. Only `BB.Observability` references Serilog or Elastic packages.

9.2 Logs MUST NOT contain request/response bodies, headers, tokens, cookies, passwords, connection strings, or personal
data beyond `user.id`.

9.3 Every host calls `AddPlatformObservability("<service>")` and `UsePlatformObservability()`.
*Enforced by:* `ObservabilityRulesTests`.

9.4 A new metric is created on a `Meter` whose name starts with `Company.` (BB.Observability exports every `Company.*`
meter). An alert or a dashboard panel uses the **Prometheus series**, not the instrument name: meter `Company.Messaging`,
instrument `company.outbox.oldest_pending_age` (unit `s`) → series `company_outbox_oldest_pending_age_seconds`
([observability.md «Metrics»](#5-metrics)). *Enforced by:* `MetricsDeployRulesTests`, which checks that every `company_*`
and `integration_*` series in `alerts.yaml` and the dashboard matches an instrument name in code with a known suffix. It
does not check the meter name or the live `/metrics` output; check those by hand.

---
## 1. Wiring (every host)

```csharp
builder.AddPlatformObservability("<service-name>");   // first line after CreateBuilder
...
app.UsePlatformObservability();                       // first middleware
```

The service name is lower case and matches the deployable (`sales`, `sales-worker`, `web-bff`). This gives every host:
ECS JSON logs (direct to Elasticsearch in Development, stdout in production), one request line per call, the error id
on every unexpected failure, W3C trace propagation over HTTP, Kafka and jobs, Problem Details, and `/metrics`.
*Enforced by:* `ObservabilityRulesTests`.

Never in a service: `AddProblemDetails()`, `UseExceptionHandler()`, a Serilog or Elastic package, a custom log sink,
a second metrics exporter.

## 2. Writing logs

```csharp
logger.LogInformation("Published {EventType} {MessageId} to {Topic}", eventType, messageId, topic);   // yes
logger.LogInformation($"Published {eventType} to {topic}");                                          // NO (CA2254 = error)
```

- `ILogger<T>` only, with **message templates** and named PascalCase placeholders; they become fields
  (`labels.EventType`).
- Repeated or hot-path lines: `[LoggerMessage(EventId = n, Level = ..., Message = "...")] static partial void X(...)`.
- Never log an object whole (`{@Customer}`), a request/response body, headers, tokens, cookies, passwords, connection
  strings, or personal data (names, e-mails, phones). The user is `user.id` only, added automatically.
- Use scopes (`logger.BeginScope(...)`) for values that belong to every line of a unit of work.

| Level | When |
|---|---|
| `Debug` | Detail for a developer, off in production |
| `Information` | A business-relevant step happened (published, consumed, job finished); every request line of a 2xx/4xx |
| `Warning` | Something degraded but handled (fail-safe cache value, retry, a refused partner call); the request line of a failed request |
| `Error` | An unexpected failure that needs a person: exactly **one** document per error id, with the exception |
| `Critical` | The process cannot continue |

- 4xx answers are **not** errors: no error id, no `Error` log.
- The request line of every Problem Details answer carries its codes (docs/plans/ERROR-HANDLING-PLAN.md section 10, E5):
  `error.code` (the most severe one, ECS) and `labels.error_codes` (all of them, comma-separated, when there are
  several), next to `error.id` for a failure that has one. Nothing to write in a service: `AddPlatformObservability`
  takes them from the answer. Kafka (`.dlq` headers and log scope), job runs and the gRPC client interceptor put
  `error.code` and `error.id` on their failure lines too.
- Do not log and rethrow; do not log the same exception twice. Let `BB.Observability` log unhandled exceptions.
- When you catch a technical failure to turn it into `Error.Unavailable`, log it once at `Error`/`Warning` with an error
  id and put that id in the error, so the user's message and the log meet.

## 3. Error id and the user's reference

- Every unexpected failure gets an error id `XXXX-XXXX` (Crockford base32), logged and returned in the `500` Problem
  Details (and a `503` whose cause was logged) with the `traceId` and its code (`SYS-PLT-0001` for a `500`).
  Consumers, the outbox publisher, gRPC calls, hosted loops and jobs create one for their failures too.
- The frontend's `ErrorAlert` shows the error code and, for a `500` / `503`, the error id as the "reference number";
  support finds it in Kibana with **Error by id**, then the whole request with **Request story** (same `trace.id`).
  [ERROR-CATALOG.md](../../../docs/reference/ERROR-CATALOG.md) says what a code means and what the user was told.
- Error answers never carry exception details, in any environment.
- Runbook: `backend/README.md` "Runbook: find an error by its reference".

## 4. Traces

- The browser starts the trace (`traceparent` on every call). `Web.Bff`, services, the outbox (stored with the row),
  Kafka headers and consumers continue it; background jobs start their own.
- `trace.id` equals the audit trail's correlation id.
- Never create your own correlation-id header.

## 5. Metrics

- Exposed at `/metrics` (Prometheus format, port 8080, only to direct requests, not through the gateway).
- Built in: requests per route, runtime, HTTP client, Oracle pool, outbox backlog and age, consumer lag, cache, gRPC
  calls per pod, jobs, Integration, and failed answers by error code (`company_http_server_failures_total{error_code,
  http_response_status_code}`, meter `Company.Http`, one count per distinct code of each Problem Details answer the
  host writes itself; a counter of its own so the request histogram gets no per-code buckets).
- A new metric: create it on a `Meter` whose name starts with `Company.` (`BB.Observability/Metrics/PlatformMetrics.cs`
  subscribes to `Company.*`, so nothing else is registered), and keep label values bounded (never ids, users or free
  text). Three different names are involved; this is one real example (`BB.Messaging/MessagingMetrics.cs` and
  `backend/observability/metrics/alerts.yaml`, alert `OutboxStuck`):

  | Name | Where it is written | Example |
  |---|---|---|
  | Meter | `new Meter(MeterName)` in code | `Company.Messaging` |
  | Instrument | `Meter.CreateObservableGauge("<name>", ..., unit: "s")` in code: lower case, dotted, no unit in the name, prefixed by its family: `company.` for the building blocks, `integration.` for `Company.Integration`, `workflow.` for `Company.Workflow` | `company.outbox.oldest_pending_age`, unit `s` |
  | Prometheus series | alerts, dashboard panels, PromQL: the exporter turns dots into underscores and appends the unit (`_seconds`), `_total` for counters and `_bucket` / `_sum` / `_count` for histograms | `company_outbox_oldest_pending_age_seconds` |

  A second family, for contrast: the meter `Company.Workflow` (`Workflow.Infrastructure/Workers/WorkflowMetricsCollector.cs`)
  publishes gauges such as `workflow.cases`, `workflow.jobs.backlog`, `workflow.jobs.oldest` (unit `s`) and
  `workflow.timers.lag` (unit `s`), exported as `workflow_cases`, `workflow_jobs_backlog`,
  `workflow_jobs_oldest_seconds` and so on. `PlatformMetrics` exports every `Company.*` meter, so the family prefix of
  the instrument, not the meter name, decides the series prefix.

  Follow the naming of [docs/reference/METRICS.md](../../../docs/reference/METRICS.md). After adding one, run the service and read
  `curl http://localhost:<port>/metrics` directly (not through Web.Bff, which answers `404`) to see the exact series
  name before you write an alert or a panel.
- A new dashboard panel: edit `backend/deploy/observability/dashboards/make_dashboard.py` and regenerate
  `company-services.json`. Never hand-edit the JSON.
- A new alert: add it to `backend/observability/metrics/alerts.yaml` **and** `backend/deploy/observability/prometheus-rule.yaml`
  (same groups), with a unit test in `alerts.test.yaml` (promtool in CI) and a `severity` label.
- *Enforced by:* `MetricsDeployRulesTests` and the CI job `alert-rules` (promtool). `MetricsDeployRulesTests` checks
  that `alerts.yaml` and `prometheus-rule.yaml` carry the same groups, and that every series starting with `company_`
  or `integration_` used in `alerts.yaml` or the dashboard equals an instrument name found in code (dots → underscores)
  plus one of the suffixes `""`, `_total`, `_seconds`, `_seconds_bucket`, `_seconds_sum`, `_seconds_count`. Those two
  prefixes are the coverage of this static test today, not the list of exported families: it does **not** check
  `workflow_*` or other families (`http_*`, `odp_*`, …), the meter name, other units, or that the series is really
  exported; the `/metrics` check above covers that. An alert or panel on a `workflow_*` series is checked only by
  that manual read.

## 6. Health

| Endpoint | Meaning | Probe |
|---|---|---|
| `/health` | The process is up (anonymous, excluded from the API document and request logs) | liveness, startup |
| `/health/ready` | Ready to serve: Oracle reachable, permission snapshot loaded (and job storage for workers) | readiness |

Add a readiness check for any new hard dependency through the platform registration (`AddPlatformDatabaseReadiness`),
not a custom endpoint.

## 7. Audit vs technical logs

| | Audit trail (`Audit` service) | Technical logs (Elasticsearch) |
|---|---|---|
| For | Business users, compliance: who changed what | Developers and support: why it failed |
| Holds | Old/new values, names | `user.id`, templates, exceptions |
| How | `IsAuditable(...)` in EF, Identity security events | `ILogger<T>` |
| Kept | 2 years (retention job) | 14 days dev, 30 days production (ILM) |

Never use logs as an audit trail, and never put technical noise in the audit trail.
