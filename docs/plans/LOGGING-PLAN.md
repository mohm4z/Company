# Technical Logging Plan

| | |
|---|---|
| Status | **Done** (2026-12-08). Phases L0–L5 built (see the "As built" notes in §5, §6, §7, §8, §9, §10 and §13); what was left out or found along the way is §14 |
| Date | 2026-12-08 |
| Scope | `BB.Observability` (empty today), trace propagation in `BB.Messaging`, adoption in every service (business and platform) and in `Web.Bff`, Elasticsearch + Kibana in Docker, and the error reference in the frontend |
| Related | [AUDIT-PLAN.md](AUDIT-PLAN.md): business audit trail (who changed what). This plan is the technical side (what went wrong, and where) |

The plan in one paragraph: every service writes its technical logs through the usual `ILogger<T>`, and a new building
block, **`BB.Observability`**, turns them into **ECS JSON documents in Elasticsearch**, read with **Kibana**. One
**trace id** (W3C `traceparent`) follows a user action from the browser through `Web.Bff`, the service, Kafka and the
consumers, so every log line of that action can be found together. When something fails unexpectedly the server
creates a short **error id** (`7K3Q-9XMA`), logs it with the exception and returns it in the problem details; the
frontend shows it to the user ("reference 7K3Q-9XMA"), and support pastes it into Kibana to find the error and, through
its trace id, the whole story of the request. There is no logs screen in our own dashboard: Kibana is the screen.

---

## Contents

1. [Decisions](#1-decisions)
2. [Where we start from](#2-where-we-start-from)
3. [Architecture](#3-architecture)
4. [What a log document contains](#4-what-a-log-document-contains)
5. [The building block: BB.Observability](#5-the-building-block-bbobservability)
6. [Error id](#6-error-id)
7. [One trace across HTTP, Kafka and background jobs](#7-one-trace-across-http-kafka-and-background-jobs)
8. [Elasticsearch and Kibana](#8-elasticsearch-and-kibana)
9. [Production: shipping the logs](#9-production-shipping-the-logs)
10. [Frontend](#10-frontend)
11. [Security requirements](#11-security-requirements)
12. [Runbook: find an error by its id](#12-runbook-find-an-error-by-its-id)
13. [Phases and deliverables](#13-phases-and-deliverables)
14. [Still open](#14-still-open)
15. [Out of scope](#15-out-of-scope)

---

## 1. Decisions

| # | Topic | Decision |
|---|---|---|
| L1 | Store and screen | **Elasticsearch + Kibana**, self-managed, official Elastic images, run with **Docker** (dev: one compose file next to the Kafka one). **No logs screen in our dashboard**: Kibana is the screen. Elastic **Basic** (free) license: everything used here (security, ILM, data streams, Discover, index-threshold rules) is in Basic. |
| L2 | API in code | Code logs with **`ILogger<T>` only** (Microsoft.Extensions.Logging), with message templates and named placeholders, as today. **Serilog is used only inside `BB.Observability`** as the logging provider that formats and sends; no other project references Serilog or Elastic packages. |
| L3 | Levels | The levels stay where they are today: the **`Logging:LogLevel`** section of `appsettings` (filtered by Microsoft.Extensions.Logging before Serilog, so a change in the file applies without a restart). |
| L4 | Format | **ECS** (Elastic Common Schema) JSON, so Kibana understands the fields without hand-written mappings (§4). |
| L5 | Transport | **Development:** each service sends **directly** to Elasticsearch (`Elastic.Serilog.Sinks`, buffered, data streams) and also writes readable text to its console. **Production:** each service writes **ECS JSON to stdout**, and an **Elastic Agent (or Filebeat)** on the container host ships it (§9), so a slow or stopped Elasticsearch never touches a service. Switched by configuration only, no code change. |
| L6 | Correlation | **W3C trace context.** The **browser starts the trace** (sends `traceparent` on every call); `Web.Bff` and the services keep it; the outbox stores it and Kafka carries it; consumers continue it; background jobs start their own. `trace.id` is the key that joins everything, and it is the same value as the audit trail's `CorrelationId`. |
| L7 | Error id | A **short id created by the server**: 8 characters, Crockford base32, shown as `XXXX-XXXX` (`7K3Q-9XMA`). Created for **every error-level failure**: unhandled exceptions (500), `Web.Bff` proxy failures (502, 503, 504), and failures in Kafka consumers, the outbox publisher and background jobs. **Shown to the user only for 5xx answers.** Returned together with the trace id. |
| L8 | Client errors | **4xx answers (validation, not found, conflict, 401, 403) get no error id and are not errors in the logs**: they are logged as one `Information` request line. The user already gets a clear message for them. |
| L9 | One error, one document | Exactly **one `Error` document per error id**, holding the exception and stack trace. The request summary line of a failed request is `Warning` and carries the same `error.id`, so "all errors" in Kibana counts each failure once. |
| L10 | Retention | Elasticsearch **ILM**: **14 days in development, 30 days in production**, rollover every day or at 10 GB per shard. Configurable. |
| L11 | Tracing / APM | **Later.** We use `Activity` and W3C `traceparent` now, which are what OpenTelemetry builds on, so adding OpenTelemetry tracing and Elastic APM later changes no service code. |
| L12 | Browser errors | **Phase L5** (decided 2026-12-08, replaces "not in this plan"): JavaScript errors of **signed-in users only** are sent to `Web.Bff` and stored as `web-frontend` logs, with an error id the user sees on the error page (§10 "Browser errors"). Errors before sign-in are not sent. |
| L13 | Security | Elasticsearch security **on, also in development** (users and passwords), TLS off in development only. Each service writes with a **write-only** account. No request bodies, headers, tokens, cookies or passwords in logs; the user is identified by **`user.id` only** (§11). |

---

## 2. Where we start from

- **`BB.Observability` exists and is empty** (only its `.csproj`). No Serilog, no OpenTelemetry, no Elasticsearch
  anywhere. Services log to the console with the default ASP.NET Core logger.
- **Error handling** is the same three lines in every `Program.cs` (Sales, Inventory, Identity, Authorization, Audit,
  Web.Bff): `AddProblemDetails()`, `UseExceptionHandler()`, `UseStatusCodePages()`. An unhandled exception becomes a
  500 problem with a `traceId` extension. That `traceId` is the full W3C id (`00-<trace>-<span>-01`), not the bare
  trace id.
- **`Result` failures** become 400 / 404 / 409 problems in `BB.Web/ResultHttpExtensions.cs`, with `codes`. They stay as
  they are.
- **Frontend:** `shared/api/httpClient.ts` sends an `X-Correlation-Id` (a new UUID per call) that **no service reads**.
  `AppErrorBoundary` shows "Reference: {id}" from `problem.traceId ?? correlationId`, but only on route errors; failed
  saves and `LoadError` show no reference. The i18n key `errors.reference` exists in Arabic and English.
- **Audit:** `AuditSaveChangesInterceptor` records `Activity.Current`'s trace id as `CorrelationId`, so audit records
  and logs can already be joined for HTTP requests.
- **Kafka breaks the chain:** `OutboxMessage` has no trace column, `OutboxPublisher` sends only `message-id` and
  `event-type` headers, and `KafkaInboxConsumer` handles each message with no `Activity`, so a consumer's logs (and the
  audit records it causes) have no link to the request that produced the event. `ManifestPublisher`
  (`Platform.Authorization.Client`) produces directly, also without trace headers.
- **Outboxes** exist in Sales, Inventory, Identity and Authorization (`OUTBOX_MESSAGES`).
- **Background services:** `OutboxPublisher`, `KafkaInboxConsumer` subclasses, `AuditRetentionJob`,
  `SnapshotReconciler`, `SnapshotConsumer`, `ManifestPublisher`.
- **Docker** (Docker Desktop, 16 GB, 14 CPUs) already runs `company-oracle` and `company-kafka` / `company-kafka-ui`.
  Free host ports used below: 9200 (Elasticsearch) and 5601 (Kibana).
- `Solution.ArchitectureTests` holds only a placeholder test.

---

## 3. Architecture

```mermaid
flowchart LR
    SPA[React SPA] -->|"traceparent"| BFF[Web.Bff]
    BFF -->|"traceparent (YARP)"| SVC["Services: Sales, Inventory, Identity, AuthZ, Audit, ..."]
    SVC -->|"outbox row + TRACE_PARENT"| K[(Kafka)]
    K -->|"traceparent header"| CON[Consumers in any service]

    BFF & SVC & CON -->|"ILogger → BB.Observability (Serilog, ECS JSON)"| OUT{{"dev: direct sink<br/>prod: stdout → Elastic Agent"}}
    OUT --> ES[(Elasticsearch<br/>logs-company.*)]
    ES --> KIB[Kibana]
    DEV[Developers / support] --> KIB
```

| Component | Responsibility |
|---|---|
| `BB.Observability` (every service and `Web.Bff`) | Logging provider (Serilog), ECS format, sinks from config, enrichment (service, environment, trace, user), request summary line, exception handler with error id, problem details shape. |
| `BB.Messaging` | Stores the trace context with each outbox message, sends it as a Kafka header, and continues it in consumers. |
| `Web.Bff` | Keeps the browser's trace, passes it to the services (YARP does by default), turns proxy failures into problems with an error id. |
| Elasticsearch | Stores logs in data streams `logs-company.<service>-<environment>` with ILM retention. |
| Kibana | Discover, the `Company logs` data view, saved searches; later alert rules. |
| Frontend | Starts the trace, shows the error reference, copies it. |

---

## 4. What a log document contains

ECS field names, so Kibana's Discover, filters and later APM work without custom mappings.

| Field | Example | Source |
|---|---|---|
| `@timestamp` | `2026-12-08T14:03:11.482Z` | Serilog |
| `log.level` | `Information`, `Warning`, `Error` | `ILogger` |
| `log.logger` | `Sales.Application.Features.Customers.CreateCustomerHandler` | logger category |
| `message` | `Published WarehouseUpdated 6f1c… to inventory.warehouses.v1 …` | rendered template |
| `message_template` / `labels.*` | template and its named values (`EventType`, `Topic`, ...) | template placeholders |
| `service.name` | `sales` | `AddPlatformObservability("sales")` |
| `service.version` | `1.0.0+a541fc6` | entry assembly informational version |
| `service.environment` | `development`, `production` | `IHostEnvironment` |
| `host.name` | container or machine name | runtime |
| `trace.id` | `4bf92f3577b34da6a3ce929d0e0e4736` | `Activity.Current` |
| `span.id` / `transaction.id` | `00f067aa0ba902b7` | `Activity.Current` |
| `user.id` | `3f2a…` (the `sub` of the token) | signed-in user; empty for anonymous and system work |
| `http.request.method`, `url.path`, `http.route`, `http.response.status_code`, `event.duration` | `GET`, `/customers/3f2a…`, `/customers/{id}`, `500`, `41000000` (ns) | request summary line only (§5) |
| `error.id` | `7K3Q-9XMA` | §6 |
| `error.type`, `error.message`, `error.stack_trace` | `Oracle.ManagedDataAccess.Client.OracleException`, ... | the logged exception |
| `labels.kafka_topic`, `labels.kafka_partition`, `labels.kafka_offset`, `labels.message_id`, `labels.event_type` | | consumer and publisher scopes (§7) |
| `labels.job` | `audit-retention` | background job scope (§7) |

Rules:

- **Message templates, never string interpolation** (`LogInformation("Created customer {CustomerId}", id)`), so values
  are separate fields. A Roslyn analyzer warning (CA2254) is turned into an error in `Directory.Build.props`.
- Logger **scopes** (`BeginScope`) become fields on every line inside them.
- Values are what the template gives; **no object is serialized whole** (no `{@Customer}`), so nothing leaks by
  accident (§11).

---

## 5. The building block: BB.Observability

### Use in a service

Two lines in each `Program.cs`, replacing `AddProblemDetails()`, `UseExceptionHandler()` and `UseStatusCodePages()`:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddPlatformObservability("sales");          // logging provider, enrichers, problem details, exception handler
...
var app = builder.Build();
app.UsePlatformObservability();                     // first middleware: exception handler, status pages, request line
app.UseGatewayForwardedHeaders();
...
```

`Web.Bff` calls the same two, plus `MapReverseProxy` gets the proxy error handling of §6.

### Configuration

```jsonc
"Observability": {
  "Console": { "Format": "Text" },                  // Text (readable, dev) | Ecs (JSON, production)
  "Elasticsearch": {
    "Enabled": false,                                // true in appsettings.Development.json
    "Endpoints": [ "http://localhost:9200" ],
    "Username": "company-logs-writer",               // or ApiKey
    "Password": "",
    "ApiKey": "",
    "Namespace": ""                                  // data stream namespace; default = environment name, lower case
  },
  "RequestLogging": {
    "Enabled": true,
    "ExcludePaths": [ "/health", "/openapi", "/swagger" ]   // prefixes: /health also covers /health/ready
  }
}
```

- Development: `Console:Format = Text`, `Elasticsearch:Enabled = true` with the dev writer password from the compose
  file (like the Oracle dev passwords already in `appsettings.Development.json`).
- Production: `Console:Format = Ecs`, `Elasticsearch:Enabled = false` (the agent ships stdout, §9).
- Invalid configuration (sink enabled with no endpoint, unknown format) **stops the service at startup**, like other
  options validation in the solution.

### What it registers

1. **Logging provider.** Clears the default providers and adds one Serilog logger (`Serilog.Extensions.Logging`) at
   minimum level `Verbose`; filtering stays with `Logging:LogLevel` (L3). Sinks:
   - Console: plain text (dev) or `EcsTextFormatter` JSON (production).
   - Elasticsearch (`Elastic.Serilog.Sinks`): data stream `logs-company.<service>-<namespace>`, **`BootstrapMethod.None`**
     (the index template belongs to the setup job, §8, so the writer account needs no admin right), buffered in
     memory, sent in batches. When Elasticsearch is down or slow the buffer fills and **new lines are dropped, never
     waited for**; the drop count is written once a minute to the console (Serilog `SelfLog`). A service never fails
     to start or answer because of Elasticsearch.
   - The logger is disposed by the host on shutdown, which flushes the buffer.
2. **Enrichers:** `service.name`, `service.version`, `service.environment`, `host.name`, `trace.id` / `span.id` from
   `Activity.Current`, `user.id` from the signed-in user (`IHttpContextAccessor`, claim `sub`).
3. **Default levels** added when `Logging:LogLevel` does not name them: `Microsoft.AspNetCore` = `Warning` (the request
   line replaces its per-request logs), `Microsoft.EntityFrameworkCore` = `Warning`, `System.Net.Http.HttpClient` =
   `Warning`, `Yarp` = `Warning`, `Microsoft.Hosting.Lifetime` = `Information`. Development keeps
   `Microsoft.EntityFrameworkCore.Database.Command` = `Information` as today.
4. **Request summary line** (our own small middleware, so it goes through `ILogger` and its filters): one line per
   request when it ends.
   - `HTTP {Method} {Route} answered {StatusCode} in {Elapsed} ms`, with the `http.*`, `url.path`, `event.duration`
     fields of §4, `user.id`, and `error.id` when there is one.
   - Level: `Information` below 500; `Warning` for 5xx (L9). A request cancelled by the client (`499`) is
     `Information`.
   - Paths starting with an `ExcludePaths` entry are not logged (health, readiness, OpenAPI, Swagger).
   - Never logs query strings of routes marked sensitive (`/connect/*` in Identity, `/bff/auth/*` in `Web.Bff`: they
     carry codes and tokens), headers or bodies.
5. **Exception handler** `PlatformExceptionHandler : IExceptionHandler` (§6).
6. **Problem details shape** (`AddProblemDetails(o => o.CustomizeProblemDetails = …)`), for every problem the service
   returns:
   - `traceId` = the bare 32-character trace id (today it is the full `00-…-…-01` value).
   - `errorId` when the failure has one.
   - Nothing else is added; `codes` and `errors` from `BB.Web` stay as they are.
7. **Startup and shutdown lines:** `Starting {Service} {Version} in {Environment}` and `Stopped`. A failed start (for
   example options validation) is logged by the host as `Critical` and flushed before the process ends.

### Packages (central versions in `Directory.Packages.props`)

`Serilog.Extensions.Logging`, `Serilog.Sinks.Console`, `Elastic.Serilog.Sinks` (9.x, needs Elastic Stack 8.15 or
later), `Elastic.CommonSchema.Serilog` (the ECS formatter). Exact versions are fixed in phase L1.

### Enforcement

`Solution.ArchitectureTests` (its placeholder test is replaced) checks:

- every `*.Api` assembly and `Web.Bff` references `BB.Observability`;
- no project other than `BB.Observability` references `Serilog*` or `Elastic.*` packages;
- no `Program.cs` calls `AddProblemDetails()` / `UseExceptionHandler()` directly any more (source scan), so a new
  service cannot skip the error id.

Platform services that are still scaffolds (Files, MasterData, Notification, Scheduler, Workflow) adopt it when they are
built; the tests make that automatic. Payments (a minimal `Program.cs` today) adopts it in phase L1.

### As built (phase L1)

Where phase L1 differs from, or adds to, the text above:

- **Packages:** `Serilog` 4.4.2, `Serilog.Extensions.Logging` 10.0.0 (11.x needs Microsoft.Extensions.Logging 11),
  `Serilog.Sinks.Console` 6.1.2, `Elastic.Serilog.Sinks` 9.0.0 and `Elastic.CommonSchema.Serilog` 9.0.0;
  `Microsoft.AspNetCore.TestHost` 10.0.15 for the tests.
- **API:** `AddPlatformObservability(serviceName)` is on `IHostApplicationBuilder` (so also usable by a worker host);
  `UsePlatformObservability()` is on `WebApplication`. Service names: `sales`, `inventory`, `payments`, `identity`,
  `authorization`, `audit`, `web-bff`. In each `Program.cs` the call is the first middleware, before
  `UseGatewayForwardedHeaders()`.
- **Provider registration:** the `SerilogLoggerProvider` is registered by hand. Serilog's own `AddSerilog()` also adds a
  provider-level `Trace` filter, which would make `Logging:LogLevel` ineffective (L3); a test guards it.
- **Default levels** are an in-memory configuration source inserted *first* (lowest priority), so `appsettings`,
  environment variables and reloads override them naturally. `Web.Bff`'s `"Yarp": "Information"` was removed (it logged
  every proxied URL with its query string, including `/identity/connect/authorize`); the default `Warning` applies.
- **Query strings are never logged on any route**, not only on `/connect/*` and `/bff/auth/*`: the request line logs
  `url.path` = `PathBase + Path` (for a service behind the gateway: `/api/sales/customers`) and the route template.
  ASP.NET Core's own "Request starting …" lines (which contain the query string) are below the default `Warning`.
- **`http.route`** is not an ECS field, so the formatter would have put it under `labels`. A small `EcsDocument`
  subclass, `PlatformLogDocument`, writes it as a top-level `http.route` (needed by the L0 saved search "Slow requests").
  It carries Elastic's `[JsonConverter(typeof(EcsDocumentJsonConverterFactory))]`, which is not inherited: without it
  the sink serialized the subclass with plain property names (no `log.level`, no `ecs.version`). Route templates of
  grouped minimal APIs end with the group's slash (`/customers/`); `Web.Bff` lines show the YARP route
  (`/api/sales/{**catch-all}`).
- **Messages without quotes:** `HTTP GET /customers/{id} answered 200 in 4.1 ms`, not `HTTP "GET" …` (the ECS
  formatter's default rendering quotes strings).
- **No OS user in documents:** the ECS formatter's `IncludeUser` is off (it would add the Windows / container account as
  `user.name`); `user.id` comes only from the token's `sub`. The duplicates `labels.TraceId` / `SpanId` / `ParentId`
  (Microsoft.Extensions.Logging activity scope) are filtered. ASP.NET Core's request scope still adds
  `labels.RequestPath` (no query string), `labels.ConnectionId` and `http.request.id`.
- **Data stream names:** a hyphen is not allowed inside an Elastic data set, so `web-bff` writes to
  **`logs-company.web_bff-development`** (still matched by `logs-company.*-*` and the data view).
- **Writer account and pings:** the Elastic transport pings `HEAD /` before its first request, which needs the cluster
  privilege `monitor`; pings are turned off (`DisablePing()`) so `company-logs-writer` stays create-only.
- **Buffer:** `Observability:Elasticsearch:BufferSize` (default 10 000 events, at least 100) with
  `BoundedChannelFullMode.DropWrite`; batches of up to 500 events or every 2 s; one retry. Dropped events and
  undelivered batches (connection errors, error answers, documents rejected one by one) are counted and written once a
  minute to stderr through Serilog `SelfLog`: `Elasticsearch log sink: N log events dropped (buffer full) and M batches
  not delivered in the last minute. Last error: …`. With Elasticsearch stopped, batches fail fast and are lost (the
  buffer rarely fills); lines written after it is back arrive normally.
- **Exclude paths:** when `Observability:RequestLogging:ExcludePaths` is empty, the defaults `/health`, `/openapi`,
  `/swagger` apply; the services' `appsettings.json` list them explicitly. Matching is by path segment, case-insensitive.
- **Configuration validation:** the options are validated when `AddPlatformObservability` runs (the logger is built
  there), so invalid settings stop the service before anything else; also registered with `ValidateOnStart`. Checked:
  console format, at least one http(s) endpoint, exactly one of user name + password or API key, buffer size, exclude
  paths starting with `/`.
- **appsettings:** `appsettings.json` = production values (`Console:Format = Ecs`, sink off, `Username =
  company-logs-writer`, empty password); `appsettings.Development.json` = `Text` console, sink on
  (`http://localhost:9200`, dev writer password).
- **Problem details:** `traceId` is the bare 32-hex id of the request's activity (from `IHttpActivityFeature`), falling
  back to `HttpContext.TraceIdentifier` only for a non-W3C activity. The default exception handling stays (the
  `ExceptionHandlerMiddleware` logs the exception once at `Error`); `PlatformExceptionHandler` and the error id are L2.
- **Enforcement** (`Solution.ArchitectureTests`, 31 tests): hosts are found on disk (`*.Api.csproj` and `Web.Bff.csproj`)
  and each must reference `BB.Observability` (csproj and compiled assembly) and call `AddPlatformObservability("…")` and
  `UsePlatformObservability()`; no `Program.cs` may call `AddProblemDetails`, `UseExceptionHandler`,
  `UseStatusCodePages` or `UseDeveloperExceptionPage`; no project other than `BB.Observability` may reference a
  `Serilog*` / `Elastic.*` package or compile against those assemblies.
- **Tests** (`backend/Tests/BB.Observability.Tests`, 41 tests): request line (levels, fields, excluded paths, no query
  string, headers or cookies, filtered by `Logging:LogLevel`), enrichment (service fields, incoming `traceparent`,
  `user.id` from `sub` and no name or email, work outside a request), problem details `traceId`, ECS document shape and
  the sink's serialization, configuration validation, default levels, Serilog as the only provider, data stream names,
  startup / stopped lines and disposal (flush) on shutdown, and with Elasticsearch unreachable: a real Kestrel service
  starts and answers quickly, and a full buffer drops instead of waiting.
- **Identity in development** keeps `"OpenIddict": "Information"`: OpenIddict's own lines (endpoint matched, request
  extracted with sensitive parameters redacted by OpenIddict, discovery and JWKS documents) now also reach
  Elasticsearch in development. Production uses the default `Information` for `OpenIddict` too; whether to lower it is
  left for L4's volume check.

---

## 6. Error id

### Shape

- 8 random characters (40 bits from `RandomNumberGenerator`) in **Crockford base32** (`0-9`, `A-Z` without `I`, `L`,
  `O`, `U`), so it cannot be misread over the phone; written with a hyphen in the middle: **`7K3Q-9XMA`**.
- Stored in `error.id` exactly as shown. The index template maps `error.id` as a `keyword` with a **lowercase
  normalizer**, so `7k3q-9xma` finds it too.
- Unique enough: within 30 days of retention, a collision needs millions of errors; and every hit also shows its time
  and service.
- Type `ErrorId` in `BB.Observability` (`ErrorId.New()`, `ToString()`), used by everything below.

### Where it is created

| Failure | Who | Status to the caller | Logged as |
|---|---|---|---|
| Unhandled exception in an endpoint | `PlatformExceptionHandler` | 500 problem with `errorId` + `traceId` | one `Error` with the exception |
| Service down, refused, timed out (proxy) | `Web.Bff` proxy error handler (`IForwarderErrorFeature`) | 502 / 503 / 504 problem with `errorId` + `traceId` | one `Error` with the proxy error and the destination |
| Unhandled exception in `Web.Bff` itself | `PlatformExceptionHandler` | 500 | one `Error` |
| A service answered 5xx through `Web.Bff` | nobody new | the service's problem is passed through **unchanged** (its `errorId`) | nothing extra in `Web.Bff` beyond its `Warning` request line |
| Kafka consumer failed (each retry) | `KafkaInboxConsumer` | — | one `Error` per failed attempt, with Kafka fields (§7) |
| Outbox round failed | `OutboxPublisher` | — | one `Error` |
| Background job run failed | the job helper (§7) | — | one `Error` with `labels.job` |

Not errors (no id, L8): `Result` failures (400 / 404 / 409), 401, 403, 404 from routing, `BadHttpRequestException`
(400), and a request the client cancelled.

### The 500 answer

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.6.1",
  "title": "An unexpected error occurred.",
  "status": 500,
  "errorId": "7K3Q-9XMA",
  "traceId": "4bf92f3577b34da6a3ce929d0e0e4736"
}
```

**Never** the exception message, type or stack trace, in any environment (the developer exception page is not used;
developers read Kibana or the console). The same shape in every service and in `Web.Bff`.

### Logging the exception

`PlatformExceptionHandler` logs once, at `Error`, in a scope holding `error.id`:
`Unhandled exception for {Method} {Route}` with the exception attached (so `error.type`, `error.message`,
`error.stack_trace` are filled). It stores the id in `HttpContext.Items` so the request line (§5) adds the same
`error.id`.

### As built (phase L2)

Where phase L2 differs from, or adds to, the text above:

- **Types** (namespace `BB.Observability.Errors`): `ErrorId` is a `readonly record struct` (`ErrorId.New()`, `Value`,
  `ToString()`, `ErrorId.IsValid(string)`); `HttpContext.SetErrorId(id)` / `GetErrorId()` keep it in `Items` and are
  public, so `Web.Bff` uses the same mechanism; `LogFields.ErrorId` = `error.id`.
- **One `Error` line:** `PlatformExceptionHandler` is registered with `AddExceptionHandler`; ASP.NET Core 10's exception
  handler middleware writes no log of its own when an `IExceptionHandler` handled the exception, so the handler's line
  is the only `Error` (a test counts them). The line is `Unhandled exception for GET /orders/{id}/fail`, with
  `error.id` as a scope value (an ECS field, next to `error.type` / `error.message` / `error.stack_trace`).
- **Cancelled requests** never reach the handler: the middleware itself answers 499 and logs at `Debug`.
- **Problem shape:** `errorId` is added by the same `CustomizeProblemDetails` that sets `traceId`, from
  `HttpContext.GetErrorId()`, so any problem written after an id was created carries it and 4xx problems never do. The
  500 answer has exactly `type`, `title`, `status`, `traceId`, `errorId` (the exception is not passed to the problem
  details writer).
- **Request line route after an exception:** the exception handler clears the endpoint, so the request line (and the
  handler) now read it from `IExceptionHandlerFeature.Endpoint`; before L2 a 500 line had no `http.route`.
- **`Web.Bff`:** `ProxyErrorMiddleware` (`Web.Bff/Routes`), added by `app.MapGatewayProxy()`, which replaces
  `MapReverseProxy()` and re-adds YARP's default proxy pipeline (session affinity, load balancing, passive health
  checks) after it. It reads `IForwarderErrorFeature` after the proxy ran:
  - one `Error`: `Proxy error {ProxyError} for {Method} {Route}: cluster {Cluster}, destination {Destination}` with the
    exception (`labels.ProxyError` = `Request`, `RequestTimedOut`, `NoAvailableDestinations`, …, logged as text: an
    enum was stored as `metadata.ProxyError: 1`), `labels.Cluster`, `labels.Destination` (`none` for 503);
  - the problem keeps YARP's status (502 refused / failed, 504 timed out, 503 no destination) with the titles "The
    service could not be reached.", "The service did not answer in time.", "The service is not available.";
  - errors caused by the browser (`RequestCanceled`, `RequestBodyClient`, `ResponseBodyClient`, … or an aborted
    request) are not errors: no id, no problem, the request line says 499;
  - a failure after the service's answer started (while copying the body) is logged with an id, but no problem can be
    written any more.
- A service's own 5xx reaches the browser byte for byte (YARP has started the response, so status code pages do not
  touch it); `Web.Bff` logs only its `Warning` request line, without an `error.id`.
- **Tests:** `BB.Observability.Tests` 59 (+18: error id shape and randomness, 500 body, one `Error` per id, ECS document
  with `error.id` and the exception, request line with the id and route, 400 / 404 / 409 / routing 404 without an id,
  validation errors kept, cancelled request); new **`Web.Bff.Tests`** (6, a TestServer gateway with
  `MapGatewayProxy()` in front of real Kestrel services: 502 refused with the destination in the log, 504 on an
  activity timeout, 503 with no destination, a service's 500 passed through unchanged with the trace continued, 4xx /
  2xx not errors, cancelled request not an error).
- **`error.id` normalizer checked:** `{"term": {"error.id": "v9v8-3cdg"}}` finds `V9V8-3CDG`.
- **Seen in the demo:** with `Sales.Api` stopped, each refused attempt took about 2 to 4 s on Windows (connection
  retries), and React Query retries a 5xx twice, so the Customers page showed its reference after about 15 s and three
  error ids were logged (the page shows the last). A shorter YARP connect timeout or no retry on 502 / 503 could be
  considered later.
- **Demo part 1 (Oracle stopped)**, run after the coordinating session stopped `company-oracle`: the Customers page
  could not be reached, because the saved access token had expired and both the silent refresh and the sign-in page
  need Identity, which uses Oracle too. The browser was sent to `/identity/connect/authorize`, and Identity answered
  `{"type": "…#section-15.6.1", "title": "An unexpected error occurred.", "status": 500, "traceId":
  "7f4fbf72f9cb304b1b3917a7b4a3e78a", "errorId": "KY9E-709B"}` (raw JSON: a full-page navigation, not an API call, so
  no `ErrorReference`). In Elasticsearch, `error.id: "KY9E-709B"` finds `identity`'s `Unhandled exception for GET
  /connect/authorize` (`Oracle.ManagedDataAccess.Client.OracleException`, `ORA-50201 … Failed to connect to server`)
  and its `Warning` request line (500 after 4 s); the same `trace.id` holds `web-bff`'s `Warning` line `HTTP GET
  /identity/connect/authorize answered 500`. The reference with its copy button on a page was shown in part 2 and by
  the tests. Parts 2 (`Sales.Api` stopped: reference `V9V8-3CDG` on the page, found in Elasticsearch with the refused
  connection to `http://localhost:5087/`) and 3 (client and server field messages, no reference) were run as written.
- **Open (seen in demo part 1): L9 is not yet true for database failures.** Besides the handler's line, EF Core and the
  Oracle provider write three `Error` lines of their own for the same failure, without `error.id`:
  `Microsoft.EntityFrameworkCore.Database.Connection` (`ConnectionError`), `Microsoft.EntityFrameworkCore.Infrastructure`
  (the Oracle provider's `OracleExecutionStrategy.ExecuteAsync()` trace line) and `Microsoft.EntityFrameworkCore.Query`
  (`QueryIterationFailed`). Every one of them ends in an exception that the handler (or, from L3, the consumer / job
  error handling) logs once with an id. To decide: default levels above `Error` for those categories (they would then
  be silent also for failures nobody else logs), or a filter that drops them only inside a request or run that logs
  its own error.

---

## 7. One trace across HTTP, Kafka and background jobs

### HTTP

- The browser sends `traceparent: 00-<trace id>-<span id>-01` (§10). ASP.NET Core continues it in `Web.Bff`; YARP
  passes it on (its default propagator); each service continues it. One trace id for the whole call.
- A call without `traceparent` (Swagger, curl) starts a new trace in the first server, as today.
- The incoming value is only a correlation key: a client can choose it, but it grants nothing, and the error id is
  always made by the server.
- `X-Correlation-Id` is removed from the frontend (nobody reads it).

### Kafka (outbox → topic → inbox)

1. **Outbox:** `OutboxMessage` gets `TraceParent` (`TRACE_PARENT`, `VARCHAR2(55)`, nullable), filled in
   `EfOutbox.Enqueue` from `Activity.Current` (W3C id). **A migration in each service with an outbox:** Sales,
   Inventory, Identity, Authorization (and any future one, through the shared `OutboxMessageConfiguration`).
2. **Publisher:** `OutboxPublisher` adds the header `traceparent` (new constant `MessageHeaders.TraceParent`) when the
   row has one, and logs its "Published …" line inside an `Activity` whose parent is that trace, so the line carries
   the request's `trace.id`. The activity is created with `new Activity(…).SetParentId(…)`, which needs no
   OpenTelemetry listener.
3. **Direct producers:** `ManifestPublisher` adds the current `traceparent` through a shared helper
   (`MessageHeaders.AddTraceParent`). Its manifests are sent at startup, so in practice this is the startup trace.
4. **Inbox:** `KafkaInboxConsumer` starts one `Activity` per message, child of the `traceparent` header (or a new trace
   when the header is missing: old messages, other producers), and a logger scope with `labels.kafka_topic`,
   `kafka_partition`, `kafka_offset`, `message_id`, `event_type`. Everything the handler does is inside it:
   - its logs carry the original request's `trace.id`;
   - outbox messages it enqueues carry the same trace on to the next hop;
   - **audit records it causes get that trace as `CorrelationId`** (no change in `Platform.Audit.Client`: it already
     reads `Activity.Current`). Their actor stays `System` (AUDIT-PLAN §14 item 2).
5. `SnapshotConsumer` (`Platform.Authorization.Client`) reads a compacted topic into memory; it gets the same scope
   fields but no new error handling.

### Background jobs

A small helper in `BB.Observability`, `BackgroundRun.Start(logger, "audit-retention")`, used at the start of each run:
a new `Activity` (new trace id per run) and a scope with `labels.job`. A failed run is logged once with an error id.
Applied to `AuditRetentionJob`, `SnapshotReconciler`, and the `OutboxPublisher` round (§6 table).

### As built (phase L3)

Where phase L3 differs from, or adds to, the text above:

- **`BB.Messaging` references `BB.Observability`** (for `ErrorId`, `BackgroundRun` and the field names in `LogFields`);
  `BB.Messaging` itself uses no Serilog type, so the architecture rule of §5 still holds.
- **Outbox row:** `OutboxMessage.Create(…, traceParent)` takes the trace explicitly. `EfOutbox.Enqueue` and
  `Platform.Audit.Client`'s `AuditOutboxWriter` (which writes audit entries to the outbox itself) both pass
  `MessageHeaders.CurrentTraceParent()` (the W3C id of `Activity.Current`, null outside a trace); an invalid value is
  stored as null. Column `TRACE_PARENT` `VARCHAR2(55)` (non-Unicode), migrations **`AddOutboxTraceParent`** in Sales,
  Inventory, Identity and Authorization, applied by each service's `Migrate…DatabaseAsync` at start in Development.
- **Header helpers** (`MessageHeaders`): `TraceParent` (`traceparent`), `TraceParentLength` (55),
  `AddTraceParent(headers)` (current trace) and `AddTraceParent(headers, value)` (adds a valid value once, replacing an
  earlier one), `CurrentTraceParent()`, `IsValidTraceParent(value)`.
- **Publisher:** the header is sent only when the row has a trace, and its value is the **publishing activity's** id
  (`BB.Messaging.Publish`, a child of the stored trace): same trace id, with the publish as the consumers' parent span.
  Each round is a `BackgroundRun` `outbox-publisher` (a new trace per round, also for empty rounds; in Development their
  only lines are EF Core's `Executed DbCommand` lines, now with `labels.job: outbox-publisher`). A failed round is one
  `Error` `Run of outbox-publisher failed; the next round retries` with an id. **Kafka unreachable stays a `Warning`**
  (`Could not publish …`, under the request's trace): the row keeps the reason and the next round retries, so it is
  not an error (§6 "Outbox round failed" means an unexpected failure of the round).
- **Consumers:** `MessageTracing.BeginConsume(logger, result, topic)` (public, `BB.Messaging`) starts the activity
  (`BB.Messaging.Consume`, child of the header; a missing or invalid header starts a new trace, never a child of
  whatever was current) and the Kafka scope; disposing it makes the previous activity current again. Used by
  `KafkaInboxConsumer` and by `SnapshotConsumer`, which therefore also **continues the trace** (the plan asked only for
  the scope fields): "Permissions of user … updated" lines share the role change's trace id.
- **Kafka labels** are logged as strings (`kafka_partition: "2"`, `kafka_offset: "41"`): the ECS formatter puts
  non-string values under `metadata.*`, not `labels.*`. Names in `LogFields` (`KafkaTopic`, `KafkaPartition`,
  `KafkaOffset`, `MessageId`, `EventType`, `Job`).
- **Consumer errors:** one `Error` per failed attempt, each with its own `error.id`, the Kafka labels and the attempt
  number: `Handling WarehouseUpdated <id> from inventory.warehouses.v1 [partition 2 @ offset 41] failed (attempt 2);
  retrying in 00:00:05`. The two existing "skip" errors (unreadable message, missing `message-id` / `event-type`
  header) also get an id.
- **`BackgroundRun`** (`BB.Observability`): `Start(logger, job)` (activity named after the job, W3C, no parent; scope
  `job`), `Fail(exception, nextStep)` logs `Run of {job} failed; {NextStep}` once with a new id and returns it (a second
  call returns the same id), `TraceId`, `Failure`; `Dispose` stops the activity and restores the previous one.
  Jobs: `audit-retention` (each run, the first one at start-up), `snapshot-reconciler` (after the snapshot topic was
  read), `outbox-publisher`, and **`permissions-manifest`**: `ManifestPublisher` runs at start-up, where there is no
  current trace, so it is a run of its own and its `traceparent` header carries that run's trace into Authorization's
  `PermissionManifestsConsumer`.
- **Retention line:** "Audit retention: no record older than …" is now `Information` (was `Debug`), so every run shows
  in Elasticsearch; one line per run (a day in production, every minute with the Development settings).
- **Tests:** new **`BB.Messaging.Tests`** (14: outbox row stores the current trace / none outside a trace / ignores an
  invalid one; publisher sends the header with the request's trace id and logs "Published" under it, no header for a
  row without trace, each round its own trace, Kafka down is a `Warning`, failed round one `Error` with id and job;
  header helper; inbox handler sees the producer's trace and an outbox message it enqueues carries it on, no header or
  an invalid header gives a new trace, a failed handler logs one error per attempt with Kafka fields and distinct ids,
  unreadable message skipped with an id); `BB.Observability.Tests` +3 (run trace and `labels.job` in the ECS
  document, failed run logged once, Kafka fields as `labels`); `Audit.IntegrationTests` +2 (each retention run its own
  trace with the job label, failed run with an id). 375 tests in all.
- **Security audit records get the trace too:** `SecurityEventsHandler` (Audit) stored Identity's security events
  with no `CorrelationId` (Identity's events carry none; only data-change records got one, from the audit interceptor).
  It now uses the current trace id, which inside the consumer is the request's (`Audit.Application.Tests` +1, 376 in
  all).
- **Demo (run without an account):** nobody could sign in as admin (the user was away; the admin password is not the
  seeded one), so the live demo used a flow that needs no account: a failed sign-in for the made-up user name
  `l3-demo-unknown`, posted like the sign-in page does (`POST /identity/account/login` through `Web.Bff`, with a
  `traceparent`). Trace **`685387de952c38e80fb2b0f29088614d`** in Elasticsearch, in order: `identity` `HTTP POST
  /account/login answered 401`, `web-bff` `HTTP POST /identity/account/{**catch-all} answered 401`, `identity`
  `Published SignInFailed … to identity.security-events.v1 [partition 1 @ offset 19]`, `audit` `Consumed SignInFailed
  …` with `labels.kafka_topic` / `kafka_partition` / `kafka_offset` / `event_type`. The audit record (Security,
  `SignInFailed`, actor Anonymous `l3-demo-unknown`) has `CORRELATION_ID = 685387de952c38e80fb2b0f29088614d`.
  Each `audit-retention` run (every minute in Development) is its own trace with `labels.job: audit-retention`
  (e.g. `506b902ceb6df925125cbf83e1b31ea8`), and Inventory's `permissions-manifest` run
  (`e482dd968ee99eef9fdfbfadd4dec758`) continues into Authorization's manifest consumer.
- **Not shown live: the warehouse → Sales hop** (no admin session). The same code path (outbox row → header → inbox,
  and an outbox message enqueued by a handler carrying the trace on) is covered by `BB.Messaging.Tests`. To run it:
  sign in to the dashboard (`http://localhost:5173`) as a user who may edit warehouses, edit a warehouse, copy the
  `traceId` of the `PUT` from the browser's network panel (or take the `inventory` request line in Kibana), and open
  **Request story** with it: expect `web-bff` → `inventory` → `Published WarehouseUpdated` → `sales` `Consumed
  WarehouseUpdated` → `audit` `Consumed AuditEntryRecorded`; in the dashboard's Audit log the warehouse change has that
  correlation id.
- The "Published …" line also carries `labels.job: outbox-publisher` (it is written inside the round's scope) while its
  `trace.id` is the request's.

---

## 8. Elasticsearch and Kibana

### Images

Official Elastic images, **the same exact version for both**, pinned (never `latest`), on the newest **9.x** patch at
the time phase L0 starts (9.5 is the newest minor announced when this plan was written):

| Container | Image | Port |
|---|---|---|
| `company-elasticsearch` | `docker.elastic.co/elasticsearch/elasticsearch:9.x.y` | 9200 |
| `company-kibana` | `docker.elastic.co/kibana/kibana:9.x.y` | 5601 |
| `company-elastic-setup` (one-shot) | the Elasticsearch image (it has `curl`) | — |

### `backend/docker-compose.observability.yml`

Started like the Kafka one: `docker compose -f docker-compose.observability.yml up -d`.

- **Elasticsearch:** single node (`discovery.type=single-node`, which also skips the production bootstrap checks),
  `xpack.security.enabled=true`, `xpack.security.http.ssl.enabled=false` (dev only),
  `xpack.license.self_generated.type=basic`, heap `-Xms1g -Xmx1g`, `mem_limit: 2g`, health check on
  `/_cluster/health`. Data in a **named volume** (`company-es-data`), so `down` keeps the logs and `down -v` deletes them.
- **Kibana:** `ELASTICSEARCH_HOSTS=http://elasticsearch:9200`, user `kibana_system`, `mem_limit: 1g`, waits for the
  setup job.
- **Setup job** (idempotent, runs on every `up`), from files in `backend/observability/`:
  1. sets the `kibana_system` password;
  2. ILM policy `company-logs`: rollover at 1 day or 10 GB primary shard, delete after `LOGS_RETENTION_DAYS` (14 in
     dev);
  3. component template `company-logs@custom` (`error.id` keyword with lowercase normalizer, `service.name` keyword,
     `labels.*` keywords, 1 shard, 0 replicas in dev) and index template `company-logs` for `logs-company.*-*`,
     composed of Elastic's built-in `logs@mappings`, `logs@settings`, `ecs@mappings` and ours, with a priority above the
     built-in `logs` template (100);
  4. role `company_logs_writer` (`create_doc` and `auto_configure` on `logs-company.*` only) and user
     `company-logs-writer` for the services;
  5. role `company_logs_reader` (read on `logs-company.*`, Kibana Discover) for support accounts later;
  6. waits for Kibana, then imports `backend/observability/kibana/saved-objects.ndjson`: data view **Company logs**
     (`logs-company.*`, time field `@timestamp`) and the saved searches below.
- Dev passwords come from compose variables with dev defaults (`${ELASTIC_PASSWORD:-…}`), like the Oracle dev
  passwords already in the repository; production values never live in the repository.
- **Docker Desktop:** about 3 GB more memory with Oracle and Kafka running (16 GB available). If Elasticsearch stops
  with a `vm.max_map_count` message, the README gives the one-line WSL fix.

### Kibana saved objects

| Saved search | Query | Columns |
|---|---|---|
| **Errors** | `log.level: "Error"` (last 24 h) | time, `service.name`, `error.id`, `message`, `user.id`, `trace.id` |
| **Error by id** | `error.id: "<paste>"` | as above plus `error.stack_trace` |
| **Request story** | `trace.id: "<paste>"`, oldest first | time, `service.name`, `log.level`, `message`, `labels.kafka_topic` |
| **Slow requests** | `event.duration > 1000000000` (1 s) | time, `service.name`, `http.route`, `event.duration` |
| **Kafka consumer failures** | `log.level: "Error" and labels.kafka_topic: *` | time, `service.name`, `labels.kafka_topic`, `labels.event_type`, `error.message` |

No Kibana dashboards in this plan; Discover with these searches is the tool (L1).

### Data streams

`logs-company.<service>-<environment>`, for example `logs-company.sales-development`. One stream per service, so a
noisy service can later get its own retention without touching the others; the data view reads them all.

### As built (phase L0)

Where phase L0 differs from the text above:

- **Version 9.6.0** (newest 9.x published in Elastic's registry on 2026-12-08), for all three containers.
- **Kibana does not wait for the setup job**: it waits for Elasticsearch only, because the setup job itself waits for
  Kibana (step 6). On the very first start Kibana retries for a few seconds until the job has set the `kibana_system`
  password.
- **Ports bound to `127.0.0.1`** (9200, 5601), not to every interface, since the dev passwords are in the repository.
  `xpack.security.transport.ssl.enabled=false` as well (single node).
- **Idempotency** by a hash: every object the job writes carries `setup_hash` in its `_meta` / `metadata`; when it
  matches, the object is not written again (a second `up` leaves the ILM policy at version 1, no container is
  recreated). The Kibana import uses `overwrite=true` (same objects again).
- Elasticsearch 9 creates `logs-*-*` backing indices in **`logsdb` index mode** by default; our template keeps that
  default (on Basic the source is stored, not synthetic).
- `labels.*` string values keep `ecs@mappings`' keyword mapping (`ignore_above: 1024`); non-string values (for example
  `labels.kafka_partition: 2`) become `keyword` through our dynamic template.
- Reader role: Kibana feature privilege `discover_v2: read` (the Discover feature id in Kibana 9) on the default space.
- Saved searches restore a time range: **Errors** last 24 h, **Error by id** and **Request story** last 30 days; the
  placeholder to replace is `"<paste>"`.
- Cluster health is yellow on one node (Kibana security-solution system indices ask for one replica); the
  `logs-company.*` streams are green.

---

## 9. Production: shipping the logs

- Each service runs with `Observability:Console:Format = Ecs` and `Observability:Elasticsearch:Enabled = false`: one
  ECS JSON document per line on stdout.
- **Elastic Agent** (or Filebeat) on each container host reads the container logs and sends them to the same
  `logs-company.<service>-<environment>` data streams (the service name is in each document), with the writer role of
  §8. Lines are already ECS, so the agent only decodes JSON; no parsing rules.
- If Elasticsearch is down, the agent keeps reading from the container log files and catches up later; the service is
  never slowed.
- Phase L4 delivers a sample agent / Filebeat configuration in `backend/observability/`. Where Elasticsearch runs in
  production (self-managed cluster or Elastic Cloud), its sizing and TLS are §14 item 1.
- Switching a production service to the direct sink (for example on a host without an agent) is a configuration
  change only.

### As built (phase L4)

- **Filebeat, not Elastic Agent.** The sample is `backend/observability/filebeat/filebeat.yml` for **Filebeat 9.6.0**
  (same version as the cluster). Why: our lines are already ECS, so all the shipper does is read container files, decode
  JSON and pick the data stream; Filebeat does that with one process and one YAML file kept in the repository, checked
  offline by `filebeat test config`. A standalone Elastic Agent runs the same Filebeat code underneath but adds a policy
  format, its own monitoring data streams and integration packages that are installed through Kibana (more privileges
  than a create-only key), and its main gain, central management with Fleet, needs a Fleet Server we do not run.
  Moving to Elastic Agent later changes neither the services nor the data streams.
- **What it does:** Docker autodiscover starts inputs only for containers labelled **`company.logs=ecs`** (and
  `company.service=<name>`); in the autodiscover event a dotted label is a nested object, so the condition is
  `docker.container.labels.company.logs` (`labels.dedot` did not change that in 9.6.0). Per container: a `filestream`
  input on stdout with the `container` parser and `ndjson` (`target: ""`, `overwrite_keys`, `expand_keys`,
  `add_error_key`), so a document keeps its own `@timestamp`, `message`, `host.name` and fields; and one on **stderr**
  with a multiline parser, shipped as one `Error` document per block (`log.logger: stderr`, service from the label),
  for what is written outside the logger (a crash before the logger exists, Serilog's own problems). A `script`
  processor sets `data_stream.*` like the direct sink (`web-bff` → `logs-company.web_bff-production`) and the output
  writes to `%{[data_stream.type]}-%{[data_stream.dataset]}-%{[data_stream.namespace]}`. `setup.template` and
  `setup.ilm` are off: templates, ILM and Kibana objects stay with the setup job. Docker's file offset and image labels
  are dropped; `container.name` / `container.id` / `container.image.name` stay.
- **Account:** an API key limited to `backend/observability/filebeat/role-logs-shipper.json`: cluster `monitor`
  (Elastic's documented minimum for a Beat that publishes: it reads the cluster version when it connects; the services'
  `company-logs-writer` has no cluster privilege, so it is not reused) and `create_doc`, `auto_configure` on
  `logs-company.*`. The end-to-end check below ran with exactly this role, so Filebeat's bulk `create` actions need
  nothing more.
- **Docker log driver:** Filebeat reads `json-file` logs (`*-json.log`). Docker Engine's default is `json-file`, but
  **Docker Desktop's default is `local`**, which Filebeat cannot read; production containers set `json-file` with
  rotation sized for an outage (`max-size=50m`, `max-file=5`).
- **Checked:**
  - `filebeat test config` in a throwaway `docker.elastic.co/beats/filebeat:9.6.0` container (`--rm`): `Config OK`.
  - End to end, against the development cluster, everything removed afterwards: a throwaway Filebeat container
    (autodiscover through the Docker socket, `/var/lib/docker/containers` read only) and a throwaway container labelled
    `company.logs=ecs`, `company.service=web-bff` (`json-file` driver) that printed 40 lines captured from the
    production-values `Web.Bff` below, plus a three-line .NET crash on stderr. With an API key holding only the
    shipper role (1 h expiry, invalidated after the check): **41 documents in `logs-company.web_bff-production`**
    (the 40 lines with their own `@timestamp`, `trace.id`, `http.route`, `labels.*`, `service.*`, `host.name`, and the
    crash as one `Error` document of `web-bff`), no JSON decode error, no Filebeat warning. The first runs found two
    mistakes fixed in the sample (the label condition, and the service name of stderr documents, which Filebeat puts
    under `docker.container.labels.company_service`). The test data stream was deleted.

---

## 10. Frontend

- **`httpClient.ts`:** every call sends `traceparent` (`00-` + 32 random hex + `-` + 16 random hex + `-01`, from
  `crypto.getRandomValues`). A retry after a silent refresh keeps the trace id with a new span id. `X-Correlation-Id`
  and `CORRELATION_HEADER` are removed.
- **`problemDetails.ts`:** `ProblemDetails` gets `errorId?: string`; `ApiError.correlationId` becomes `traceId` (from
  the problem, else the one the client sent) and gets `errorId` and `isServerError` (status ≥ 500). `NetworkError`
  keeps the trace id it sent (for developers; not shown to users, because a request that never arrived left no log).
- **New `ErrorReference` component** in `shared/ui/feedback`: "رقم المرجع: 7K3Q-9XMA" with a **copy** button (copies
  the id only) and a short hint ("send this number to support"). Shows `errorId`; for a 5xx with no `errorId` (should
  not happen) it shows the `traceId`. Renders nothing for 4xx and network errors.
- **Used in:**
  - `AppErrorBoundary` (replaces today's `errors.reference` line);
  - `LoadError` (failed page loads);
  - form-level save errors: the shared fallback used by `fieldErrorsFor` callers and the Users / Roles pages, so a
    failed save with a 5xx shows the reference under the form's `Alert`;
  - `ConfirmDialog` actions (delete, deactivate) that fail with a 5xx.
- **i18n:** `errors.reference` changes to the reference wording; new keys `errors.referenceHint`, `actions.copy`,
  `actions.copied`, in Arabic and English.
- **Tests:** `httpClient.test.ts` (header format, same trace on retry), `ErrorReference` (shown for 5xx, hidden for
  4xx, copy), and the updated error boundary test.

### As built (phase L2)

- **`traceparent`:** `httpClient.ts` exports `TRACEPARENT_HEADER`, `newTraceId()` and `traceParent(traceId)`; ids are
  never all zeros (invalid in W3C). A new trace per call; the retry after a silent refresh sends the same trace id with
  a new span id. `X-Correlation-Id` and `CORRELATION_HEADER` are gone.
- **`ApiError`:** `traceId` (problem's, else the one sent), `errorId` (or `null`), `isServerError`; `NetworkError`
  keeps `traceId`.
- **Components** (`shared/ui/feedback`): `ErrorReference` ("رقم المرجع: 7K3Q-9XMA", copy button, hint) and its helper
  `errorReference(error)` (in `ErrorReference/reference.ts`: a file named `errorReference.ts` next to
  `ErrorReference.tsx` clashes on Windows' case-insensitive module resolution), plus **`ErrorAlert`**: a danger `Alert`
  with the reference under the title for 5xx. `LoadError` uses `ErrorAlert`; every form-level save error and failing
  `ConfirmDialog` action (Customers, Warehouses, Users, Roles, User roles, Sessions) uses `ErrorAlert`. The Customers
  and Warehouses pages had their own load-error `Alert` and now use `LoadError` (which also gives them the 403 message).
  The sign-in page's errors are unchanged.
- **Right to left:** the id is in `<bdi dir="ltr">`; in Arabic text `7K3Q-9XMA` would otherwise be shown as
  `9XMA-7K3Q`. It is `user-select: all`, so it can be selected when the clipboard is refused (the desktop app's browser
  pane refuses clipboard writes; the button then does nothing).
- **i18n:** `errors.reference` is now the label without the id ("Reference number" / "رقم المرجع"); new
  `errors.referenceHint`, `errors.copyReference` (the button's accessible name), `actions.copy`, `actions.copied`.
  `errors.unexpectedBody` no longer mentions "the reference below" (a render error has none).
- **Tests** (117 in all): `httpClient.test.ts` (header format, new trace per call, same trace and new span on the retry,
  no `X-Correlation-Id`, `errorId` / `traceId` / `isServerError`, network error trace), `ErrorReference.test.tsx` (5xx
  shown and copied, 502 reference, trace id fallback, nothing for 400 / 404 / 409 / network / render errors, Arabic,
  `ErrorAlert` and `LoadError`), new `AppErrorBoundary.test.tsx`, and Customers (reference on a failed list, save and
  delete; server field messages and no reference on a 400).

### Browser errors (phase L5)

Until L5, a JavaScript error in the browser (a page that crashes while rendering, a bug in an event handler, a code
chunk that fails to load after a deployment) stays in the user's browser console: the error page shows "unexpected
error" with **no reference**, and nothing reaches Elasticsearch. L5 sends these errors to `Web.Bff`, which writes them
as `web-frontend` documents next to the server logs.

**Decisions (agreed 2026-12-08)**

| # | Topic | Decision |
|---|---|---|
| B1 | Who | **Signed-in users only.** The endpoint needs the access token, like `/bff/auth/me`. Errors on the sign-in page, before the session is restored, or after it ended are not sent; the error page then shows no reference. |
| B2 | Error id | **Made in the browser**, same shape as the server's (`XXXX-XXXX`, Crockford base32, from `crypto.getRandomValues`), so the reference is on screen at once, even while the report is on its way. `Web.Bff` checks the format and logs it as `error.id`. Like `traceparent`, a client can choose it; it grants nothing. |
| B3 | What is caught | Render and loader errors reaching `AppErrorBoundary` that are **not** `ApiError` / `NetworkError`; uncaught `error` events; `unhandledrejection` whose reason is not `ApiError` / `NetworkError`; failed lazy chunk loads. **Not caught:** API errors (the server logged them, §6), network errors (nothing to log), errors from scripts of another origin (browser extensions), and the known noise `ResizeObserver loop …`. |
| B4 | What the user sees | On the error page: the reference with the copy button (`ErrorReference`), as for a 5xx. An error outside the error page (an event handler that throws) is **reported silently**: no new UI. A failed chunk load also offers "reload". |
| B5 | Where it is stored | `service.name: web-frontend`, data stream **`logs-company.web_frontend-<environment>`**, level `Error`, written by `Web.Bff` through a dedicated logger in `BB.Observability` (its documents carry the frontend's service name and version, not `web-bff`'s). The report request itself stays a normal `web-bff` request line. |
| B6 | Limits | Body at most 16 KB (`413`); **30 reports per minute per user** (`429`, own rate-limit policy partitioned by `user.id`); in the browser: the same error (message + first stack frame) once per page load, at most 10 reports per page load; a failed report is dropped, never retried and never reported. |
| B7 | Readable stacks | Production builds use Vite `build.sourcemap: 'hidden'`: source maps are produced but not referenced and **not deployed**; they are kept with the build artifacts of each version, so a developer resolves a stack against the version in `labels.app_version`. Automatic resolution in Kibana needs Elastic APM RUM (later, §14 item 5). |

**The endpoint:** `POST /bff/client-errors` in `Web.Bff` (its own, not proxied), `RequireAuthorization`, rate-limit
policy `client-errors`, answers `202` with no body; `400` for an invalid id or kind, `413` when too large.

```json
{
  "errorId": "Q4MZ-81RD",
  "kind": "render",                       // render | uncaught | promise | chunk-load
  "type": "TypeError",
  "message": "Cannot read properties of undefined (reading 'name')",
  "stack": "TypeError: Cannot read ...\n    at CustomerCard (assets/index-3f9a.js:1:20412)\n ...",
  "path": "/sales/customers/3f2a…",       // location.pathname: never the query string or hash
  "route": "/sales/customers/:id",        // React Router pattern
  "appVersion": "0.0.0+7438c48",
  "lastTraceId": "4bf92f3577b34da6a3ce929d0e0e4736",
  "occurredAt": "2026-12-08T18:20:11.482Z"
}
```

**The document** (ECS): `error.id`, `error.type`, `error.message` (cut at 1,000 characters), `error.stack_trace` (cut at
8,000), `labels.error_kind`, `url.path`, `labels.route`, `labels.app_version` and `service.version`, `labels.last_trace_id`
(the trace of the last API call before the error, to jump to the **Request story**), `user.id` from the token,
`user_agent.original`, `event.created` (browser time) and `@timestamp` (when `Web.Bff` received it). The message is
`Browser error {ErrorId} ({Kind}) on {Route}: {Message}`.

**Frontend pieces:** a `clientErrors` reporter in `shared/` (classification, de-duplication, limits, sends with
`fetch(…, { keepalive: true })` through `httpClient` so it carries the token and `traceparent`, only when signed in);
global listeners registered once in `main.tsx`; `AppErrorBoundary` reports non-API errors and shows the browser-made
reference; `errorReference()` learns the browser error; build version from Vite `define` (package version + git short
hash).

**Kibana:** saved search **Browser errors** (`service.name: "web-frontend"`, columns time, `error.id`,
`error.message`, `labels.route`, `user.id`, `labels.app_version`), added to the setup job's saved objects; the runbook
(§12) says that an id can belong to the browser too, and that **Error by id** finds both.

**Privacy (§11 applies):** no query string, hash, form values, storage contents or cookies are sent; the user is
`user.id` from the token, never a value from the body. Error messages can contain data, as server exceptions can.

---

## 11. Security requirements

- **Never logged:** request and response bodies, headers (`Authorization`, `Cookie`, `Set-Cookie`), query strings of
  sign-in and token routes, access / refresh tokens, authorization codes, passwords, password hashes, connection
  strings. The request line logs the route template and path only.
- **Personal data:** `user.id` only; no user name, email or display name in technical logs (the audit trail holds
  names). Business values only when a developer logs them on purpose through a template placeholder; code review
  watches for it.
- **Exception messages** can contain data (for example an Oracle error quoting a value). They are kept, because they are
  needed to fix the bug, and they never leave the server (§6). Kibana access is therefore limited (below).
- **Elasticsearch accounts:** services write with `company-logs-writer` (create documents only, no read, no delete,
  no template changes). Readers get `company_logs_reader`. The `elastic` superuser is for setup only.
- **Kibana access** is for developers and support only, never for business users. How support signs in (Kibana users,
  or SSO later) is §14 item 2.
- **Error answers** carry no exception detail in any environment (§6).
- **Retention** is enforced by ILM (L10); nothing is kept longer.

---

## 12. Runbook: find an error by its id

1. The user reports "رقم المرجع 7K3Q-9XMA" (copied from the screen).
2. Kibana → Discover → saved search **Error by id** → `error.id: "7K3Q-9XMA"`, time range "last 30 days".
3. The document shows the service, time, user id, route, exception type, message and stack trace.
4. Click the `trace.id` value → **Request story**: every line of that action in `Web.Bff`, the service, the outbox
   publisher and every consumer it reached, in time order.
5. If the action changed data, the dashboard's Audit section searched by **correlation id = that trace id** shows what
   was changed and by whom.

**A browser id (since L5):** the reference can also come from the browser (a page that crashed while rendering, §10
"Browser errors"). **Error by id** finds it the same way: `service.name` is then `web-frontend`, the document has the
route, `url.path`, `labels.error_kind`, `labels.app_version` and the minified stack, and its `trace.id` is only the
report request. To see what the user did just before, open **Request story** with **`labels.last_trace_id`** (the last
API call before the error). The saved search **Browser errors** lists all of them. No document for a reference shown on
the error page means the user was not signed in, or the report was dropped (limits in §10, B6).

The same steps are in `backend/README.md`, section "Runbook: find an error by its reference" (phase L4), with the exact
saved-search names (**Error by id**, **Request story**, placeholder `"<paste>"`), the fields to read, and the Audit link
`/audit/log?correlationId=<trace id>` ("Everything done in one request"; data changes only, it needs
`Audit.Records.View`). The Security events page neither filters on nor shows the correlation id, although its records
have it since L3 (§14).

---

## 13. Phases and deliverables

Each phase ends with a working demo, a green build (0 warnings) and green tests.

### Phase L0: Elasticsearch and Kibana in Docker

- **Deliverables:** `backend/docker-compose.observability.yml`; `backend/observability/` (ILM policy, component and
  index templates, roles and users, `kibana/saved-objects.ndjson`, setup script); a section in `backend/README.md`
  (start, stop, passwords, Kibana URL, memory note).
- **Demo:** `docker compose -f docker-compose.observability.yml up -d`; Kibana opens at `http://localhost:5601`; a test
  document posted with the writer account into `logs-company.test-development` shows in the **Company logs** data
  view; the writer account cannot read or delete; running `up` a second time changes nothing.

### Phase L1: The logging building block in every service

- **Deliverables:**
  - `BB.Observability`: provider, sinks, enrichers, default levels, request line, startup / shutdown lines (§5).
    Problem details `traceId` normalized to the bare trace id.
  - Adopted in Sales, Inventory, Payments, Identity, Authorization, Audit and `Web.Bff`; their
    `appsettings.Development.json` get the `Observability` section.
  - CA2254 as an error; existing log calls checked against it.
  - Architecture tests (§5 Enforcement).
  - Tests: enrichment (trace, user, service), request line (levels, excluded paths, no query string on sensitive
    routes), configuration validation, **a service starts and answers with Elasticsearch stopped**.
- **Demo:** listing customers in the dashboard shows request lines from `web-bff` and `sales` in Kibana with the same
  `trace.id`, the user's `user.id`, route and duration; stopping the Elasticsearch container changes nothing for the
  user, and logs written after it is back appear.

### Phase L2: Error id end to end

- **Deliverables:** `ErrorId`, `PlatformExceptionHandler`, the `Web.Bff` proxy error handler (§6); frontend
  `traceparent`, `ApiError` changes, `ErrorReference` in the four places of §10, i18n; the index template's
  `error.id` normalizer checked.
- **Tests:** backend: 500 body shape (no exception detail), one `Error` document per error id, request line carries the
  id, 4xx creates no id, a 5xx from a service passes through `Web.Bff` unchanged, 502 / 504 from the proxy. Frontend:
  §10 tests.
- **Demo:**
  1. Stop the Oracle container and open Customers: the page shows "رقم المرجع XXXX-XXXX" with a copy button; in Kibana
     **Error by id** finds the `OracleException` in `sales`, and its trace shows the `web-bff` line.
  2. Stop `Sales.Api` and open Customers: the reference comes from `web-bff` (502) and Kibana shows the refused
     connection to the Sales destination.
  3. A validation error on the customer form shows its field messages and no reference.

### Phase L3: One trace across Kafka and background jobs

- **Deliverables:** `TRACE_PARENT` column and migrations in Sales, Inventory, Identity and Authorization;
  `MessageHeaders.TraceParent`; publisher and inbox changes (§7); `ManifestPublisher` header; `BackgroundRun` and its
  use in the jobs; consumer and job errors with error ids.
- **Tests:** outbox row stores the current trace; publisher sends the header; inbox continues it (handler sees the same
  trace id, and an outbox message it enqueues carries it on); a message without the header gets a new trace; a failed
  handler logs one error per attempt with Kafka fields.
- **Demo:** editing a warehouse in Inventory; **Request story** for that trace id shows `web-bff` → `inventory` →
  outbox publish → `sales` consumer (warehouse copy) → `audit` consumer, and the audit record of the change has that
  trace id as its correlation id. A retention job run shows as one trace with `labels.job: audit-retention`.

### Phase L4: Runbook, production shipping and checks

- **Deliverables:** the runbook (§12) in `backend/README.md`; a sample Elastic Agent / Filebeat configuration for
  stdout ECS logs (§9); production `appsettings` values documented; a **volume check**: logs per request and
  documents per day for a realistic load, and the sink buffer's behaviour when Elasticsearch is stopped under load
  (dropped count logged, no slow requests); this plan's "As built" section.
- **Demo:** from a screenshot with a reference to the cause in Kibana in under a minute, by someone who did not write
  the code, following the runbook only.

### As built (phase L4)

Done on 2026-12-08 without an account (nobody could sign in as admin), with the six local services running as left by
L3 (Payments not running) and throwaway `Web.Bff` instances on port 5116. Shipping: §9 "As built (phase L4)".

- **Runbook** in `backend/README.md` ("Runbook: find an error by its reference"), with the real saved-search names,
  fields, data stream names and the Audit link (§12). Checked on real data: the reference `V9V8-3CDG` (L2 demo, typed
  in upper case) finds its one `Error` document in `web-bff` (`Proxy error Request for GET /api/sales/{**catch-all}:
  cluster sales, destination http://localhost:5087/`, `HttpRequestException` "actively refused", `user.id`) and the
  `Warning` request line (502 after 4.1 s); its `trace.id` gives the three lines of the story. The demo by a second
  person is §14 item 12.
- **Production values** documented in `backend/README.md` (table "Production values"): every `appsettings.json`
  already holds them (`Console:Format = Ecs`, `Elasticsearch:Enabled = false`); `appsettings.Development.json`
  overrides them.
- **Production format proof:** `Web.Bff` started from its build output with `ASPNETCORE_ENVIRONMENT=Production` (so
  `appsettings.json` alone: ECS console, sink off) and environment variables only for the local addresses (Identity,
  Kafka, services, client secret), stdout and stderr redirected to files, then 58 498 requests: **58 505 lines on
  stdout, every one a JSON document** with `@timestamp`, `log.level`, `message`, `ecs.version` 9.0.0, `log.logger`,
  `service.name` `web-bff`, `service.environment` `production`, `service.version`, `host.name`; request lines with
  `trace.id`, `span.id`, `http.route`, `url.path` (no query string), `http.response.status_code`, `event.duration`.
  Nothing else on stdout, stderr empty. About **1.3 KB per line** (mean 1 321 bytes, max 1 353 for request lines).
- **Documents per request** (production levels: EF Core's SQL lines, which only Sales and Inventory write in
  Development, left out), counted per trace id in Elasticsearch:

  | Request | Documents | Measured on |
  |---|---|---|
  | Answered by `Web.Bff` alone: `/api/*` without a token (401), `/bff/auth/me` without a session (401), a proxied OpenAPI document (the service excludes `/openapi`) | **1** | 3 061 requests through the development `Web.Bff`, and the production-values instance (one line per request) |
  | Signed-in API call (`web-bff` + service request lines) | **2** | traces of the L1–L3 demos with a `user.id` |
  | `/bff/auth/me` signed in | 1 | same |
  | Sign-in start `/identity/connect/authorize` (302 to the sign-in page) | **5** (`web-bff` 1, `identity` 1, OpenIddict 3) | 1 020 requests |
  | Token refresh `/bff/auth/refresh` → `/connect/token` | **7** (OpenIddict 4) | 6 traces |
  | Failed sign-in `POST /identity/account/login` | **4** (`web-bff`, `identity`, `Published SignInFailed`, `audit` `Consumed`) | L3 demo trace |
  | A change through Kafka (warehouse edit) | about **6** (`web-bff`, `inventory`, two `Published`, `sales` and `audit` `Consumed`) | estimated (§14 item 10) |
  | First call a service validates after it starts | +10 once per process (Identity's discovery and JWKS documents) | demo traces |
  | A proxy failure (502) | 3 (`Warning` from YARP, the `Error`, the request line) | L2 demo trace |

  Background work adds almost nothing in production (outbox rounds log only at `Warning`, one `audit-retention` line a
  day, about eight lines per start). In Development, Sales and Inventory add about 330 EF Core lines an hour each (the
  10-second outbox poll).
- **Per day, for a realistic load** (assumed, to be replaced by real figures): 200 users a working day, each with 300
  signed-in API calls, 30 changes through Kafka, 32 token refreshes (15-minute access token over 8 hours), 20
  `/bff/auth/me`, one sign-in (5 + 4 + 7): about 1 040 documents per user, **about 210 000 documents a day for
  about 77 000 requests (2.7 per request)**. Stored: Elasticsearch kept 0.2 to 0.35 KB per document in these streams
  (`logsdb`, Basic license, source stored), so **about 75 MB a day**, about 2.2 GB for 30 days, twice that with one
  replica. On the hosts: about 270 MB of stdout a day; `web-bff` writes about 77 000 lines (about 115 MB in Docker's
  `json-file` format), so `max-size=50m`, `max-file=5` keeps about two days for Filebeat to catch up after an outage.
  OpenIddict's lines are about one document in eight (§14 item 15). Throughput is no concern: one `Web.Bff` instance
  writing ECS to stdout answered 1 100 to 1 700 requests a second on this machine (p99 under 11 ms), against about 3 a
  second on average at this load.
- **Sink with Elasticsearch unreachable** (Development's direct sink; production does not use it). A throwaway
  `Web.Bff` with production values plus `Observability:Elasticsearch:Enabled = true` and an endpoint nobody serves, 70 s
  of load at full speed (4 parallel clients, no pause), against the same instance with the sink off:

  | Scenario | Requests | Per second | p50 / p95 / p99 / max (ms) | stderr |
  |---|---|---|---|---|
  | Sink off (baseline) | 117 795 | 1 683 | 0.8 / 7.0 / 8.8 / 85 | nothing |
  | Closed port, buffer 10 000 (default) | 101 268 | 1 447 | 1.0 / 7.8 / 10.9 / 111 | one line: `0 log events dropped (buffer full), 79500 log events in 318 batches not delivered and 0 documents rejected in the last minute. Last error: … actively refused it. (127.0.0.1:9299)` |
  | Closed port, buffer 100 | 118 293 | 1 690 | 0.8 / 6.8 / 8.5 / 64 | one line: `96794 log events dropped (buffer full), 2800 log events in 56 batches not delivered …` |
  | Hung endpoint (accepts, never answers), buffer 10 000 | 115 890 | 1 656 | 0.8 / 6.8 / 8.6 / 179 | one line: `0 log events dropped (buffer full), 50000 log events in 200 batches not delivered … Last error: … HttpClient.Timeout of 10 seconds elapsing.` |

  No request waited for Elasticsearch and none failed (every answer as in the baseline: 401 / 401 / 200), and every
  line still reached stdout (requests + 7 lines each time). Failed sends end in lost batches rather than a full buffer:
  refused connections fail at once, and a hung Elasticsearch holds several batches at a time for the 10-second timeout
  while the buffer keeps taking new lines; only the small buffer filled. The one cost is the work of building the
  batches it tries to send: about 14 % less throughput at saturation with refused connections, at about 500 times the
  expected load. One summary line per minute on stderr in every case.
- **Fixed by the check** (`BB.Observability`, `ElasticsearchSinkDiagnostics` and `PlatformLoggerFactory`): the first
  run (before the fix) found that (1) every failed batch was counted once per attempt (2 × 115 batches reported as 230:
  `ExportResponseCallback` runs for each attempt) and (2) besides our minute summary, the Elastic sink wrote its own
  stderr line for every lost batch (`Failure to export events over to Elasticsearch. (Permanent, 500 events)`, 173
  lines in 75 s, about two a second), so "once a minute" did not hold. Now a batch is counted once, when it is given up
  (`ExportMaxRetriesCallback`, with its event count); a failed attempt only keeps the reason; documents refused one by
  one are counted apart; and the sink's own per-batch and per-drop lines are filtered out of Serilog's `SelfLog` (any
  other Serilog problem still reaches stderr). The summary line is now `Elasticsearch log sink: N log events dropped
  (buffer full), M log events in B batches not delivered and R documents rejected in the last minute. Last error: …`.
  Tests: `BB.Observability.Tests` +6 (a refused batch counted once with its events, the summary and its reset, the
  `SelfLog` filter).
- **Build and tests:** the services were left running, so the solution was built and tested into a separate output
  folder (`dotnet build Company.sln --artifacts-path backend/bin/l4-artifacts`, removed afterwards): 0 warnings,
  **382 tests** green (`BB.Observability.Tests` 68). The running services still use their L3 build; the fix reaches
  them at their next build and start. Frontend unchanged in L4: lint, type check, 117 tests and build green.

### Phase L5: Browser errors

**Done** (decided and built 2026-12-08, §10 "Browser errors"; "As built (phase L5)" below).

- **Deliverables:**
  - `Web.Bff`: `POST /bff/client-errors` (B1, B6), rate-limit policy `client-errors`, request validation and size
    limit.
  - `BB.Observability`: the logger that writes forwarded browser errors as `web-frontend` documents (B5), with its
    data stream `logs-company.web_frontend-<environment>`.
  - Frontend: the `clientErrors` reporter, global listeners, `AppErrorBoundary` and `errorReference()` changes, chunk
    load "reload", build version, `build.sourcemap: 'hidden'` (B7), i18n if any text is added.
  - Kibana saved search **Browser errors** in the setup job; runbook (§12 and `backend/README.md`) updated.
  - A development-only crash route (`/__dev/crash`, only when `import.meta.env.DEV`, absent from production bundles)
    for the demo and for checking the error page.
- **Tests:**
  - Frontend: classification (API and network errors ignored, other origins ignored, chunk loads recognised), one
    report per error per page load, at most 10, nothing sent when signed out, a failed report is not reported, the
    error page shows the browser reference.
  - `Web.Bff`: `401` without a token, `202` and exactly one `Error` document with the §10 fields, `400` for a bad id or
    kind, `413` when too large, `429` over the limit, `url.path` never holds a query string, the user comes from the
    token only.
- **Demo** (needs a **signed-in user**: the seeded admin password no longer works on this machine, §14 item 10, so
  the user signs in in the browser pane, or gives the password of a test account):
  1. Open `/__dev/crash`: the error page shows a reference with the copy button; **Browser errors** and **Error by id**
     in Kibana find it with the stack, route, user and app version.
  2. Throw an uncaught error from the browser console of the signed-in app: a second `web-frontend` document, no UI.
  3. Sign out and open `/__dev/crash`: the error page shows no reference and nothing is sent.
  4. 31 reports in a minute from one user: the 31st is refused with `429`.

### As built (phase L5)

Built 2026-12-08 as planned in §10 "Browser errors" (B1–B7); differences and findings:

- **`Web.Bff`** (`ClientErrors/ClientErrorEndpoints.cs`): `POST /bff/client-errors`, `RequireAuthorization`, policy
  `client-errors`, no antiforgery (bearer token, no cookie). The `Content-Length` is checked first, and the body is read
  with a hard 16 KB cap even without one (`413` either way); invalid JSON is `400` like a bad id or kind. Cuts: message
  1,000, stack 8,000, type 200, path 2,000, route 500, version 100, user agent 512 characters. `path` loses anything
  after `?` or `#` and must start with `/`; a `lastTraceId` that is not 32 lowercase hex (or is all zeros) is dropped;
  `user.id` comes only from the token. The user agent is the request's `User-Agent` header, not a body field.
- **Rate limit:** `RateLimiting:ClientErrors` (30 per minute, fixed window) partitioned by the token's `sub`. For that
  `UseRateLimiter()` now runs **after** `UsePlatformAuthentication()` in `Web.Bff` (the sign-in policies are per IP and
  are not affected).
- **`BB.Observability`:** `AddBrowserErrorLog()` (after `AddPlatformObservability`) registers `IBrowserErrorLog`, a
  second Serilog logger built by the same `PlatformLoggerFactory` with `service.name: web-frontend` and version
  `unknown` by default; each report sets `service.version` to its `appVersion`. Browser time goes to `event.created`
  through an internal property, because the ECS converter otherwise writes the log time there.
- **Bug found in the demo and fixed:** `Elastic.CommonSchema` hands **every document the same cached `Service`
  object**, and the Elasticsearch sink serializes documents later, in batches. Setting the service from the log event
  changed that shared object, so a process with two services' loggers stored documents with the other one's name and
  version: the first demo report (**7PT1-MWXC**) was stored as `web-bff 1.0.0+b720684…`, and test-host `web-bff` lines
  at 20:45 as `web-frontend` (both left in the development data). `EcsFormatting` now gives each document a `Service`
  of its own; regression test in `BrowserErrorLogTests`. Single-service processes were not affected.
- **Frontend:** `shared/errors/clientErrors.ts` (id, classification, de-duplication by error object and by message +
  first stack frame, 10 per page load, body cut to 16 KB) sends through the new `httpClient.sendWithSession()` (token
  and new `traceparent`, `keepalive`, no retry, no refresh, never rejects); `httpClient` keeps `lastTraceId()`. The
  session flag comes from `AuthProvider`, the route pattern from the data router's matches. Chunk-load failures are
  recognised before the other-origin check (their message holds a URL). `/__dev/crash` is added only when
  `import.meta.env.DEV`; the production bundle has no trace of it and no `sourceMappingURL`, with the `.map` files next
  to it. Version: `package.json` version + `git rev-parse --short HEAD` (`0.0.0+b720684` in the demo). New i18n keys:
  `actions.reload`, `errors.chunkLoadBody` (ar, en).
- **Tests:** `Web.Bff.Tests` +15 (`ClientErrorTests`: 401, 202 with one `web-frontend` document and the ECS places,
  400 cases, 413 with and without `Content-Length`, cuts, 429 per user, `url.path`, user from the token, bad
  `lastTraceId`), `BB.Observability.Tests` +4 (data stream, service and version, needs `AddPlatformObservability`, the
  shared-`Service` regression). Backend: 0 warnings, **404 tests** green (built into a separate artifacts folder while
  the services ran). Frontend: lint, type check, **140 tests** (reporter, error boundary) and build green.
  `Audit.IntegrationTests` failed once in a full parallel run and passed alone and in the next full run (not
  investigated).
- **Demo** (user signed in in the app's browser pane; `Web.Bff` restarted with the fix):
  1. `/__dev/crash` showed **STSZ-WXXG**; the document has `service.name: web-frontend`, version `0.0.0+b720684`,
     `labels.error_kind: render`, route and `url.path` `/__dev/crash`, the stack, `user.id` and
     `labels.last_trace_id`. The **Browser errors** query and **Error by id** (`error.id: stsz-wxxg`) find it.
  2. An uncaught error thrown from the page: **VWX0-9D4N** (`uncaught`), no UI.
  3. Signed out (before the fix, same code path): no reference on the error page and no request to
     `/bff/client-errors`.
  4. 31 reports in a row from the signed-in page: 30 × `202` (30 documents), the 31st `429` with `Retry-After: 60`.

---

## 14. Still open

The logging phases L0–L5 are done; what follows was left out on purpose, found while building, or could not be shown
on this machine.

1. **Production Elasticsearch:** self-managed cluster or Elastic Cloud, its size, replicas, TLS and backups
   (snapshots). Needed before the first production deployment. Starting size from the L4 volume check (§13 "As built
   (phase L4)"): about 0.2 million documents and well under 0.1 GB stored per day at the assumed load, so 30 days of
   retention fit in a few GB with one replica; the setup job then runs against it with production passwords and
   `LOGS_RETENTION_DAYS=30`, and the Filebeat API keys are created there.
2. **Support access to Kibana:** local Kibana users with `company_logs_reader`, or single sign-on through our Identity
   service (OIDC in Kibana needs a paid Elastic license) or the company's identity provider.
3. **Alerts:** a Kibana rule on "more than N errors in 5 minutes" (index threshold rules are in Basic) and where it
   notifies (email, Teams, later the Notification service). Proposed after L4.
4. **Browser errors** (L12): built in **phase L5** (§10 "Browser errors", §13 "As built (phase L5)"). Left out on
   purpose: errors before sign-in or after the session ended (B1), and resolving minified production stacks
   automatically (B7); keeping each version's `.map` files with its build artifacts is for the deployment pipeline.
5. **OpenTelemetry tracing and Elastic APM** (L11): spans with timings per call, database and Kafka; adds an OTel
   collector or APM server. Proposed after the logging phases.
6. **Changing levels at runtime in production** without redeploying (`Logging:LogLevel` reloads from the file;
   containers may need a configuration source that reloads).
7. **Several instances of one service:** nothing in this plan assumes one instance (`host.name` tells instances apart),
   but the outbox publisher already does (`OutboxPublisher` remarks).
8. **Production hosts:** the Filebeat sample assumes Docker hosts with the `json-file` log driver (§9 "As built
   (phase L4)"). If production runs on Kubernetes, the same `filestream` + `ndjson` input moves to Filebeat's
   `kubernetes` autodiscover provider (a DaemonSet); the documents and data streams stay the same.
9. **L9 for database failures** (seen in the L2 demo, §6 "As built (phase L2)"): EF Core and the Oracle provider write
   three `Error` lines of their own, without `error.id`, next to the handler's one. To decide: levels above `Error` for
   those categories, or a filter that drops them only inside a request or run that logs its own error.
10. **Warehouse → Sales trace not shown live** (L3): it needs a sign-in as a user who may edit warehouses, and nobody
    could sign in as admin during L3 and L4. The code path is covered by `BB.Messaging.Tests`; the steps to run it are
    in §7 "As built (phase L3)". Expected: about six documents for one edit (§13 "As built (phase L4)").
11. **Payments was never run locally:** it adopted `BB.Observability` in L1 (architecture tests check it), but it was
    not running during any demo, so no `payments` document has been seen in Elasticsearch yet.
12. **The L4 demo by a second person:** "from a screenshot to the cause in under a minute, by someone who did not write
    the code, with the runbook only" needs that person. The runbook was checked against the real saved searches,
    fields and data (§13 "As built (phase L4)").
13. **Security events and the trace:** since L3 security records carry the request's trace id, but the dashboard's
    Security events page neither shows nor filters on it (the Audit log does, `?correlationId=`).
14. **Slow proxy failures** (seen in the L2 demo): a stopped service made each refused attempt take 2 to 4 s on Windows,
    and React Query retries a 5xx twice. A shorter YARP connect timeout, or no client retry on 502 / 503, could be
    considered.
15. **OpenIddict lines:** kept at `Information` in production (about one document in eight at the assumed load, §13
    "As built (phase L4)"; they show which sign-in step failed, with tokens and codes redacted by OpenIddict). One line
    in Identity's `appsettings.json` (`"OpenIddict": "Warning"`) removes them if they turn out to be noise.
16. **Test runs write to the development Elasticsearch:** `Web.Bff.Tests` builds its gateway in the `Development`
    environment and loads `appsettings.Development.json`, so while the local stack runs, its lines (for
    example `Proxy error … cluster slow, destination http://127.0.0.1:…` with an error id) land in
    `logs-company.*-development` next to real ones. Turning the sink off in test hosts would keep the **Errors** search
    clean. Their `service.version` is the test host's (`17.14.1`).

---

## 15. Out of scope

- A logs screen in our own dashboard (L1).
- Metrics (request rates, CPU, memory, Kafka lag) and dashboards for them.
- The business audit trail: already done in [AUDIT-PLAN.md](AUDIT-PLAN.md).
- Logging request or response bodies, for any route.
- Logs of the infrastructure itself (Oracle, Kafka, Elasticsearch containers); the agent of §9 can collect them later.
