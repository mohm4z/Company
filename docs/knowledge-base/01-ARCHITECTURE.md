# 01. Architecture

How the whole system is shaped, who owns what, and how the pieces talk. Read this before adding a service, a
dependency between services, or a new piece of infrastructure. The binding rules are in
[00-CONSTITUTION.md](00-CONSTITUTION.md) (Articles 2, 3, 10).

---

## 1. The system in one picture

```mermaid
flowchart LR
    B[Browser<br/>React SPA] -->|REST/JSON /api/*, /bff/*, /identity/*| BFF[Web.Bff<br/>YARP gateway + sign-in]
    B -->|WebSocket /hubs/notification<br/>Kubernetes: ingress, direct| NOTIF[Notification.Api<br/>SignalR, no schema]
    BFF -.->|/hubs, local development only| NOTIF
    BFF --> SALES[Sales.Api]
    BFF --> INV[Inventory.Api]
    BFF --> ID[Identity.Api]
    BFF --> AUTHZ[AuthZ.Api]
    BFF --> AUDIT[Audit.Api]
    BFF --> WF[Workflow.Api]
    BFF --> INTG[Integration.Api]
    BFF --> JOBS[Sales / Inventory / Integration workers<br/>job management API]
    SALES -. gRPC, service token .-> INTG
    INTG -->|HTTPS| EXT[Third parties]
    EXT -->|webhooks, queries + HMAC| IGW[Integration.Gateway<br/>own ingress host]
    IGW -. gRPC, service token .-> SALES
    subgraph Kafka
      K[(topics *.v1 + .dlq)]
    end
    SALES <--> K
    INV --> K
    ID --> K
    AUTHZ <--> K
    AUDIT <-- K
    NOTIF <-- K
    WF <--> K
    INTG <--> K
    SALES --- SDB[(SALES schema)]
    INV --- IDB[(INVENTORY schema)]
    ID --- IDDB[(IDENTITY schema)]
    AUTHZ --- ADB[(AUTHZ schema)]
    AUDIT --- AUDB[(AUDITLOG schema)]
    WF --- WDB[(WORKFLOW schema)]
    INTG --- INDB[(INTEGRATION schema)]
```

This picture shows routes, owners and schemas; the worker hosts and Kafka topics are in §3 and
[05](05-MESSAGING-AND-INTEGRATION.md). Bigger diagrams, each with its scope:

| Diagram | Scope |
|---|---|
| [`docs/architecture/architecture-full.svg`](../architecture/architecture-full.svg) | The whole platform: edge, gateway, services, Integration, Kafka topics, Oracle, Redis, observability. Workflow has no box: it appears as the `/api/workflow` route, the `WORKFLOW` schema and a producer of `audit.entries.v1` and the notification topics, and the footer says so; its own topics are in [WORKFLOW-STATUS.md](../status/WORKFLOW-STATUS.md) |
| [`docs/architecture/architecture.svg`](../architecture/architecture.svg) | **Historical, focused**: the first Kafka example (Inventory → `inventory.warehouses.v1` → Sales) as it was first built; other services are out of scope there |
| [`docs/architecture/auth-architecture.svg`](../architecture/auth-architecture.svg) | **Focused**: sign-in, tokens and permissions (phases 1–5 of [AUTH-PLAN.md](../plans/AUTH-PLAN.md)) |

## 2. Kinds of projects

| Folder | Kind | Rule |
|---|---|---|
| `backend/Services/<Svc>/` | **Business service** (Sales, Inventory, Payments) | Owns one bounded context and one schema. |
| `backend/Platform/<Svc>/` | **Platform service** (Identity, Authorization, Audit, Notification, Workflow, Integration; Files, MasterData, Scheduler reserved) | Serves every business service. Ships a `Platform.<Svc>.Client` package that business services reference. |
| `backend/BuildingBlocks/BB.*` | **Building block** (technical library) | No business rules, never references a service. |
| `backend/BFF/Web.Bff` | **Gateway** (YARP) | Routing, token check, sign-in endpoints, rate limits, browser errors. No business logic. |
| `backend/Tests/` | Solution-wide tests | Architecture, deploy, event-contract and building-block tests. |
| `backend/Tools/` | Development tools | `MockPartner` (a fake third party), `ErrorCatalog` (allocates error codes and generates their definitions, Constitution 5.4). Never referenced by product code. |
| `frontend/` | The React application | One SPA; one module per business area. |

### 2.1 Which template applies where

The Sales / Inventory template is the base for every service and has four parts. Each applies to the services below;
the differences are recorded decisions, not patterns to copy for a business feature.

| Part of the template | Applies to | Recorded differences (and their source) |
|---|---|---|
| Layers Domain / Application / Infrastructure / Api / Contracts (Constitution 4.1) | Business services; platform services that own data (Identity, Authorization, Audit, Workflow, Integration) | **Notification** has only `Notification.Api`, `Notification.Contracts`, `Platform.Notification.Client`: it keeps no data ([CACHING-REALTIME-PLAN.md](../plans/CACHING-REALTIME-PLAN.md) §6, `Notification.Api/Program.cs`). **Integration** keeps the five layers and adds `Integration.Gateway` (partner host), `Integration.Connectors.Abstractions` (connector SDK) and one `Integration.Connectors.<Vendor>` per third party (`backend/Platform/Integration/src/`, `IntegrationRulesTests`, [INTEGRATION-PLAN.md](../plans/INTEGRATION-PLAN.md) §4, §6; [02 §1](02-BACKEND.md#1-service-skeleton)) |
| One Oracle schema per service (Constitution 2.2) | Every service that keeps data | **Notification** has no schema and no `DbContext`; its shared state is in Redis. The ban on reading another service's schema applies to every service without exception |
| Transactional inbox for consumers (Constitution 3.5) | Every consumer whose handling changes the service's data | **Notification's** `RealtimeChangesConsumer` has no inbox table on purpose: it only forwards "changed" signals, and a duplicate only makes clients refetch twice (see the class comment) |
| A separate `<Svc>.Worker` host on `BB.Jobs` (08) | Business services with scheduled or on-demand work | **Audit**'s `AuditRetentionJob` and **Workflow**'s `WorkflowWorker` are `BackgroundService`s in the API host, made single-holder with `IJobLock` where needed (`Audit.Infrastructure/DependencyInjection.cs`, `Workflow.Infrastructure/DependencyInjection.cs`). Audit's is kept on purpose by [BACKGROUND-JOBS-PLAN.md](../plans/BACKGROUND-JOBS-PLAN.md) D18 (moving it is a possible later decision, §15 there). Workflow's rounds are designed in [WORKFLOW-PLAN.md](../plans/WORKFLOW-PLAN.md) §5.11; starting them from an outside scheduler is an open migration item ([WORKFLOW-STATUS.md](../status/WORKFLOW-STATUS.md) items 41–42), not a pattern. **Integration.Worker** consumes `integration.requests.v1` by design ([INTEGRATION-PLAN.md](../plans/INTEGRATION-PLAN.md)) |

So: new platform background processing of the same kind may follow Audit or Workflow; new business work always uses a
`<Svc>.Worker`. A new stateless service may follow Notification only if it truly keeps no data.

## 3. Services, ports and ownership

| Deployable | Dev port(s) | Gateway route | Schema | Owns |
|---|---|---|---|---|
| `Web.Bff` | 5016 | — | — | Routing, sign-in for the SPA, `/bff/*` |
| `Sales.Api` | 5087 (REST), 5086 (gRPC) | `/api/sales/*` | `SALES` | Customers; a copy of warehouses |
| `Sales.Worker` | 5088 | `/api/jobs/sales/*` | `SALES` | Sales background jobs |
| `Inventory.Api` | 5071 | `/api/inventory/*` | `INVENTORY` | Warehouses |
| `Inventory.Worker` | 5072 | `/api/jobs/inventory/*` | `INVENTORY` | Inventory background jobs |
| `Identity.Api` | 5061 | `/api/identity/*`, `/identity/connect/authorize`, `/identity/account/*` | `IDENTITY` | Users, sign-in, our OpenID Connect tokens, machine clients |
| `AuthZ.Api` | 5063 | `/api/authz/*` | `AUTHZ` | Permission catalog, roles, user roles, effective permissions |
| `Audit.Api` | 5097 | `/api/audit/*` | `AUDITLOG` | Data-change and security-event trail |
| `Notification.Api` | 5065 | `/hubs/*` | — | Realtime "changed" pushes (SignalR + Redis backplane) |
| `Workflow.Api` | 5067 | `/api/workflow/*` | `WORKFLOW` | Generic workflow engine ([status](../status/WORKFLOW-STATUS.md)) |
| `Integration.Api` | 5081 (REST), 5084 (gRPC) | `/api/integration/*` | `INTEGRATION` | Connections, secrets, bindings, calls log |
| `Integration.Worker` | 5082 | `/api/jobs/integration/*` | `INTEGRATION` | Async third-party requests, inbound pumps, purge jobs |
| `Integration.Gateway` | 5083 | (partners only, never Web.Bff) | `INTEGRATION` | Partner webhooks and queries |
| React (Vite) | 5173 | — | — | Screens |

Containers listen on **8080** (HTTP/1.1: REST, health, `/metrics`) and **8081** (HTTP/2: gRPC, only for services that
serve gRPC). The infrastructure ports (Oracle 1521, Kafka 9092, Redis 6379, Kibana 5601, Grafana 3000, Prometheus 9090,
Kafka UI 8080) are listed in the root [README](../../README.md#ports-at-a-glance-local-development).

A new deployable takes the next free dev port, adds it to `launchSettings.json`, to the table above and to the root
README in the same change.

## 4. The communication standard

| From → to | When | Transport | How |
|---|---|---|---|
| Browser → backend | Screens | REST/JSON through `Web.Bff` | orval-generated clients + React Query |
| Browser ← backend | "This changed, refetch it" | SignalR (`/hubs/notification`): ingress → Notification in Kubernetes, Vite → Web.Bff → Notification locally | `IRealtimeNotifier` → outbox → `notification.realtime.v1` → Notification |
| Service → service | Tell others something happened; ask for work that can finish later | **Kafka (default)** | `IOutbox.Enqueue` before `SaveChanges`; consumer `KafkaInboxConsumer<TDbContext>` |
| Service → service | The caller cannot continue without the answer now | gRPC | `AddPlatformGrpcClient<T>(...)`, `MapPlatformGrpcService<T>().RequireServiceCaller(scope)` |
| Service → third party | Anything | Integration only | `Platform.Integration.Client` (sync capability over gRPC, async over Kafka) |
| Third party → us | Webhooks, queries | `Integration.Gateway` only | REST + API key + HMAC signature |
| Kubernetes / Prometheus → service | Probes, metrics | HTTP on 8080 | `/health`, `/health/ready`, `/metrics` |

Decision rules:

1. Start from Kafka. Choose gRPC only when you can write down why the caller must wait.
2. A service that needs another service's data **keeps its own copy** fed by events (Sales' `WAREHOUSES`), instead of
   calling on every request.
3. A synchronous chain (A → B → C) needs a reviewed decision. Usually B should keep a copy of what it needs from C.
4. Services never share a database, a table, a cache key space or an in-memory object.

## 5. Cross-cutting platform capabilities

Every business service gets these by calling one registration method. Never rebuild them.

| Capability | Registration | Details |
|---|---|---|
| Logs, error id, request line, metrics | `builder.AddPlatformObservability("<svc>")`, `app.UsePlatformObservability()` | [07-OBSERVABILITY.md](07-OBSERVABILITY.md) |
| Token validation, `ICurrentUser` | `AddPlatformAuthentication(...)`, `app.UsePlatformAuthentication()` | [04-SECURITY-AND-PERMISSIONS.md](04-SECURITY-AND-PERMISSIONS.md) |
| Permissions | `AddPlatformAuthorization(configuration, XxxPermissionManifest.Declare)`, `.RequirePermission(...)`, `app.VerifyEveryEndpointRequiresAPermission()` | same |
| Audit trail | `AddPlatformAudit(configuration, serviceName)`, `IsAuditable(...)` in EF configuration | [03-DATA-AND-PERSISTENCE.md](03-DATA-AND-PERSISTENCE.md) |
| Kafka outbox / inbox | `AddKafkaMessaging`, `AddKafkaOutbox<TDbContext>`, `AddKafkaConsumer<T>` | [05-MESSAGING-AND-INTEGRATION.md](05-MESSAGING-AND-INTEGRATION.md) |
| Caching | `AddPlatformCaching(configuration, serviceName)` | [03-DATA-AND-PERSISTENCE.md](03-DATA-AND-PERSISTENCE.md) |
| Realtime | `AddPlatformRealtime(configuration, XxxRealtimeTopics.Service, XxxRealtimeTopics.Declare)` | [05-MESSAGING-AND-INTEGRATION.md](05-MESSAGING-AND-INTEGRATION.md) |
| Idempotent creates | `.WithIdempotency()`, `AddIdempotencyStore<TDbContext>` | [02-BACKEND.md](02-BACKEND.md) |
| gRPC server / client | `builder.AddPlatformGrpcServer()`, `AddPlatformGrpcClient<T>(...)` | [05-MESSAGING-AND-INTEGRATION.md](05-MESSAGING-AND-INTEGRATION.md) |
| Third parties | `AddPlatformIntegrationClient(configuration)` | same |
| Background jobs | a `<Svc>.Worker` host on `BB.Jobs` | [08-BACKGROUND-JOBS.md](08-BACKGROUND-JOBS.md) |
| API documents | `AddServiceApiDocs`, `UseGatewayForwardedHeaders`, `MapServiceApiDocs` | [02-BACKEND.md](02-BACKEND.md) |

## 6. Many pods, always

Every deployable runs with at least two pods in Kubernetes. Design every feature for that:

- No state that must be shared lives in memory. Shared state lives in Oracle or in `Redis:Coordination`.
- Work that only one pod may do at a time uses `IJobLock` (a `JOB_LOCK` row) or the outbox lock; queued work uses
  `FOR UPDATE SKIP LOCKED` leases (see Integration's pumps).
- Caches are invalidated through the FusionCache backplane, so every pod drops its copy.
- SignalR uses the Redis backplane; `Web.Bff` and Identity keep their shared state in `Redis:Coordination`
  (no sticky sessions).
- A pod that dies in the middle of work must leave nothing half-done: one transaction per use case, outbox for
  messages, resumable jobs.

Local proof with several pods: `backend/docker-compose.multipod.yml` (see `backend/README.md`).

## 7. Technology stack (fixed)

| Area | Technology | Do not add |
|---|---|---|
| Backend | .NET 10, C#, ASP.NET Core **minimal APIs** | MVC controllers, MediatR, AutoMapper |
| Persistence | EF Core 10 + Oracle | Dapper or raw ADO.NET in features, another database |
| Messaging | Kafka (Confluent.Kafka) through `BB.Messaging` | MassTransit, another broker |
| Sync calls | gRPC through `BB.Grpc` | Typed `HttpClient` between our services |
| Cache / coordination | Valkey (Redis protocol), FusionCache as `HybridCache` | `IMemoryCache` for shared data, another cache |
| Identity | OpenIddict in `Identity.Api`, JWT validation in `BB.Security` | Another identity provider in code |
| Jobs | Hangfire on Oracle, only through `BB.Jobs` | Quartz, hosted-service timers for business work |
| Logs / metrics | `ILogger<T>` (Serilog inside `BB.Observability` only), OpenTelemetry metrics | Serilog/Elastic packages in services |
| Frontend | React 19, TypeScript, Vite, TanStack Query, react-hook-form + Zod, SCSS Modules, i18next | Redux or any global store, CSS-in-JS, axios, another UI framework |
| Tests | xUnit; Vitest + Testing Library + MSW | Other test frameworks |
| Deployment | Docker, one Helm chart, Strimzi, GitHub Actions | Per-service charts, hand-made topics |

Adding anything to the right-hand column is a decision (Constitution Article 12).
