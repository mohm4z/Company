# Company

Company is a business application built as **microservices**. It has a React frontend, an API gateway
(Backend for Frontend), and one .NET service for each business area. Every service owns its own Oracle schema.

It includes two working end-to-end examples that go from a React screen all the way to the database:

- **Sales → Customers**: name, email, phone
- **Inventory → Warehouses**: code, name, location

Both have full CRUD: list with search and paging, create, update and delete. Use them as the reference pattern when you build new features.

A third example shows **asynchronous messaging between services with Kafka**:

- **Inventory → Kafka → Sales**: every warehouse change in Inventory is published as an event; Sales keeps its own copy
  of the warehouses and offers it as the **Default warehouse** drop-down in the customer form. Add a warehouse in
  Inventory and it appears in Sales within about a second, without Sales ever calling Inventory.

On top of them the platform has its own sign-in (our own tokens), permission-based authorization with an admin
console, an audit trail of every data change and security event, technical logs in Elasticsearch + Kibana with an
error reference the user can send to support, realtime screen updates (SignalR), caching in Redis, and metrics in
Prometheus + Grafana with alerts. The full list is in [Features](#features); to run all of it on your machine, see
[Run everything](#run-everything-on-one-machine).

---

## Contents

- [Features](#features)
- [Architecture](#architecture)
- [Tech stack](#tech-stack)
- [Repository layout](#repository-layout)
- [Services](#services)
- [Backend design](#backend-design)
- [Frontend design](#frontend-design)
- [How a request flows](#how-a-request-flows)
- [Messaging between services (Kafka)](#messaging-between-services-kafka)
- [Getting started](#getting-started) ([run everything on one machine](#run-everything-on-one-machine))
- [API documentation (Swagger)](#api-documentation-swagger)
- [Tests and quality checks](#tests-and-quality-checks)
- [Adding new work](#adding-new-work)
- [Project status](#project-status)
- [More documentation](#more-documentation)

---

## Features

Everything below is built and covered by tests. Design notes for the bigger pieces are in
[docs/plans/AUTH-PLAN.md](docs/plans/AUTH-PLAN.md), [docs/plans/AUDIT-PLAN.md](docs/plans/AUDIT-PLAN.md),
[docs/plans/LOGGING-PLAN.md](docs/plans/LOGGING-PLAN.md), [docs/plans/CACHING-REALTIME-PLAN.md](docs/plans/CACHING-REALTIME-PLAN.md),
[docs/reference/METRICS.md](docs/reference/METRICS.md) and [docs/reference/EVENT-COMPATIBILITY.md](docs/reference/EVENT-COMPATIBILITY.md). The production
readiness fixes are listed in [docs/reviews/readiness/ROUND2-FIXES.md](docs/reviews/readiness/ROUND2-FIXES.md) and [docs/reviews/readiness/ROUND3-FIXES.md](docs/reviews/readiness/ROUND3-FIXES.md).

### Business services

| Service | Feature |
|---|---|
| **Sales** (`Sales.Api`) | **Customers**: name, email, phone, default warehouse. List with prefix search on name, email or phone and **keyset (cursor) paging** on indexes; the total is counted only when asked (`includeTotal`). Create (with `Idempotency-Key`), update, delete. A customer by id is cached. Unique email (`409` with a field error). Keeps its own copy of Inventory's warehouses, fed by Kafka (`GET /api/sales/warehouses`); a warehouse deleted in Inventory stays as inactive and is marked "deleted in Inventory". |
| **Inventory** (`Inventory.Api`) | **Warehouses**: code, name, location. Full CRUD with search and paging; create takes an `Idempotency-Key`; reads are cached. Publishes `WarehouseCreated` / `Updated` / `Deleted` to Kafka through its outbox; `POST /warehouses/republish` re-sends every warehouse. |
| **Payments** | Scaffold only (layers in place, no features yet). |

### Platform services

| Service | Feature |
|---|---|
| **Gateway** (`Web.Bff`, YARP) | Single entry point: routes `/api/sales`, `/api/inventory`, `/api/identity`, `/api/authz`, `/api/audit`, `/api/workflow` and Identity's sign-in pages. Checks the access token on every `/api/*` call. Sign-in endpoints for the SPA (`/bff/auth/login`, `/token`, `/refresh`, `/logout`, `/me`) with the refresh token in an HttpOnly cookie. Sign-in rate limits per account, sign-in or session, with a per-IP fallback ([security-permissions.md §5](.factory/rules-details/code/security-permissions.md#5-the-gateway-webbff)). One Swagger page for every service. Receives browser errors of signed-in users (`POST /bff/client-errors`). |
| **Identity** (`Identity.Api`) | Users and our own OpenID Connect server (OpenIddict on Oracle): authorization code + PKCE, one-time refresh tokens, revoke, discovery and JWKS. Login page support: lockout after failed attempts, forced password change on first sign-in. Users admin API: create (with `Idempotency-Key`), edit, disable / enable, reset password, unlock, list and end sessions. The first administrator is seeded once per release, in the migration Job. Publishes user lifecycle events and security events (`SignInSucceeded`, `SignInFailed`, `UserLockedOut`, `PasswordChanged`, `SessionRevoked`). |
| **Authorization** (`AuthZ.Api`) | Permission catalog built from the manifests every service publishes (Arabic and English names; removed permissions are marked deprecated). Roles made of permissions, roles given to users (never permissions directly; create and assign take an `Idempotency-Key`), read-only system role **Platform Administrator**. Publishes every user's effective permissions to a compacted topic, so services and the gateway apply a change within about a second, without a new sign-in. |
| **Audit** (`Audit.Api`) | Append-only store of **data changes** (who changed which record, from which value to which value) from every service, and of Identity's **security events**. Search with filters and keyset paging, one record's details, history of one record, everything done in one request (by correlation / trace id), filter values, user picker. Retention job (2 years by default, deleted in batches), run by one pod per cycle (`IJobLock`). |
| **Notification** (`Notification.Api`) | Realtime hub (SignalR, `/hubs/notification`) with a Redis backplane, so it runs as many pods. Consumes `notification.realtime.v1` and tells the subscribed browsers "this changed, refetch it"; who may subscribe to a topic comes from each service's topic manifest (`notification.realtime-topics.v1`). |
| **Background jobs** (`Sales.Worker`, `Inventory.Worker`, `BB.Jobs`) | One job server per business service (Hangfire on the service's own Oracle schema, 2 pods). Recurring housekeeping jobs (old outbox/inbox rows, job history), run history with progress, retries, timeouts and one-runner locks. Management API per worker under `/api/jobs/{service}` (View / Manage permissions, `Idempotency-Key`, audited) and **Administration → Background jobs** in the app: overview of every service, run now / run at, pause / resume, run details, retry / cancel. A killed pod's run resumes on another pod; docs/plans/BACKGROUND-JOBS-PLAN.md. |
| **Workflow** (`Workflow.Api`) | The platform's generic workflow engine ([docs/plans/WORKFLOW-PLAN.md](docs/plans/WORKFLOW-PLAN.md)). Built: the HTTP API under `/api/workflow` (definitions, cases, tasks, jobs, messages, directory, calendars, settings, version moves; published in `backend/Platform/Workflow/docs/api/openapi.json`), Kafka commands in (`workflow.commands.v1`, transactional inbox) and events out through the outbox (`asyncapi.json`), timers and background rounds in the API host, and `Platform.Workflow.Client` for the systems that use it. Not everything is proven: of the 45 points of [docs/status/WORKFLOW-STATUS.md](docs/status/WORKFLOW-STATUS.md), 11 are built and tested, 29 built but not proven (open review findings), and 6 not built or missing a promised behaviour (definitions, cases, conditions, voting, read rules per case, the outside scheduler). |
| Files, MasterData, Scheduler | Folders reserved, nothing built yet. |

### Building blocks (shared libraries)

| Library | What it gives every service |
|---|---|
| `BB.Domain` | `Entity`, `AggregateRoot`, `ValueObject`, strongly typed ids, `Result` / `Error` (errors are values, made only from the generated definitions of an error catalog), the platform's error codes (`PLT`), domain events, specifications, business rules. |
| `BB.Application` | Ports used by use cases: `IOutbox` (publish an integration event in the same transaction), `ICurrentUser`, `IJobLock` (one runner for a background job), `IIdempotencyStore`; `PagedResult` and `CursorPage` for lists. |
| `BB.Web` | `Result` → RFC 9457 Problem Details with numbered error codes (`ToProblem()`: the error's kind decides the status, `codes` / `details` / per-field `errors`; `PlatformProblems` for the pipeline's answers); OpenAPI + Swagger setup and forwarded headers behind the gateway; `.WithIdempotency()` for create endpoints (the same `Idempotency-Key` and body replays the first answer, a different body answers `422`, one still running answers `409`). |
| `BB.Messaging` | Kafka producer, transactional **outbox** (table, save interceptor, background publisher with retry; one pod publishes at a time through `OUTBOX_LOCK`) and **inbox** consumer base (exactly-once processing by message id; a message that keeps failing goes to `<topic>.dlq`). Kafka TLS / SASL settings. Carries the W3C trace context through Kafka. Metrics: outbox backlog and age, consumer lag per group / topic / partition. |
| `BB.Security` | Validates our JWT against Identity's keys (`AddPlatformAuthentication`), `ICurrentUser` from the token. |
| `BB.Observability` | Technical logging for every service and the gateway: `ILogger<T>` lines as ECS JSON (Serilog inside only), direct to Elasticsearch in development and stdout in production; one request line per call; **error id** (`7K3Q-9XMA`) on every unexpected failure, returned in the `500` answer; trace ids across HTTP, Kafka and background jobs; browser error documents (`web-frontend`). **Metrics**: OpenTelemetry on `/metrics` in the Prometheus format (requests per route, runtime, HTTP client, and every `Company.*` meter), served only to direct requests. |
| `Platform.Authorization.Client` | Publishes the service's permission manifest, keeps every user's permissions in memory, `.RequirePermission(...)` on endpoints (a service with an unprotected endpoint refuses to start), `/health/ready`. |
| `Platform.Audit.Client` | EF Core interceptor that records changes of entities marked `IsAuditable(...)` into the service's outbox, in the same transaction as the change (`IsNotAudited()` keeps secrets out). Used by Sales (Customer), Inventory (Warehouse), Authorization (Role, user access) and Identity (User). |
| `BB.Infrastructure` | Oracle connection settings (pool, timeouts) and the database readiness check; Oracle pool metrics; the EF Core stores behind `IIdempotencyStore` (`IDEMPOTENCY_KEYS`) and `IJobLock` (`JOB_LOCK`). |
| `BB.Redis` | The two Redis roles, `Redis:Cache` (evictable) and `Redis:Coordination` (`noeviction`, AOF), with a key prefix per environment; Data Protection key rings in Redis. |
| `BB.Caching` | `HybridCache` (FusionCache): memory → `Redis:Cache` → the source, tags, invalidation after commit, and a backplane so every pod drops its copy. |
| `Platform.Notification.Client` | Publishes the service's realtime topic manifest, and a "changed" message for every committed change (through the outbox). |

### Frontend (React)

| Area | Feature |
|---|---|
| Shell | Layout with topbar, sidebar and mobile drawer; Arabic by default (RTL) and English; error pages; modules and routes guarded by permissions (`<Can>`, route and sidebar permissions). |
| Sign-in | Login page (lockout, rate-limit and forced password change messages), silent token refresh, sign-out, "no access yet" page for users with no permissions. The access token lives in memory only (never `localStorage`); a reload gets a new one through the refresh cookie. |
| Sales / Inventory | Customers and Warehouses screens: table, search, paging (Customers page with a cursor and count once per search), create / edit dialogs (Zod validation, server field errors), delete, and a **History** link to the audit trail of the record. Create forms send an `Idempotency-Key` and keep it while the form is unchanged, so a retry after a timeout normally gets the first answer back instead of creating twice (the limits of that guarantee: [backend.md §8](.factory/rules-details/code/backend.md#8-concurrency-idempotency-consistency)). Screens refresh by themselves when the data changes (SignalR). |
| Administration | Overview, Users, Sessions, Roles (permissions grouped by service), User roles, User permissions (with their source role), Permission catalog. |
| Audit | Audit log (filters, details panel with old / new values, "everything in this request"), Security events, History of one record. |
| Errors | Every API call sends a W3C `traceparent`. A `5xx` shows a **reference number** with a copy button; a JavaScript crash of a signed-in user is reported to the gateway and shows its own reference. |
| Tooling | Typed API clients generated from each service's OpenAPI (orval + React Query); plop generators for modules and features; Vitest + MSW tests. |

### Infrastructure (local development, Docker)

| Piece | Feature |
|---|---|
| Oracle Free 23 | One schema per service: `SALES`, `INVENTORY`, `IDENTITY`, `AUTHZ`, `AUDITLOG`, `WORKFLOW`. EF migrations applied on startup in Development. |
| Kafka 4.1 (KRaft) + Kafka UI | Topics for warehouses, users, security events, audit entries, permission manifests and effective permissions (compacted), realtime changes and topic manifests, each with a `.dlq` twin; Workflow's case, task, job and definition events and its commands topic (with `workflow.commands.v1.dlq`). Kubernetes: `backend/deploy/kafka` declares every topic and user (Strimzi). |
| Valkey (Redis) + RedisInsight | Cache and coordination (two roles), see [Redis](backend/README.md#redis-valkey-for-caching-and-coordination). |
| Elasticsearch + Kibana 9.6.0 | Security on, ILM retention (14 days in development), one data stream per service, saved searches **Errors**, **Error by id**, **Request story**, **Slow requests**, **Kafka consumer failures**, **Browser errors**. A Filebeat sample for production shipping. |
| Prometheus + Grafana | Prometheus scrapes every service's `/metrics` and evaluates the alert rules; Grafana shows the **Company services** dashboard. Kubernetes: a ServiceMonitor per service (Helm chart), the alert rules and the dashboard in `backend/deploy/observability`. See [docs/reference/METRICS.md](docs/reference/METRICS.md). |
| Kubernetes | One Helm chart for every service (`backend/deploy/helm/platform-service`): 2+ pods, PodDisruptionBudget, non-root read-only containers, migrations and seeding as a pre-upgrade Job, ServiceMonitor. CI on every push and pull request (`.github/workflows/ci.yml`). |

---

## Architecture

![Architecture: browser and Web.Bff gateway on the left; Kafka on top; Sales.Api and Inventory.Api side by side in the middle; each service's Oracle schema below it](docs/architecture/architecture.svg)

Read it top to bottom:

- **Top: Kafka** (Docker, KRaft): broker on `:9092`, topic `inventory.warehouses.v1`, Kafka UI on `:8080`.
- **Middle: the services**, side by side. `Inventory.Api` **publishes** warehouse events to the topic (outbox);
  `Sales.Api` **consumes** them (consumer group `sales-service`, inbox).
- **Bottom: Oracle** (`:1521`), one schema per service, directly under the service that owns it.
- **Left: the entry point.** The browser calls `/api/*`; `Web.Bff` (`:5016`) routes `/api/sales/*` and `/api/inventory/*`
  to the services.

Gray arrows are synchronous HTTP calls (browser → gateway → service → its own schema). Services never call each other:
they integrate **asynchronously through Kafka** (thick orange arrows). See [Messaging between services (Kafka)](#messaging-between-services-kafka).
The diagram source is [`docs/architecture/architecture.svg`](docs/architecture/architecture.svg) (plain SVG: edit it in any text editor).

### The whole platform

The diagram above shows the first Kafka example. This one shows everything that is built today: sign-in, permissions,
audit, realtime, caching and logs.

![Full platform architecture: browser and operator tools on top; the edge with the Web.Bff gateway and the /hubs ingress rule; Sales, Inventory, Identity, AuthZ, Audit and Notification in one row; Kafka with every topic, its producers and consumers; Oracle, Valkey (Redis) and Elasticsearch with Kibana at the bottom](docs/architecture/architecture-full.svg)

Read it top to bottom:

- **Top: who uses the system.** The React app in the browser, and operators with Kibana, Kafka UI, RedisInsight,
  Swagger, Grafana and Prometheus.
- **Edge.** HTTP (`/api/*`, `/bff/*`, `/identity/*`) goes to `Web.Bff`; the WebSocket `/hubs/*` goes straight to
  `Notification.Api` in production (in development `Web.Bff` proxies it). Every service runs as many pods, with no
  sticky sessions.
- **Middle: the services.** Two business services, each with its background-jobs worker (`Sales.Worker`,
  `Inventory.Worker`, the dashed box), and four platform services. The colored chips on each box name what
  it uses below: its own Oracle schema, a Redis role, Kafka, and logs to Elasticsearch.
- **Kafka.** Every topic with who publishes it (`from`) and who consumes it (`to`). Services publish through their
  outbox and consume through their inbox.
- **Bottom: the shared infrastructure.** Oracle (one schema per service), Valkey with its two roles (`Redis:Cache` and
  `Redis:Coordination`), Elasticsearch + Kibana for technical logs, and under them Prometheus + Grafana, which scrape
  every service's `/metrics`.

The diagram source is [`docs/architecture/architecture-full.svg`](docs/architecture/architecture-full.svg) (plain SVG).

Key ideas:

- **One service per bounded context.**
  - Sales, Inventory, Payments and the others are separate deployable APIs.
  - A service never references another service's code. It may only use that service's `*.Contracts` or a `Platform.*.Client` package. Architecture tests enforce this.
- **Database per service.**
  - Each service connects with its own Oracle user/schema (`SALES`, `INVENTORY`).
  - A service cannot read another service's tables.
- **Services talk through events, not calls.**
  - A service that owns data publishes integration events to Kafka; a service that needs that data keeps its own
    copy, updated by a consumer. Example: Inventory publishes warehouse events, Sales keeps `SALES.WAREHOUSES`.
  - Topic names and event records live in the publisher's `*.Contracts`, which the consumer is allowed to reference.
  - Transactional **outbox** (publisher) and **inbox** (consumer) make it reliable: no lost events, no double processing.
- **Single entry point.**
  - The browser talks only to `Web.Bff`, a YARP gateway.
  - The gateway routes `/api/<service>/*` to the right service and strips the prefix.
  - It also serves the sign-in endpoints `/bff/auth/*` and routes Identity's sign-in pages (`/identity/connect/authorize`,
    `/identity/account/*`). See [Sign-in](#sign-in-auth-plan-phases-1-and-2).
- **Every API call carries our own token.**
  - `/api/*` needs a valid access token, checked by the gateway and again by each service (`BB.Security`); no token → `401`.
  - It also adds the `X-Gateway` and `X-Upstream-Service` response headers, so you can see the hop in the browser's Network tab.
- **Every change is audited, every failure has a reference.**
  - Changes of auditable entities and Identity's security events reach the Audit service through the outbox and Kafka.
    See [Audit trail](#audit-trail).
  - Technical logs go to Elasticsearch; one trace id follows a user action from the browser to every consumer, and an
    unexpected failure shows the user an error id that support finds in Kibana. See
    [Technical logs and error reference](#technical-logs-and-error-reference).
- **Measured, with alerts.**
  - Every service exposes metrics (requests per route, runtime, Oracle pool, outbox backlog, Kafka consumer lag,
    permission cache age, cache hits) to Prometheus. Grafana shows them per service, and alerts fire when the outbox
    backlog or a consumer's lag keeps growing for 5 minutes. See [docs/reference/METRICS.md](docs/reference/METRICS.md).
- **Safe to retry, safe to run as many pods.**
  - Create endpoints accept an `Idempotency-Key`: a retry with the same key normally gets the first answer instead of a
    second record. The default path is not exactly-once (a crash between the business commit and the stored answer
    lets the retry run again); where a duplicate must be impossible the answer is stored in the business transaction
    (`atomic: true`) or a unique business key decides
    ([backend.md §8](.factory/rules-details/code/backend.md#8-concurrency-idempotency-consistency)). The one create
    without it is a new partner key, whose secret is shown once and never replayed.
  - Updates use optimistic concurrency: `409` when someone saved first; Integration's management API uses `If-Match`
    and answers `412` (stale) or `428` (missing).
  - One pod at a time publishes the outbox and runs each background job (row locks in Oracle); seeding runs once per
    release in the migration Job.
- **Events change without breaking consumers.**
  - Within a topic version only additive changes are allowed; a breaking change gets a new `.v<n+1>` topic, and
    consumers ignore fields they do not know. Contract tests read every event's baseline sample. See
    [docs/reference/EVENT-COMPATIBILITY.md](docs/reference/EVENT-COMPATIBILITY.md).
- **Domain-Driven Design inside each service.**
  - Each service has Domain, Application, Infrastructure, Api and Contracts layers, with strict reference rules.
- **Contract-first frontend.**
  - Every service publishes an OpenAPI document.
  - The frontend generates typed React Query clients from it with orval. Nobody writes these clients by hand.

---

## Tech stack

| Area | Technology |
|---|---|
| Backend | .NET 10 (SDK 10.0.404), ASP.NET Core minimal APIs, C# |
| Persistence | EF Core 10 + Oracle.EntityFrameworkCore, EF migrations |
| Database | Oracle Database Free 23 in Docker (`gvenzl/oracle-free`) |
| Gateway / BFF | YARP reverse proxy (`Web.Bff`) |
| Messaging | Apache Kafka 4.1 in Docker (KRaft, no ZooKeeper), Confluent.Kafka client, outbox + inbox in `BB.Messaging` |
| Kafka tooling | Kafka UI (`ghcr.io/kafbat/kafka-ui`) to browse topics, messages and consumer lag |
| API docs | Microsoft.AspNetCore.OpenApi + Swagger UI |
| Errors | Numbered error codes `<CAT>-<SVC>-<NNNN>` (`BUS-SAL-0001`) from one catalog per owner, English and Arabic messages, allocated and generated by `backend/Tools/ErrorCatalog` ([docs/reference/ERROR-CATALOG.md](docs/reference/ERROR-CATALOG.md)); RFC 9457 Problem Details with `codes`, `details`, per-field `errors`, `traceId`, and an `errorId` on a `500` / logged `503` |
| Identity | OpenIddict (OpenID Connect server, code + PKCE) in `Identity.Api`, JWT bearer validation in `BB.Security` |
| Technical logs | `ILogger<T>` in code, Serilog + ECS formatting inside `BB.Observability`, Elasticsearch + Kibana 9.6.0 in Docker, Filebeat for production |
| Metrics | OpenTelemetry .NET (Prometheus exporter), Prometheus 3.5 and Grafana 12.1 in Docker; ServiceMonitor and PrometheusRule (Prometheus Operator) in Kubernetes |
| Cache / coordination | Valkey (Redis protocol), FusionCache as `HybridCache`, SignalR Redis backplane |
| Deployment | Docker images per service (non-root), one Helm chart, Strimzi `KafkaTopic` / `KafkaUser` resources, GitHub Actions CI |
| Frontend | React 19, TypeScript, Vite |
| Data fetching | TanStack Query + orval-generated clients |
| Forms | react-hook-form + Zod |
| UI / i18n | SCSS Modules, i18next (Arabic default, RTL, plus English) |
| Testing | xUnit (backend), Vitest + Testing Library + MSW (frontend) |
| Quality | `TreatWarningsAsErrors`, central package management, ESLint (incl. folder boundaries), stylelint |

---

## Repository layout

```
Company/
├── backend/                     .NET solution (Company.sln)
│   ├── BuildingBlocks/          shared technical libraries (BB.*); never reference a service
│   │   ├── BB.Domain            Entity, AggregateRoot, ValueObject, Result, Error, domain events
│   │   ├── BB.Web               Result → ProblemDetails, OpenAPI + Swagger setup
│   │   ├── BB.Messaging         Kafka: producer, outbox (table + publisher), inbox consumer base, trace propagation
│   │   ├── BB.Application       ports shared by use cases (IOutbox, ICurrentUser)
│   │   ├── BB.Security          JWT validation against Identity (AddPlatformAuthentication), ICurrentUser implementation
│   │   ├── BB.Observability     technical logs (ECS, Elasticsearch), request lines, error id, browser errors, /metrics
│   │   ├── BB.Infrastructure    Oracle settings + readiness, idempotency store, job lock
│   │   ├── BB.Redis             the two Redis roles, Data Protection keys
│   │   └── BB.Caching           HybridCache (FusionCache) with tags and a backplane
│   ├── Services/                business services
│   │   ├── Sales/               src/ (Domain, Application, Infrastructure, Api, Contracts), tests/, docs/, deploy/
│   │   ├── Inventory/
│   │   └── Payments/
│   ├── Platform/                cross-cutting platform services
│   │   ├── Identity/            Identity.*: users, sign-in, our own OpenID Connect tokens
│   │   ├── Authorization/       AuthZ.* + Platform.Authorization.Client
│   │   ├── Audit/               Audit.*: audit trail store and API + Platform.Audit.Client (change capture)
│   │   ├── Notification/        Notification.Api (SignalR hub) + Platform.Notification.Client
│   │   ├── Workflow/            Workflow.*: workflow engine (state: docs/status/WORKFLOW-STATUS.md) + Platform.Workflow.Client
│   │   └── Files, MasterData, Scheduler   (placeholders)
│   ├── BFF/Web.Bff/             API gateway (YARP) + sign-in endpoints /bff/auth (Auth/, RateLimiting/)
│   ├── Tests/                   solution-wide tests: architecture, deploy rules, event contracts, building blocks
│   ├── *.slnf                   one solution filter per service
│   ├── docker-compose.kafka.yml Kafka broker + topic creation + Kafka UI
│   ├── docker-compose.redis.yml Valkey (Redis) + RedisInsight
│   ├── docker-compose.observability.yml  Elasticsearch + Kibana + setup job
│   ├── docker-compose.metrics.yml        Prometheus + Grafana
│   ├── docker-compose.multipod.yml       several pods of each service behind nginx (optional)
│   ├── observability/           ILM, templates, roles, Kibana saved searches, Filebeat sample; metrics/ (alert rules + tests, local scrape config, Grafana provisioning)
│   ├── deploy/                  helm/platform-service (chart for every service), kafka/ (Strimzi topics and users), observability/ (PrometheusRule + Grafana dashboard)
│   ├── Directory.Build.props    shared build settings
│   └── Directory.Packages.props central NuGet versions
├── frontend/                    React application
│   ├── src/app/                 shell, router, layout, auth wiring
│   ├── src/modules/             one folder per business module (sales, inventory, ...)
│   ├── src/shared/              api client, ui kit, i18n, auth, hooks, styles
│   ├── generators/              plop generators for modules and features
│   └── orval.config.ts          OpenAPI → TypeScript client generation
├── docs/                        every document in the folder of its kind; map: docs/README.md
│   ├── plans/                   design and as-built notes: AUTH, AUDIT, LOGGING, CACHING-REALTIME, BACKGROUND-JOBS, INTEGRATION, WORKFLOW
│   ├── status/                  living status trackers (WORKFLOW-STATUS.md)
│   ├── reference/               METRICS.md, EVENT-COMPATIBILITY.md
│   ├── architecture/            architecture.svg, architecture-full.svg, auth-architecture.svg
│   └── reviews/                 readiness/ (rounds and their fixes), pull-requests/ (one review per PR)
├── .github/workflows/ci.yml     CI: backend + frontend build and tests, alert rule tests, image builds
├── HOW-TO-RUN.md                developer machine, staging and production
└── SCAFFOLD-REVIEW.md           full backend tree and project references
```

---

## Services

| Service | Port (dev) | Gateway route | Database schema | Status |
|---|---|---|---|---|
| `Web.Bff` (gateway) | 5016 | — | — | Running: routes Sales, Inventory, Identity, Authorization, Audit and Workflow (`/api/*` needs a token), sign-in endpoints `/bff/auth/*` (`/me` returns the user's permissions from its own snapshot cache), browser errors `/bff/client-errors`, combined Swagger page |
| `Sales.Api` | 5087 | `/api/sales/*` | `SALES` | Working: Customers CRUD; **consumes** warehouse events from Kafka; every endpoint needs a token and a permission |
| `Inventory.Api` | 5071 | `/api/inventory/*` | `INVENTORY` | Working: Warehouses CRUD; **publishes** warehouse events to Kafka; every endpoint needs a token and a permission |
| `Identity.Api` | 5061 | `/api/identity/*`, `/identity/connect/authorize`, `/identity/account/*` | `IDENTITY` | Working ([docs/plans/AUTH-PLAN.md](docs/plans/AUTH-PLAN.md) phases 1-3): users, local sign-in, OpenID Connect server (code + PKCE, refresh, revoke); the SPA signs in through it; **publishes** user and security events; `/users` API needs `Identity.*` permissions |
| `Payments.Api` | — | — | — | Scaffolded |
| `AuthZ.Api` (Authorization) | 5063 | `/api/authz/*` | `AUTHZ` | Working (auth plan phase 3): permission catalog from the services' manifests, roles, user roles; **consumes** user events and manifests, **publishes** every user's effective permissions |
| `Audit.Api` | 5097 | `/api/audit/*` | `AUDITLOG` | Working ([docs/plans/AUDIT-PLAN.md](docs/plans/AUDIT-PLAN.md) phases A-D): **consumes** audit entries from every service, Identity's security and user events; search, record details, entity history; retention job |
| `Notification.Api` | 5065 | `/hubs/*` (dev: through Web.Bff; production: ingress straight to it) | — | Working ([docs/plans/CACHING-REALTIME-PLAN.md](docs/plans/CACHING-REALTIME-PLAN.md)): SignalR hub with a Redis backplane; **consumes** `notification.realtime.v1` and pushes "changed" to subscribed browsers |
| `Workflow.Api` | 5067 | `/api/workflow/*` | `WORKFLOW` | Working, partly proven ([docs/plans/WORKFLOW-PLAN.md](docs/plans/WORKFLOW-PLAN.md), [docs/status/WORKFLOW-STATUS.md](docs/status/WORKFLOW-STATUS.md)): HTTP API (published OpenAPI document), **consumes** `workflow.commands.v1`, **publishes** case, task, job and definition events through its outbox, timers and background rounds; permission manifest, realtime topics, health |
| Files, MasterData, Scheduler | — | — | — | Folders reserved |

### Ports at a glance (local development)

| Port | What | Runs as |
|---|---|---|
| 5173 | React app (Vite dev server) | `npm run dev` |
| 5016 | `Web.Bff` gateway | `dotnet run` |
| 5087 | `Sales.Api` | `dotnet run` |
| 5071 | `Inventory.Api` | `dotnet run` |
| 5061 | `Identity.Api` | `dotnet run` |
| 5063 | `AuthZ.Api` (Authorization) | `dotnet run` |
| 5097 | `Audit.Api` | `dotnet run` |
| 5065 | `Notification.Api` (realtime hub) | `dotnet run` |
| 5067 | `Workflow.Api` | `dotnet run` |
| **6379** | **Valkey (Redis)**: cache and coordination | Docker container `company-redis` |
| 5540 | RedisInsight: http://localhost:5540 | Docker container `company-redisinsight` |
| 1521 | Oracle Free 23 (`FREEPDB1`) | Docker container `company-oracle` |
| **9092** | **Kafka broker**, for the services on the host (`Kafka:BootstrapServers = localhost:9092`) | Docker container `company-kafka` |
| 19092 | Kafka broker, for containers on the compose network (`kafka:19092`, used by Kafka UI) | same container, not published |
| 9093 | Kafka KRaft controller (internal) | same container, not published |
| **8080** | **Kafka UI**: http://localhost:8080 | Docker container `company-kafka-ui` |
| 9200 | Elasticsearch (bound to `127.0.0.1`) | Docker container `company-elasticsearch` |
| **5601** | **Kibana**: http://localhost:5601 | Docker container `company-kibana` |
| **9090** | **Prometheus**: http://localhost:9090 (Status → Targets, Alerts) | Docker container `company-prometheus` |
| **3000** | **Grafana**: http://localhost:3000, dashboard **Company services** | Docker container `company-grafana` |
| 5180 | Optional: several pods of each service behind nginx | `docker-compose.multipod.yml` |

Every service and `Web.Bff` also serve `GET /metrics` on their own port (for example http://localhost:5087/metrics).

---

## Backend design

Each service follows the same layering:

| Layer | Responsibility | May reference |
|---|---|---|
| `*.Domain` | Aggregates, value objects, business rules, repository interfaces. Returns `Result`, never throws for business errors. | `BB.Domain` |
| `*.Contracts` | Public messages other services may use: Kafka topic names (`Topics.cs`) and integration event records (`IntegrationEvents/`) | nothing |
| `*.Application` | Use cases: one folder per command/query with its handler; read-store and unit-of-work ports | Domain, Contracts, `BB.Application` |
| `*.Infrastructure` | EF Core `DbContext`, configurations, repositories, read models, migrations, Kafka consumers (`Messaging/Consumers/`) | Application, `BB.Infrastructure`, `BB.Messaging` |
| `*.Api` | Minimal-API endpoints, request records, permissions, `Program.cs` host | Application, Infrastructure, `BB.Web`, `BB.Security`, `BB.Observability` |

How a feature is laid out, using Sales → Customers as the example:

```
Sales.Domain/Customers/                 Customer (aggregate), CustomerId, CustomerErrors, ICustomerRepository
Sales.Domain/Shared/ValueObjects/       Email
Sales.Application/Features/Customers/   Commands/{Create,Update,Delete}Customer, Queries/{ListCustomers,GetCustomerById}
Sales.Infrastructure/Persistence/       SalesDbContext, Configurations/, Repositories/, ReadModels/, Migrations/
Sales.Api/Endpoints/Customers/          CustomerEndpoints.cs
Sales.Api/Requests/                     CustomerRequest.cs
```

Conventions:

- **Errors are values.**
  - Domain and application code return `Result` / `Result<T>` with `Error`s made from the service's error catalog
    (`SalesErrorCodes.Customer.Email.Taken.ToError()`): each has a numbered code (`BUS-SAL-0001`), a kind, a field and
    English and Arabic messages. New codes come only from the tool
    ([Recipe M](.factory/rules-details/code/recipes/m-error-code.md)); every code is in
    [docs/reference/ERROR-CATALOG.md](docs/reference/ERROR-CATALOG.md).
  - `BB.Web` turns them into RFC 9457 Problem Details; the kind decides the status (Code rule 5.5):
    - **400:** validation, with `details` (code, field, params) and an `errors` object keyed by field.
    - **404:** not found.
    - **409:** conflict, such as "email already used" (`BUS-SAL-0001` on `Email`), also with per-field `errors`.
    - **422 / 503:** refused on its merits (often by a third party) / a dependency did not answer (with `errorId`).
- **Writes vs reads.**
  - Commands go through the aggregate, the repository and `IUnitOfWork.SaveChangesAsync`. One `SaveChanges` is one transaction.
  - Queries use a read store with `AsNoTracking`.
- **Migrations.**
  - Each service has its own EF migrations and migration-history table in its own schema.
  - In `Development` they are applied automatically on startup.
- **Time** comes from `IClock` (`SystemClock` in Infrastructure), so it can be faked in tests.

---

## Frontend design

- `src/app/` is the app shell: router, layout (topbar, sidebar, mobile drawer), auth provider, error pages.
  - `app/modules.ts` lists the mounted business modules.
- `src/modules/<module>/` holds one folder per business area, each exporting routes, navigation and permissions.
  - Every feature is a vertical slice:
    ```
    modules/sales/features/customers/
      CustomersPage.tsx          page: list, search, paging, dialogs
      api/                       React Query hooks (the only place that imports generated clients at runtime)
      components/                table, form dialog
      schema.ts                  Zod schema (same rules as the backend aggregate)
      customers.test.tsx         Vitest + MSW tests
    ```
- `src/shared/` holds code shared across modules:
  - `api/`: the single HTTP client, Problem Details → `ApiError`, query client, and generated clients under `api/generated/<service>/`
  - `ui/`, `i18n/`, `auth/`, `hooks/`, `styles/`
- ESLint boundary rules stop modules from importing `app/` or each other. `shared/` cannot import modules.
- Routes declare `handle: { permission }` and the router wraps them in a permission guard.

---

## How a request flows

Example: saving a new customer.

1. **Frontend:**
   - `CustomerFormDialog` validates the input with Zod. If it is invalid, no request is sent.
   - `CustomersPage` calls `useCreateCustomerMutation()`.
   - The mutation calls the generated `createCustomer()`, which uses `httpClient.httpRequest`. The client adds:
     - the `/api` prefix
     - a W3C `traceparent` (the trace id that joins every log line of this action)
     - the bearer token (refreshed first through `/bff/auth/refresh` when it is about to expire)
     - JSON headers
   - In development, the Vite dev server proxies `/api/*` to `Web.Bff` on `:5016`.
2. **Gateway:** `Web.Bff` matches `/api/sales/{**}`. It then:
   - rejects the call with `401` without a valid access token
   - strips `/api/sales`
   - adds the `X-Forwarded-*` headers, including `X-Forwarded-Prefix`
   - forwards the request to `Sales.Api` on `:5087`
3. **Service:**
   - `BB.Security` validates the token again (signature through Identity's JWKS, issuer, audience `company-api`).
   - `CustomerEndpoints.CreateCustomer` maps the request to a `CreateCustomerCommand`.
   - `CreateCustomerCommandHandler` runs `Customer.Create(...)`, which applies the domain rules.
   - The handler checks that the email is unique and adds the customer through the repository.
   - `UnitOfWork.SaveChangesAsync` runs the `INSERT` into `SALES.CUSTOMERS` and, in the same transaction, an audit
     entry in `SALES.OUTBOX_MESSAGES` (`Platform.Audit.Client`), which reaches the Audit service through Kafka.
4. **Response:**
   - On success: `201 Created` with a `CustomerDto`. The frontend invalidates the customers list, which refetches.
   - On failure: `400` or `409` Problem Details with the error codes. The frontend shows each code's Arabic or English
     message (from the generated catalog bundles) under its form field.
   - On an unexpected failure: `500` with `SYS-PLT-0001` and an `errorId`; the form shows the error code and the
     "reference number" with that id.

---

## Messaging between services (Kafka)

Example: a warehouse added in Inventory shows up in the Sales customer form.

```mermaid
sequenceDiagram
    autonumber
    actor U as User
    participant INV as Inventory.Api
    participant IDB as INVENTORY schema
    participant K as Kafka :9092<br/>inventory.warehouses.v1
    participant SAL as Sales.Api
    participant SDB as SALES schema

    U->>INV: POST /warehouses (via Web.Bff)
    INV->>IDB: one transaction: INSERT WAREHOUSES + INSERT OUTBOX_MESSAGES
    INV-->>U: 201 Created
    INV->>K: OutboxPublisher sends WarehouseCreated (key = warehouse id)
    INV->>IDB: mark outbox row processed
    K->>SAL: consumer group sales-service receives it
    SAL->>SDB: one transaction: upsert WAREHOUSES + INSERT INBOX_MESSAGES
    SAL->>K: store offset (committed)
    U->>SAL: GET /warehouses (customer form opens)
    SAL-->>U: drop-down now lists the new warehouse
```

| Topic | Producer | Events | Key | Consumer group |
|---|---|---|---|---|
| `inventory.warehouses.v1` (6 partitions) | `Inventory.Api` | `WarehouseCreated`, `WarehouseUpdated`, `WarehouseDeleted` | warehouse id | `sales-service` (`Sales.Api`) |
| `identity.users.v1` (12 partitions) | `Identity.Api` | `UserRegistered`, `UserUpdated`, `UserDeactivated`, `UserReactivated` | user id | `authz-service` (`AuthZ.Api`), `audit-service` (`Audit.Api`) |
| `authz.permission-manifests.v1` (3 partitions, **compacted**) | every service (`Platform.Authorization.Client`) | `PermissionsManifest` | service name | `authz-service` (`AuthZ.Api`) |
| `authz.effective-permissions.v1` (12 partitions, **compacted**) | `AuthZ.Api` | `EffectivePermissionsSnapshot` | user id | every service and `Web.Bff`, each reading it whole from the beginning (no committed group) |
| `identity.security-events.v1` (12 partitions) | `Identity.Api` | `SignInSucceeded`, `SignInFailed`, `UserLockedOut`, `PasswordChanged`, `SessionRevoked` | user id | `audit-service` (`Audit.Api`) |
| `audit.entries.v1` (12 partitions) | every audited service (`Platform.Audit.Client`, through its outbox) | `AuditEntryRecorded` | `{Service}/{EntityType}/{EntityId}` | `audit-service` (`Audit.Api`) |
| `notification.realtime.v1` (6 partitions) | Sales, Inventory (`Platform.Notification.Client`, through the outbox) | `RealtimeChange` | `{topic}/{entityId}` | `Notification.Api` |
| `notification.realtime-topics.v1` (3 partitions, **compacted**) | Sales, Inventory, Workflow | `RealtimeTopicManifest` | service name | `Notification.Api` |
| `workflow.cases.v1`, `workflow.tasks.v1`, `workflow.jobs.v1` (12 partitions each), `workflow.definitions.v1` (3 partitions) | `Workflow.Api` (through its outbox) | the events of [docs/plans/WORKFLOW-PLAN.md](docs/plans/WORKFLOW-PLAN.md) §6.2, described in `backend/Platform/Workflow/docs/api/asyncapi.json` | root case id (definitions: definition key) | the client systems (`WorkflowEventReader` of `Platform.Workflow.Client`); no service in this repository consumes them yet |
| `workflow.commands.v1` (12 partitions, kept 7 days) | the client systems, each through its own outbox (`IWorkflowCommands` of `Platform.Workflow.Client`); no service in this repository sends them yet | the commands of the plan's §6.3 | one key per case tree | `workflow-service` (`Workflow.Api`, `WorkflowCommandsConsumer`) |

Every topic has a `<topic>.dlq` twin for messages a consumer gave up on (of the Workflow topics only
`workflow.commands.v1` so far: the twin of an event topic comes with its first consumer). The partition counts are
fixed in `backend/deploy/kafka/kafka-topics.yaml` (Kubernetes) and `docker-compose.kafka.yml` (local); a topic that
needs more partitions gets a new versioned topic.

How it stays reliable:

- **Outbox (publisher side).** The use case writes the change and an `OUTBOX_MESSAGES` row in the same transaction.
  A background publisher sends the row to Kafka right after the commit (and retries every 10 s if Kafka is down).
  So an event is sent if and only if the change was saved, and Inventory keeps working while Kafka is down. With
  several pods, one publishes at a time (`OUTBOX_LOCK` row lock).
- **Inbox (consumer side).** Kafka delivers at least once. The consumer saves its changes and the message id in
  `INBOX_MESSAGES` in one transaction, and skips a message id it has already handled. A failing message is retried a
  few times, then copied to `<topic>.dlq` so it does not block its partition.
- **Compatible changes.** Within `.v1` an event only gains optional fields; a breaking change gets a `.v2` topic.
  Every event has a baseline sample, and contract tests check each consumer can read it
  ([docs/reference/EVENT-COMPATIBILITY.md](docs/reference/EVENT-COMPATIBILITY.md)).
- **Watched.** Grafana shows each outbox's backlog and each consumer group's lag; an alert fires when either keeps
  growing for 5 minutes.
- **Ordering.** The key is the warehouse id, so all events of one warehouse go to one partition and arrive in order.
  Events older than the copy (`LAST_EVENT_AT_UTC`) are ignored.
- **Catch-up.** If Sales is stopped, it reads what it missed when it starts again. Warehouses created before Kafka
  was set up are sent with `POST /api/inventory/warehouses/republish`.
- **Deletes.** A deleted warehouse is kept in Sales as inactive: it leaves the drop-down, and customers that already
  use it show it marked "deleted in Inventory".

Where the code is:

| Piece | Location |
|---|---|
| Shared Kafka mechanics | `backend/BuildingBlocks/BB.Messaging` (`Outbox/`, `Inbox/KafkaInboxConsumer.cs`, `KafkaProducer.cs`, `KafkaOptions.cs`) |
| Outbox port for use cases | `backend/BuildingBlocks/BB.Application/Messaging/IOutbox.cs` |
| Contract (topic + events) | `Inventory.Contracts/Topics.cs`, `Inventory.Contracts/IntegrationEvents/` |
| Publishing | `Inventory.Application/Features/Warehouses/Commands/*` (`outbox.Enqueue…` before `SaveChanges`) |
| Consuming | `Sales.Infrastructure/Messaging/Consumers/InventoryWarehouseEventsConsumer.cs` → `Sales.Application/IntegrationEventHandlers/Inventory/WarehouseEventsHandler.cs` |
| Sales' copy + API | `Sales.Domain/Warehouses`, `GET /api/sales/warehouses` |
| UI | `frontend/src/modules/sales/features/customers` (drop-down + "Default warehouse" column) |
| Settings | section `Kafka` in each service's `appsettings*.json`: `BootstrapServers`, `ClientId`, `ConsumerGroupId` |

To watch it: the Inventory log prints `Published WarehouseCreated … [partition p @ offset o]`, the Sales log prints
`Consumed …`, and **Kafka UI (http://localhost:8080)** shows the topic's messages and the `sales-service` group's lag.

---

## Getting started

> The complete guide (developer machine, Redis and Notification, troubleshooting, and what staging and production
> need) is [HOW-TO-RUN.md](HOW-TO-RUN.md). The steps below are the short version.

### Prerequisites

- .NET SDK 10.0.404 or later 10.0.x (`backend/global.json`)
- Node.js 22 LTS or newer, and npm
- Docker Desktop

### 1. Start Oracle and create the service users

```bash
docker run -d --name company-oracle -p 1521:1521 \
  -e ORACLE_PASSWORD=OracleDev123 \
  -e APP_USER=SALES -e APP_USER_PASSWORD=SalesDev123 \
  gvenzl/oracle-free:23-slim-faststart

# once the container is healthy:
docker exec company-oracle createAppUser INVENTORY InventoryDev123 FREEPDB1
docker exec company-oracle createAppUser IDENTITY IdentityDev123 FREEPDB1
docker exec company-oracle createAppUser AUTHZ AuthzDev123 FREEPDB1
docker exec company-oracle createAppUser AUDITLOG AuditDev123 FREEPDB1   # AUDIT is a reserved word in Oracle
docker exec company-oracle createAppUser WORKFLOW WorkflowDev123 FREEPDB1
```

> These passwords are throwaway local values. They match the `appsettings.Development.json` files.
> Never reuse them in a shared or production environment. Give real environments their own credentials through configuration or a secret store.

### 2. Start Kafka and Kafka UI

From the `backend/` folder:

```bash
docker compose -f docker-compose.kafka.yml up -d
docker compose -f docker-compose.redis.yml up -d     # Valkey (Redis) :6379 + RedisInsight :5540, needed for sign-in
```

This starts the broker on **localhost:9092**, creates every topic and its `.dlq` twin with the partition counts of
[Messaging between services](#messaging-between-services-kafka), and opens
**Kafka UI on http://localhost:8080**. `docker compose -f docker-compose.kafka.yml down` removes them, including
the topic's messages (see the republish note below).

### 2b. Start Elasticsearch and Kibana (technical logs)

From the `backend/` folder:

```bash
docker compose -f docker-compose.observability.yml up -d
```

Kibana: **http://localhost:5601** (`elastic` / `ElasticDev123`, local throwaway value), Discover → data view
**Company logs**. It needs about 3 GB more memory; the services keep working without it (they still log to their
console). Details, accounts and the `vm.max_map_count` fix: [backend/README.md](backend/README.md#technical-logs-elasticsearch--kibana).

### 2c. Start Prometheus and Grafana (metrics)

From the `backend/` folder:

```bash
docker compose -f docker-compose.metrics.yml up -d
```

Prometheus (**http://localhost:9090**) scrapes the services you run with `dotnet run` on their usual ports; a service
that is not running shows as a red target. Grafana (**http://localhost:3000**) opens read-only without signing in:
Dashboards → Company → **Company services**. Details: [docs/reference/METRICS.md](docs/reference/METRICS.md).

### 3. Build and run the backend

The commands below are run from the `backend/` folder. Run each one in its own terminal.

```bash
dotnet tool restore
dotnet build Company.sln

dotnet run --project Services/Sales/src/Sales.Api --launch-profile http          # :5087, applies migrations, starts the Kafka consumer
dotnet run --project Services/Inventory/src/Inventory.Api --launch-profile http  # :5071, applies migrations, starts the outbox publisher
dotnet run --project Platform/Identity/src/Identity.Api --launch-profile http    # :5061, applies migrations, seeds admin + web-bff client
dotnet run --project Platform/Authorization/src/AuthZ.Api                        # :5063, applies migrations, seeds the Platform Administrator role
dotnet run --project Platform/Audit/src/Audit.Api                                # :5097, applies migrations, consumes audit entries and Identity's events
dotnet run --project Platform/Workflow/src/Workflow.Api                          # :5067, applies migrations, workflow API + background rounds
dotnet run --project Platform/Notification/src/Notification.Api --launch-profile http  # :5065 realtime hub
dotnet run --project BFF/Web.Bff --launch-profile http                           # :5016 gateway + /bff/auth
```

Identity must be running to sign in; Sales, Inventory and Web.Bff read its signing keys from it
(`Authentication:Authority`) when the first token arrives.

Health checks: `http://localhost:5016/health`, `http://localhost:5087/health`, `http://localhost:5071/health`,
`http://localhost:5061/health`, `http://localhost:5063/health`, `http://localhost:5097/health`,
`http://localhost:5067/health`. Each of them except Identity also has `/health/ready`:
`200` once it has read every user's permissions from Kafka; before that its endpoints answer `403`.

First time only (or after `docker compose … down`): send the existing warehouses to Sales with
`POST http://localhost:5016/api/inventory/warehouses/republish` (Swagger → Inventory → "Republish every warehouse to Kafka").

### 4. Run the frontend

```bash
cd frontend
npm install
npm run dev        # http://localhost:5173
```

Open http://localhost:5173: you land on the login page. Sign in as `admin` (first password: see
[Sign-in](#sign-in-auth-plan-phases-1-and-2)), then:

- http://localhost:5173/sales/customers
- http://localhost:5173/inventory/warehouses
- http://localhost:5173/authz-admin/overview (**Administration**: users, sessions, roles, user roles, permissions; see
  [Admin console](#admin-console-auth-plan-phase-4))
- http://localhost:5173/audit/log (**Audit**: data changes, security events, history of a record; see
  [Audit trail](#audit-trail))
- http://localhost:8080 (Kafka UI)
- http://localhost:5601 (Kibana: technical logs)

Try the Kafka example: add a warehouse in **Inventory → Warehouses**, then open **Sales → Customers → New customer**:
the new warehouse is in the **Default warehouse** drop-down.

### Run everything on one machine

Everything above, started together. Containers first (from `backend/`), then the services, each in its own terminal,
Identity and Authorization first, then the frontend:

```bash
docker start company-oracle
docker compose -f docker-compose.kafka.yml up -d
docker compose -f docker-compose.redis.yml up -d
docker compose -f docker-compose.observability.yml up -d     # logs (optional, ~3 GB RAM)
docker compose -f docker-compose.metrics.yml up -d           # metrics (optional)

dotnet build Company.sln
dotnet run --no-build --project Platform/Identity/src/Identity.Api
dotnet run --no-build --project Platform/Authorization/src/AuthZ.Api
dotnet run --no-build --project Platform/Audit/src/Audit.Api
dotnet run --no-build --project Platform/Workflow/src/Workflow.Api
dotnet run --no-build --project Platform/Notification/src/Notification.Api
dotnet run --no-build --project Services/Sales/src/Sales.Api
dotnet run --no-build --project Services/Inventory/src/Inventory.Api
dotnet run --no-build --project BFF/Web.Bff

cd ../frontend && npm run dev
```

When it is up, every service answers `200` on `/health/ready` and Prometheus shows all eight targets **up**.

| What | Where |
|---|---|
| **The app** (sign in as `admin`) | http://localhost:5173 |
| Gateway, Swagger for every service | http://localhost:5016, http://localhost:5016/swagger |
| Identity · AuthZ · Audit · Notification · Workflow | :5061 · :5063 · :5097 · :5065 · :5067 |
| Sales · Inventory | :5087 · :5071 |
| Health and metrics of any service | `http://localhost:<port>/health`, `/health/ready`, `/metrics` |
| Grafana (dashboard **Company services**) | http://localhost:3000 |
| Prometheus (targets, alerts) | http://localhost:9090 |
| Kibana (logs, error id) | http://localhost:5601 |
| Kafka UI (topics, consumer groups) | http://localhost:8080 |
| RedisInsight | http://localhost:5540 |
| Oracle · Kafka · Redis | localhost:1521 (`FREEPDB1`) · localhost:9092 · localhost:6379 |

`/metrics` answers only direct requests: through the gateway (`/api/<service>/metrics`) it is never served.

The Vite dev server proxies `/api`, `/bff` and `/identity/` to `Web.Bff`, so the SPA, the sign-in endpoints and
Identity's sign-in pages share one origin. `VITE_API_MOCKING` is `false`; set it to `true` in `.env.development` only to
work on the UI without the backend (MSW then mocks the `/bff/auth` endpoints with a dev user).

### Sign-in (auth plan, phases 1 and 2)

![Authentication and authorization architecture](docs/architecture/auth-architecture.svg)

Diagram source: [`docs/architecture/auth-architecture.svg`](docs/architecture/auth-architecture.svg) (plain SVG).

`Identity.Api` (:5061) keeps the users and issues **our own tokens** with OpenID Connect (OpenIddict on Oracle).
`Web.Bff` is its confidential client and gives the SPA the sign-in contract `/bff/auth/*`.
Design and phases: [docs/plans/AUTH-PLAN.md](docs/plans/AUTH-PLAN.md).

```
SPA ──GET /bff/auth/login──► Web.Bff ──302──► /identity/connect/authorize (Identity, through the gateway)
    ◄──302 /login?returnUrl── Identity          (no sign-in yet)
SPA /login ──POST /identity/account/login──► Identity ──► back to authorize ──302 /auth/callback?code&state&iss
SPA /auth/callback ──POST /bff/auth/token──► Web.Bff ──code + PKCE verifier + client secret──► Identity /connect/token
    ◄── { accessToken, expiresIn } + HttpOnly refresh cookie
SPA ──/api/* with Bearer──► Web.Bff (checks the token) ──► Sales / Inventory (check it again)
```

- **Access token:** 15 minutes, in the SPA. **Refresh token:** in an HttpOnly, `SameSite=Strict` cookie on `/bff/auth`
  (never readable by script); `POST /bff/auth/refresh` rotates it. The SPA refreshes by itself shortly before the token
  expires and once on a `401`; Web.Bff lets only one refresh per session reach Identity (Identity treats a reused refresh
  token as theft and ends the session).
- **Sign-out** (`POST /bff/auth/logout`) revokes the refresh token; Identity ends the whole session.
- **Login page** (`/login`): lockout message, rate-limit message (`429`), forced password change on first sign-in.
  A signed-in user without permissions sees "no access yet" (see [Permissions](#permissions-auth-plan-phase-3)).
- **Rate limits** in Web.Bff, keyed by what the request carries and by client IP only when it carries nothing: password
  posts 10/min per account under a 300/min per-IP ceiling, starting a sign-in / code exchange 30/min per sign-in
  (600/min per IP before the sign-in cookie exists), refresh 30/min per session
  ([security-permissions.md §5](.factory/rules-details/code/security-permissions.md#5-the-gateway-webbff)).
- To see a refresh without waiting 15 minutes, start Identity with a short token life: environment variable
  `Identity__Tokens__AccessTokenLifetime=00:02:00`.

- **First administrator:** on the first start in Development, `admin` / `ChangeMe-Admin1` is created (local throwaway
  value from `appsettings.Development.json`). The first sign-in answers `PasswordChangeRequired`; set a new password with
  `POST /account/change-password`.
- **Sign-in flow:** `GET /connect/authorize` (client `web-bff`, code + PKCE S256) → login page
  (`Identity:LoginPageUrl`) → `POST /account/login` → back to `/connect/authorize` → code → `POST /connect/token`.
  Discovery: http://localhost:5061/.well-known/openid-configuration.
- **Token:** signed JWT, 15 minutes, `aud=company-api`, claims `sub`, `name`, `email`, `preferred_username`, `sid`,
  `amr`, `idp`. Refresh tokens are opaque and one-time (8 hours idle, 7 days per session at most).
- **Users admin API** (`/api/identity/users`: list, create, edit, disable/enable, reset password, unlock, sessions)
  needs a bearer access token and `Identity.Users.View` / `Identity.Users.Manage` / `Identity.Sessions.Manage`.
- Disabling a user, resetting their password, or ending a session makes their refresh token stop working at once.

### Permissions (auth plan, phase 3)

`AuthZ.Api` (:5063) decides what a user may do. Code checks **permissions** (`Module.Resource.Action`), never role
names, and the token carries none.

- Each service declares its permissions with Arabic and English names (`SalesPermissions.Declare`, ...) and publishes
  them at start to `authz.permission-manifests.v1`; AuthZ keeps the **catalog** (`GET /api/authz/catalog`). A
  permission a service stops declaring is marked deprecated, not deleted.
- Admins group permissions into **roles** and give roles to users (no permission is given to a user directly).
- AuthZ publishes each user's effective permissions to the compacted topic `authz.effective-permissions.v1`. Every
  service and `Web.Bff` keep them in memory (`Platform.Authorization.Client`), so a change applies within about a
  second, without a new sign-in. Unknown user, missing permission or a cache still loading → `403`.
- Every user-facing business and administration endpoint has `.RequirePermission(...)`; reads accept `View` or
  `Manage`. Other callers have their own policies: service-to-service gRPC, partners, sign-in, the gateway's own
  endpoints, the realtime hub, health probes, API documents and `/metrics`
  ([Code rule 6.1](.factory/rules-details/code/security-permissions.md#article-6-security-by-default)). Sales, Inventory, AuthZ,
  Audit, Workflow and Integration, and the Sales, Inventory and Integration workers, refuse to start when an endpoint
  carries none of these markers (`VerifyEveryEndpointRequiresAPermission`); Identity, Notification, Web.Bff and
  Integration.Gateway do not run that check.
- The seeded `admin` gets the read-only system role **Platform Administrator** (Identity and Authorization admin
  permissions). In Development it also gets the editable role "Sales and Inventory (local demo)", which lists the four
  Sales/Inventory permissions and the Workflow permissions (`AuthZ:Seed` in `appsettings.Development.json`).
- The SPA hides what the user may not do (`<Can>`, route and sidebar permissions); the API enforces.

Admin API (Swagger → Authorization): `/catalog`, `/roles` (CRUD, `/roles/{id}/users`), `/users` (search, a user's roles
and effective permissions with their source role), `POST /users/{id}/roles`, `DELETE /users/{id}/roles/{roleId}`,
`/overview` (counters for the admin home).

### Admin console (auth plan, phase 4)

The sidebar shows **Administration** (الإدارة) only to users holding an admin permission; each screen and action needs
its own permission, and the API enforces the same ones.

| Screen | URL | Permission |
|---|---|---|
| Overview | `/authz-admin/overview` | `Authorization.Catalog.View` |
| Users (create local user with a temporary password, edit, disable/enable, reset password, unlock) | `/identity-admin/users` | `Identity.Users.View` / `Manage` |
| Sessions (end one or all) | `/identity-admin/sessions` | `Identity.Sessions.Manage` |
| Roles (permissions grouped by service; system role read-only) | `/authz-admin/roles` | `Authorization.Roles.View` / `Manage` |
| User roles (assign / remove, users with no role) | `/authz-admin/user-roles` | `Authorization.UserRoles.Manage` |
| User permissions (read-only, with the source role) | `/authz-admin/user-permissions` | `Authorization.Roles.View` or `UserRoles.Manage` |
| Permission catalog | `/authz-admin/permissions-catalog` | `Authorization.Catalog.View` |

Try it: as `admin`, create a user in **Users**, create a role in **Roles** (for example `Sales.Customers.View` +
`Inventory.Warehouses.Manage`), assign it in **User roles**, and sign in as that user (they must change the temporary
password). Remove the role while they are signed in: their next action shows they lost access, within about a second.
The Overview lists services whose manifest has not arrived, compared with `AuthZ:Catalog:ExpectedServices`.

### Audit trail

`Audit.Api` (:5097, schema `AUDITLOG`) records **who changed what, when, and from which value to which value**, plus
Identity's security events. Design: [docs/plans/AUDIT-PLAN.md](docs/plans/AUDIT-PLAN.md).

- **Capture is automatic.** A service marks an entity in its EF Core configuration (`builder.IsAuditable(label: c => c.Name)`);
  `Platform.Audit.Client` builds one entry per changed entity on `SaveChanges` and puts it in the service's outbox, in
  the same transaction. A rolled-back change leaves no record; a committed one always reaches Audit
  (outbox → `audit.entries.v1` → inbox). Audited today: Customer, Warehouse, Role, user access (roles of a user), User.
  Credentials are `IsNotAudited()`.
- **Actor:** the signed-in user (name copied at that moment), or `System` for Kafka consumers and background jobs.
- **Correlation id** = the request's trace id, so "everything done in one request" is one search, and it matches the
  technical logs in Kibana.
- **Append-only:** no update or delete endpoint; only the retention job deletes (`Audit:Retention:Days`, 730 by default).

| Screen | URL | Permission |
|---|---|---|
| Audit log (filters, details with old / new values) | `/audit/log` | `Audit.Records.View` |
| Security events (sign-ins, failures with reason, lockouts, password changes, ended sessions) | `/audit/security-events` | `Audit.SecurityEvents.View` |
| History of one record (also the **History** action in Customers and Warehouses) | `/audit/history/:service/:entityType/:entityId` | `Audit.Records.View` |

The Platform Administrator role has both permissions. A user with only one of them never receives the other category.

### Technical logs and error reference

Technical logs go to **Elasticsearch** and are read in **Kibana** (no logs screen in our dashboard). Design:
[docs/plans/LOGGING-PLAN.md](docs/plans/LOGGING-PLAN.md); commands and runbook: [backend/README.md](backend/README.md#technical-logs-elasticsearch--kibana).

- Code logs with `ILogger<T>` only. `AddPlatformObservability("<service>")` + `UsePlatformObservability()` in each
  `Program.cs` write ECS JSON documents, one data stream per service (`logs-company.sales-development`, ...). Development
  sends them straight to Elasticsearch; production writes them to stdout and Filebeat ships them
  (`backend/observability/filebeat`).
- **One trace:** the browser starts a W3C `traceparent` on every call; the gateway, the service, the outbox, Kafka,
  the consumers and background jobs keep it. Kibana's **Request story** shows every line of one user action.
- **Error id:** an unexpected failure (`500`, a gateway `503` for a service that is down or too slow, consumer or job failure) gets a short id like
  `7K3Q-9XMA`, logged once with the exception and returned as `errorId`. The SPA shows it as "رقم المرجع" with a copy
  button, next to the error code; support pastes it into Kibana's **Error by id**. `4xx` answers are not errors and get
  no id.
- **Error codes:** every failed answer carries numbered codes (`BUS-SAL-0001`); the request line has `error.code`, and
  `company_http_server_failures_total{error_code}` counts failed answers by code. `.dlq` copies and job runs carry the
  code too. [docs/reference/ERROR-CATALOG.md](docs/reference/ERROR-CATALOG.md) says what each code means.
- **Browser errors** of signed-in users (render crashes, uncaught errors, failed chunk loads) are sent to
  `POST /bff/client-errors` and stored as `web-frontend` documents with a reference made in the browser.
- **Never logged:** bodies, tokens, cookies, passwords; the user is identified by `user.id` only.

---

## API documentation (Swagger)

Swagger UI is available in the Development environment only.

| URL | What |
|---|---|
| http://localhost:5016/swagger | All services on one page through the gateway. Pick one in "Select a definition". |
| http://localhost:5016/api/sales/swagger | Sales, through the gateway |
| http://localhost:5016/api/inventory/swagger | Inventory, through the gateway |
| http://localhost:5016/api/identity/swagger | Identity, through the gateway |
| http://localhost:5016/api/authz/swagger | Authorization, through the gateway |
| http://localhost:5016/api/audit/swagger | Audit, through the gateway |
| http://localhost:5016/api/workflow/swagger | Workflow, through the gateway |
| http://localhost:5087/swagger, http://localhost:5071/swagger, http://localhost:5061/swagger, http://localhost:5063/swagger, http://localhost:5097/swagger, http://localhost:5067/swagger | Each service directly |
| `<service>/openapi/v1.json` | Raw OpenAPI document (used by orval) |

"Try it out" on the gateway pages sends real requests through `Web.Bff`. The documents are public, but the API calls
need a bearer access token; without one they answer `401`.

---

## Tests and quality checks

Backend, from `backend/`:

```bash
dotnet build Company.sln     # warnings are errors
dotnet test Company.sln      # domain, application, integration and architecture tests
```

Frontend, from `frontend/`:

```bash
npm run typecheck
npm run lint                 # ESLint (incl. folder boundaries) + stylelint
npm test                     # Vitest
npm run build                # production build to dist/
```

---

## Adding new work

The binding rules and the full step-by-step recipes are in [`.factory/rules-details/code/`](.factory/rules-details/code/README.md) ([recipes](.factory/rules-details/code/README.md#recipes)). The short version:

- **New backend feature:** copy the Customers/Warehouses pattern. You need:
  - an aggregate and its errors in Domain
  - a command or query with its handler in Application
  - the EF configuration and repository in Infrastructure
  - the endpoints and request record in Api

  Then add a migration:
  ```bash
  dotnet ef migrations add <Name> \
    --project Services/<Svc>/src/<Svc>.Infrastructure \
    --startup-project Services/<Svc>/src/<Svc>.Api \
    --output-dir Persistence/Migrations
  ```
- **New integration event (Kafka):**
  - Publisher: add the topic to `<Svc>.Contracts/Topics.cs` and the event record to `<Svc>.Contracts/IntegrationEvents/`,
    call `outbox.Enqueue(...)` in the use case before `SaveChanges`, and register `AddKafkaMessaging` + `AddKafkaOutbox<TDbContext>`
    (apply `OutboxMessageConfiguration`, add `OutboxSaveChangesInterceptor` to the DbContext).
  - Consumer: derive from `KafkaInboxConsumer<TDbContext>` in `Infrastructure/Messaging/Consumers/`, put the logic in an
    `Application/IntegrationEventHandlers/` handler (no `SaveChanges` there), apply `InboxMessageConfiguration`, register
    with `AddKafkaConsumer<T>` and set `Kafka:ConsumerGroupId`.
  - Create the topic in `docker-compose.kafka.yml` and `backend/deploy/kafka/kafka-topics.yaml`, with its `.dlq` twin
    (auto-creation is off); `KafkaDeployRulesTests` checks both.
  - Add a baseline sample payload: `<Svc>.Contracts/Samples/<topic>/<EventType>.json`. Later changes follow
    [docs/reference/EVENT-COMPATIBILITY.md](docs/reference/EVENT-COMPATIBILITY.md) (optional fields only within a version).
- **New create endpoint:** add `.WithIdempotency()` to it (an architecture test requires it on `Create*` / `Assign*`
  posts), and send the key from the form with `useIdempotencyKeys()` in the frontend. Decide whether the stored answer
  must commit with the business write (`atomic: true`). The one exception is an endpoint that returns a one-time secret
  (today `CreatePartnerKey`): no filter, no key from the frontend, `Cache-Control: no-store` and an entry in
  `IdempotencyRulesTests.Exempt`, so the secret is never stored or replayed
  ([Code rule 7.3](.factory/rules-details/code/data-persistence.md#article-7-data-changes-are-safe-and-traceable)).
- **New metric:** create it on a `Meter` whose name starts with `Company.`; it is exported automatically. Add panels in
  `backend/deploy/observability/dashboards/make_dashboard.py` and regenerate the dashboard
  ([docs/reference/METRICS.md](docs/reference/METRICS.md)).
- **Expose a service through the gateway:**
  - Add a route and a cluster in `backend/BFF/Web.Bff/appsettings.json`. Copy the `sales` route, including its transforms.
  - Add its Swagger endpoint in `Web.Bff/Program.cs`.
  - In the service's `Program.cs`, call `AddServiceApiDocs` / `UseGatewayForwardedHeaders` / `MapServiceApiDocs`.
- **Regenerate a frontend client** after an API change, with Web.Bff and that service running, from `frontend/`:
  ```bash
  npm run generate:api -- --project sales
  ```
  The project names are the keys of `orval.config.ts`; for a new service, first add it there. `npm run generate:api`
  without `--project` regenerates every client and needs every enabled OpenAPI source running, including
  `Sales.Worker` for the `jobs` project: see
  [frontend.md §5](.factory/rules-details/code/frontend.md#5-calling-the-backend).
- **New frontend module or feature:**
  ```bash
  npm run generate:module -- <name>
  npm run generate:feature -- <module> <feature> page
  ```

---

## Project status

- **Working** (details in [Features](#features)):
  - Sales → Customers and Inventory → Warehouses, from React through the gateway, the services and Oracle.
  - Swagger for every service, one page through the gateway.
  - Kafka messaging Inventory → Sales (warehouse events) with outbox/inbox, visible in the customer form's drop-down.
  - Sign-in with our own Identity service: login page, code + PKCE through `Web.Bff`, silent refresh, sign-out; every
    API call needs a valid token (auth plan phases 1-2).
  - Authorization: permission catalog, roles, user roles; every endpoint requires a permission, changes apply within
    about a second (auth plan phase 3).
  - Admin console: users, sessions, roles, user roles, user permissions, permission catalog (auth plan phase 4).
  - Audit trail: data changes from every service and security events, audit screens, retention (audit plan A-D).
  - Technical logs in Elasticsearch + Kibana, error reference end to end, one trace across Kafka, browser errors
    (logging plan L0-L5).
  - Caching in Redis and realtime screen updates through Notification (caching and realtime plan C0-C6).
  - Production readiness, round 2 ([docs/reviews/readiness/ROUND2-FIXES.md](docs/reviews/readiness/ROUND2-FIXES.md)): Kafka TLS / SASL with ACLs per
    service, one outbox publisher at a time, Oracle pool and timeouts, readiness that checks Oracle and the permission
    cache, sign-in limits per user, optimistic concurrency, dead-letter topics, Helm chart, non-root images, CI.
  - Production readiness, round 3 ([docs/reviews/readiness/ROUND3-FIXES.md](docs/reviews/readiness/ROUND3-FIXES.md)): Kafka topics as code, seeders and
    background jobs safe with many pods, customer list on indexes with cursor paging, access token in memory,
    `Idempotency-Key` on creates, metrics with a dashboard and alerts, event compatibility rules with contract tests.
- **Not built yet:**
  - **Corporate SSO** (OIDC / SAML, users created on first sign-in): auth plan phase 6.
  - **Other services:** Payments is a scaffold; Files, MasterData and Scheduler are reserved folders.
  - **Workflow:** the engine, its API, Kafka commands and events are built, and the service ran on the development
    cluster; it is not ready for production use. Open: the defects of review round 1, voting, read rules per case, the
    outside scheduler that starts the rounds (it waits for the Scheduler service), and no business service uses it yet.
    State per point: [docs/status/WORKFLOW-STATUS.md](docs/status/WORKFLOW-STATUS.md).
  - Open items of each plan: [AUDIT-PLAN §14](docs/plans/AUDIT-PLAN.md#14-still-open), [LOGGING-PLAN §14](docs/plans/LOGGING-PLAN.md#14-still-open).
- **Not verified yet in a real cluster:** a fresh Strimzi install, several replicas of every service with pods killed
  under traffic, and the Helm chart rendered and installed. The local development Kafka is a single broker
  (replication factor 1); events are plain JSON without a schema registry.
- **Production infrastructure** (several nodes, Oracle HA, 3 Kafka brokers, Redis split by role with replicas, an
  ingress with 2+ replicas): see [HOW-TO-RUN.md §4](HOW-TO-RUN.md#4-production).

---

## More documentation

- [`.factory/rules-details/code/`](.factory/rules-details/code/README.md): **how this codebase applies the rules of `CLAUDE.md` and `.claude/rules/code-rules.md`** (architecture, errors, backend, frontend, data, security, messaging, observability, jobs, deployment, testing, recipes). Start with its [index](.factory/rules-details/code/README.md)
- [`HOW-TO-RUN.md`](HOW-TO-RUN.md): run it on a developer machine, and what staging and production need
- [`docs/plans/AUTH-PLAN.md`](docs/plans/AUTH-PLAN.md): sign-in and authorization design, phases, handover
- [`docs/plans/AUDIT-PLAN.md`](docs/plans/AUDIT-PLAN.md): audit trail design and as-built notes
- [`docs/plans/LOGGING-PLAN.md`](docs/plans/LOGGING-PLAN.md): technical logging design, error id, runbook
- [`docs/plans/ERROR-HANDLING-PLAN.md`](docs/plans/ERROR-HANDLING-PLAN.md): error codes, the catalog tool, HTTP status table, Problem Details shape, exception handling at every boundary; [`docs/reference/ERROR-CATALOG.md`](docs/reference/ERROR-CATALOG.md): every error code with its English and Arabic message
- [`docs/plans/CACHING-REALTIME-PLAN.md`](docs/plans/CACHING-REALTIME-PLAN.md): Redis, service caching, realtime (Notification + SignalR backplane), multi-pod state
- [`docs/plans/WORKFLOW-PLAN.md`](docs/plans/WORKFLOW-PLAN.md): workflow engine design pack and implementation plan
- [`docs/reference/METRICS.md`](docs/reference/METRICS.md): what is measured, the `/metrics` endpoint, dashboard, alerts, Kubernetes scraping
- [`docs/reference/EVENT-COMPATIBILITY.md`](docs/reference/EVENT-COMPATIBILITY.md): rules for changing Kafka events, contract tests
- [`docs/reviews/readiness/ROUND2-FIXES.md`](docs/reviews/readiness/ROUND2-FIXES.md), [`docs/reviews/readiness/ROUND3-FIXES.md`](docs/reviews/readiness/ROUND3-FIXES.md): production readiness fixes, what each changed and what is still unverified
- [`backend/deploy/kafka/README.md`](backend/deploy/kafka/README.md): Kafka users, ACLs and topics for Kubernetes (Strimzi)
- [`backend/README.md`](backend/README.md): backend rules, solution filters, how to run the reference examples, Kafka example details, Elasticsearch + Kibana, runbook "find an error by its reference"
- [`frontend/README.md`](frontend/README.md): frontend scripts, decisions, open items
- [`SCAFFOLD-REVIEW.md`](SCAFFOLD-REVIEW.md): full backend project tree and references
