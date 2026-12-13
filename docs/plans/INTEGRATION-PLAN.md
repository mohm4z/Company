# Integration Service Plan

| | |
|---|---|
| Status | **Done** (2026-12-12). I0 (this plan) done, revised the same day: internal sync calls between services use **gRPC** with client-side load balancing (D22–D24, §5). **I1 done** (2026-12-11): service tokens and the gRPC transport, load balancing proven on compose (see Phase I1, As built). **I2 done** (2026-12-11): Integration skeleton, `INTEGRATION` schema, connector SDK and registry, encrypted secrets with key rotation, config cache, management API, MockPartner (see Phase I2, As built). **I3 done** (2026-12-12): the outbound sync path (`PartyVerification` over gRPC, the shared invoke pipeline, calls log API), `Platform.Integration.Client`, and Sales' tax-number verification with its React screens (see Phase I3, As built). **I4 done** (2026-12-12): the outbound async path (`EnqueueAsync` through the caller's outbox, `Integration.Worker` with leases, back-off, pause and order per key, results per caller, replay and cancel) and Sales' CRM upsert (see Phase I4, As built). **I5 done** (2026-12-12): inbound webhooks (Integration.Gateway with API key + HMAC, partners and keys, the worker's inbound pump, `integration.inbound.party-verification.v1`) and Sales revoking tax numbers, with the partner guide (see Phase I5, As built; the browser check waits for the user's sign-in). **I6 done** (2026-12-12): inbound queries (`GET /partners/v1/queries/{name}` on the Gateway, signed like webhooks, answered through Sales' internal gRPC `GetCustomerStatusByTaxNumber` with the Gateway's service token, 503 when Sales cannot answer in 5 s), spread over the Sales pods on compose (see Phase I6, As built). **I7 done** (2026-12-12): the rest of the management API (`GET /integration/overview`, `GET /integration/callers`, `actions` on every DTO the UI acts on), one strictly typed OpenAPI document that orval generates from, Web.Bff routes `integration` / `integration-openapi` / `integration-swagger` with an architecture test, and the Gateway's service token warmed at start (see Phase I7, As built; the signed-in browser check waits for the user's sign-in). **I8 done** (2026-12-12): the React Integrations module (overview, connection with settings from the JSON Schema / secrets / policies / bindings / activity, capabilities and callers, calls log, async requests, inbound, partners with one-time key secrets), `actions`-driven buttons, `If-Match` with a 412 reload prompt, an `Idempotency-Key` per action, 10 s polling, en/ar, the Sales CRM id column, 42 new tests (see Phase I8, As built; the four live browser scenarios wait for the user's sign-in). **I9 done** (2026-12-12): rebased on `main` with PR #9, purge jobs on `BB.Jobs` in Integration.Worker, backlog metrics, the Grafana Integration row and five alerts, the gRPC pod-loss fix (connect timeout), and the many-pod checks on compose (see Phase I9, As built; the Kubernetes run waits for the user to allow installing kind). **Status: Done** |
| Date | 2026-12-11 |
| Branch | `feature/integration-service` (from `main` @ `11043fd`) |
| Scope | A platform **Integration service** that owns every conversation with third parties: outbound **sync** calls (the caller waits for the answer), outbound **async** requests (the caller continues, the result comes back as an event), inbound **webhooks** and inbound **sync queries** from partners. Business services use it only through a client package (`Platform.Integration.Client`). Connections are managed (enable, disable, settings, secrets, test, logs, replay) from React through `Web.Bff` |
| Target | Kubernetes, **several pods** of every deployable |
| Related | [AUTH-PLAN.md](AUTH-PLAN.md) (client registry, `client_credentials` "later"), [PLATFORM-CHALLENGES.md](../reviews/readiness/PLATFORM-CHALLENGES.md) (service-to-service authentication "not built yet"), [LOGGING-PLAN.md](LOGGING-PLAN.md), [METRICS.md](../reference/METRICS.md), [EVENT-COMPATIBILITY.md](../reference/EVENT-COMPATIBILITY.md), [AUDIT-PLAN.md](AUDIT-PLAN.md), [CACHING-REALTIME-PLAN.md](CACHING-REALTIME-PLAN.md), [BACKGROUND-JOBS-PLAN.md](BACKGROUND-JOBS-PLAN.md) (PR #9, on `main` since I9) |

The plan in one paragraph: a new platform service, **Integration** (`backend/Platform/Integration`), holds one
**connector** per third party (an adapter written in code), and the configured **connection** of each connector in this
environment (enabled flag, settings, encrypted secrets, timeouts, retry and circuit-breaker policy). Business services
never call a third party and never hold its credentials. They speak to **capabilities**, vendor-neutral contracts such
as `party-verification.verify` or `crm.upsert-customer`, through `Platform.Integration.Client`. A **sync** call goes over
**gRPC** to `Integration.Api`, which runs the connector and returns a typed `IntegrationResult<T>`; the caller waits and
stops when the outcome is not `Success`. gRPC becomes the platform standard for every internal sync call between
services (new building block **`BB.Grpc`**), with **client-side round-robin load balancing** so that calls spread over
every pod of the target service instead of sticking to one pod per long-lived HTTP/2 connection. An **async** request is written to the caller's outbox in the same transaction
as its business change, and `Integration.Worker` executes it with retries, a dead-letter state and replay, and sends the
result back as an event. Partners call us through **`Integration.Gateway`**, a separate public host with per-partner
API keys and HMAC signatures: webhooks are stored, acknowledged at once and turned into internal Kafka events; sync
queries are answered by calling the owning service's internal gRPC API with a service token. React gets an **Integrations**
module (Administration) through `Web.Bff`.

---

## Contents

1. [Decisions](#1-decisions)
2. [Where we start from](#2-where-we-start-from)
3. [Vocabulary](#3-vocabulary)
4. [Architecture](#4-architecture)
5. [Service-to-service: authentication and gRPC transport](#5-service-to-service-authentication-and-grpc-transport)
6. [Connectors and capabilities](#6-connectors-and-capabilities)
7. [Outbound sync calls](#7-outbound-sync-calls)
8. [Outbound async requests](#8-outbound-async-requests)
9. [Inbound: webhooks and queries](#9-inbound-webhooks-and-queries)
10. [Storage, secrets and configuration](#10-storage-secrets-and-configuration)
11. [Management API](#11-management-api)
12. [Web.Bff](#12-webbff)
13. [Frontend: the Integrations module](#13-frontend-the-integrations-module)
14. [Security, permissions and audit](#14-security-permissions-and-audit)
15. [Many pods, failure behaviour and observability](#15-many-pods-failure-behaviour-and-observability)
16. [The reference example and the mock partner](#16-the-reference-example-and-the-mock-partner)
17. [Deployment and local run](#17-deployment-and-local-run)
18. [Phases and deliverables](#18-phases-and-deliverables)
19. [Still open](#19-still-open)
20. [Out of scope](#20-out-of-scope)

---

## 1. Decisions

| # | Decision | Why |
|---|---|---|
| D1 | **Integration is a platform service** in `backend/Platform/Integration` with its own Oracle schema **`INTEGRATION`**, like Audit or Authorization | It serves every business service; it owns no business data |
| D2 | **All third-party code runs inside Integration.** A business service references only `Platform.Integration.Client` and `Integration.Contracts`, never a connector, an SDK of a vendor, or a credential (user decision, "client model (b)") | One place for credentials, enable/disable, logs, retries, rate limits and upgrades of a vendor API |
| D3 | **Two outbound modes, chosen per operation:** **sync** (gRPC request/response, the caller awaits the result and stops when it is not `Success`) and **async** (outbox → Kafka → worker, the caller continues; the result returns as an event). Every capability operation declares its mode in the contract | Some business steps cannot continue without the third party's answer (user requirement); others must not block on it |
| D4 | **Capabilities are vendor-neutral by default** (`party-verification`, `crm`, `shipping`, `sms`). A capability is served by one **connection** at a time, chosen by a **binding** that operators change from the dashboard. A vendor-specific capability is allowed when no alternative vendor can exist | A vendor can be swapped without touching or redeploying the caller |
| D5 | **Connectors are code, compiled into the Integration hosts** (one project per vendor). The dashboard only enables, disables, configures and binds them. No dynamic plugin loading and **no low-code mapping engine** | Mapping and protocol logic is tested and reviewed like any code; avoids the largest scope trap of integration platforms |
| D6 | **No business decisions in connectors.** A connector translates (protocol, auth, mapping to and from the capability contract, vendor error codes → `Rejected` reasons). What to do with the answer is decided in the calling service | Keeps Integration from becoming a "god service" that must change with every domain rule |
| D7 | **Sync results are typed, never a bare exception:** `IntegrationResult<T>` with an outcome `Success`, `Rejected`, `Invalid`, `Disabled`, `NotConfigured`, `Unavailable`, `Timeout`, `Forbidden`, plus `CallId` and `ErrorId` | The caller tells the user "data refused" apart from "service unavailable, try later" and still stops in both |
| D8 | **Timeout budget is cascaded with gRPC deadlines.** The client sets the call's deadline from its per-capability timeout; Integration reads `ServerCallContext.Deadline` and uses `min(connection timeout, deadline − 250 ms)` for the vendor call; `ServerCallContext.CancellationToken` cancels the vendor call when the caller gives up. Chained calls (Gateway → Sales) propagate the deadline (`EnableCallContextPropagation`). The connection timeout is set per operation in the dashboard | Integration never keeps working after the caller gave up; one place sets the vendor timeout; no hand-made deadline header |
| D9 | **Sync retries are limited:** at most one fast retry, only for operations marked `Idempotent` (reads). Sync writes send an **idempotency key**; a `Timeout` on a write is reported as "outcome unknown" | Every retry adds to the user's wait; a lost answer on a write must never create the effect twice |
| D10 | **Service-to-service authentication is built first** (I1): Identity gets the OAuth `client_credentials` grant and one machine client per service; tokens carry the `client_id` and scopes (`integration.invoke`, `<service>.internal`), sent as `authorization: Bearer` gRPC metadata. Integration checks that the caller is allowed to use the capability | Nothing calls another service synchronously today (PLATFORM-CHALLENGES lists it as not built); Integration must know who is calling |
| D11 | **Async requests travel on `integration.requests.v1`**, written through the caller's outbox in the business transaction; results come back on a **per-service topic `integration.results.<service>.v1`** | Atomic with the business change; Kafka ACLs let each service read only its own results |
| D12 | **Inbound traffic has its own deployable, `Integration.Gateway`**, the only Integration host exposed outside the cluster (own ingress host, e.g. `partners.<domain>`). It does not go through `Web.Bff` (cookie sessions for the browser) | A separate security boundary: public exposure, rate limits and body limits apply to it alone |
| D13 | **Partner authentication v1: API key + HMAC-SHA256 signature** (`X-Partner-Key`, `X-Partner-Timestamp`, `X-Partner-Signature` over `timestamp + "." + body`, 5-minute window), optional IP allow-list per partner. OAuth `client_credentials` for partners and mTLS are later (§19) | Simple for partners to implement, protects against tampering and replay |
| D14 | **Webhooks are stored before they are processed:** the Gateway authenticates, validates size and signature, stores the raw message with the partner's event ID as idempotency key, and answers **202** at once. `Integration.Worker` maps it to an internal event (`integration.inbound.<capability>.v1`) through the outbox | Partners get a fast answer; a mapping failure is visible and replayable instead of lost |
| D15 | **Inbound sync queries** (a partner reads our data) are answered by the connector's inbound handler, which calls the owning service's **internal gRPC service** (`<service>.internal.v1`, service token, gRPC port only, never routed by the BFF). Partners never reach a business service directly | One public surface; partner contracts can stay stable while internal APIs change |
| D16 | **Secrets are encrypted at rest with AES-256-GCM** under master keys from a Kubernetes Secret (`Integration:Secrets:Keys`, key ID per entry for rotation). They are **write-only**: no API returns them. Vault/KMS is later | The Data Protection key ring in Redis (BB.Redis) is for cookies and tokens; losing it must never lose third-party credentials |
| D17 | **Configuration is per environment.** The platform is not multi-tenant; one connection per connector in v1 (a `ConnectionId` exists so several accounts of one vendor can be added later) | Matches the current platform; no tenant dimension to design for |
| D18 | **Existing services:** Payments is a scaffold and Notification is realtime only (SignalR); neither talks to a third party today. Future payment gateways, SMS and e-mail providers are **Integration connectors**; Payments and Notification keep their domain rules and call the capabilities through the client. Nothing moves in this plan | Same rule for every service; no migration work now |
| D19 | **Calls are logged by Integration** in `INT_CALLS` (one row per sync call or async attempt), with payloads **masked and capped** (16 KB) and logging level per connection (`None`, `Metadata`, `Masked`); retention 30 days | Operators see what was sent and answered without exposing personal data or secrets |
| D20 | **Reference example** (like Sales/Customers): a dev-only **mock partner** in the repository, and three Sales flows through it: sync tax-number verification when a customer is created or changed, async upsert of the customer to an external CRM, and an inbound "verification revoked" webhook plus an inbound customer-status query (§16) | Exercises every path end to end with no real vendor account |
| D21 | **`Integration.Worker`** hosts the Kafka consumer of async requests, the inbound pump and the outbox publisher. Recurring work (payload retention, polling connectors) uses **`BB.Jobs`** once PR #9 is on `main` | Isolates slow vendor I/O from the management and sync API; reuses the jobs platform rather than another scheduler |
| D22 | **gRPC is the transport for every internal sync call between services** (Sales → Integration, Gateway → Sales, and any future service → service call). **REST/JSON stays** for the browser (BFF, management APIs, orval), for partners (Gateway) and for health/readiness/metrics. **Kafka stays the default** between services: gRPC is used only when the caller cannot continue without the answer | Contract-first `.proto` with code generation and CI breaking-change checks, native deadlines and cancellation, one place (interceptors) for auth, logs, error ids and metrics. The speed gain is real but small next to a third party's latency; the contract and deadline gains are the main reasons. Sync chains lower availability, so they stay the exception |
| D23 | **Client-side load balancing is mandatory for every gRPC client** (`BB.Grpc`): the client resolves **every ready pod** of the target through a Kubernetes **headless Service** (`dns:///<service>-grpc.<namespace>.svc.cluster.local:8081`), keeps one sub-connection per pod and sends calls **round-robin** across them; the DNS resolver refreshes every 15 s and on any connection failure. A plain `http://<service>:8081` address for gRPC is refused at start (except Development with a single local instance) | HTTP/2 keeps one long-lived connection, and the normal Service (kube-proxy) balances **connections, not calls**: without this, every call of one caller pod would go to the same target pod forever, new pods after a scale-out would get no traffic, and one pod would be overloaded while the others idle (user requirement, 2026-12-11). A service mesh would also solve it but adds infrastructure we do not run (§19) |
| D24 | **gRPC runs on its own port** (container `8081`, cleartext HTTP/2 "h2c", `Http2` only) next to the existing HTTP/1.1 port `8080` (REST, health, metrics). The gRPC port has **no ingress** and is not routed by the BFF; a NetworkPolicy allows it only from the namespace's services | h2c needs an HTTP/2-only endpoint; keeps internal APIs physically separate from public ones. In-cluster traffic is cleartext, like all current in-cluster HTTP (BFF → services); mTLS is §19 |
| D25 | **Contracts are `.proto` files** in the owner's `Contracts` project (`Integration.Contracts/Protos/integration/v1/*.proto`, `Sales.Contracts/Protos/sales/internal/v1/*.proto`), one gRPC service **per capability** (not one generic `Invoke(bytes)`), generated with `Grpc.Tools`. The same proto messages are the payloads of async requests and inbound events on Kafka (protobuf JSON, so EVENT-COMPATIBILITY rules still apply). **Buf** lints the protos and checks breaking changes against `main` in CI | Strong typing end to end; a generic bytes call would throw away most of gRPC's value; one contract source for sync, async and events |

### The platform communication standard (D22)

Who talks to whom, and how. It applies to every service, not only Integration, and is copied to `backend/README.md` in I1.

| From → to | Need | Transport |
|---|---|---|
| Service → service | The caller **cannot continue without the answer now** | **gRPC** (`BB.Grpc`: service token, deadline, client-side round-robin over every pod) |
| Service → service | Tell others something happened, or ask for work that can finish later | **Kafka** events and requests through the outbox (`BB.Messaging`). **This is the default**; choose gRPC only when the line above is true |
| Browser → backend | Screens | **REST/JSON** through `Web.Bff` (YARP), orval clients |
| Service → third party | Any | Only through **Integration** (`Platform.Integration.Client`): a capability, sync (gRPC) or async (Kafka) |
| Third party → us | Webhooks and queries | Only through **`Integration.Gateway`** (REST/JSON + API key + HMAC); never directly to a business service |
| Kubernetes, Prometheus → service | Probes, metrics | HTTP/1.1 on port 8080 |

Avoid chains of sync calls (A → B → C): each link lowers availability and adds latency. A design that needs one is
reviewed; usually B should keep a Kafka-fed copy of what it needs from C (as Sales keeps its copy of warehouses).

---

## 2. Where we start from

- `main` @ `11043fd`: business services `Sales`, `Inventory`, `Payments` (scaffold); platform services `Identity`, `Authorization`, `Audit`, `Notification` (+ scaffolds `Files`, `MasterData`, `Scheduler`, `Workflow`).
- A platform service with a client package follows `Platform/Audit`: `Audit.{Api,Application,Contracts,Domain,Infrastructure}` + `Platform.Audit.Client`. Notification has `Notification.Contracts` + `Platform.Notification.Client`.
- **No service calls another service synchronously today** (no HTTP client, no gRPC); all cross-service traffic is Kafka. No project references `Grpc.*` yet.
- Every service listens on one HTTP/1.1 port (`8080` in containers); the shared Helm chart creates one normal ClusterIP Service per release.
- Identity (OpenIddict) allows only `authorization_code` and `refresh_token` (`IdentitySeeder`, `ConnectEndpoints`). AUTH-PLAN lists "machine clients with `client_credentials` later"; PLATFORM-CHALLENGES lists service-to-service authentication as "not built yet — decide early".
- `BB.Messaging`: Kafka producer, outbox (+ lock) and inbox with retention; `EVENT-COMPATIBILITY.md` rules for contracts.
- `BB.Caching` (HybridCache + Redis invalidation), `BB.Redis` (Data Protection key ring), `BB.Web` (idempotency, `Result` → HTTP), `BB.Observability` (logs, traces, error ids, metrics), `BB.Security`.
- Permissions: each API declares a manifest published on `authz.permission-manifests.v1` (key = service name); checks come from the snapshot cache (`Platform.Authorization.Client`). Audit through `Platform.Audit.Client` (outbox).
- `Web.Bff` (YARP): `/api/<service>/{**}` → cluster `<service>`; frontend modules under `frontend/src/modules/<name>`, orval clients through the BFF.
- Sales: Customers is the only real feature (`Name`, `Email`, `Phone`, `DefaultWarehouseId`); Orders and `IExchangeRateProvider` are stubs.
- Background jobs (`BB.Jobs`, `<Service>.Worker`) are on `feature/background-jobs` (PR #9), **not on `main`** (D21, §18).
- Local ports in use: 5016 BFF, 5061 Identity, 5063 AuthZ, 5065 Notification, 5071/5072 Inventory, 5087/5088 Sales, 5097 Audit, 5133 Payments. Integration takes **5081** (Api REST) and **5084** (Api gRPC), **5082** (Worker), **5083** (Gateway); Sales' internal gRPC port **5086**; the mock partner **5099**.

---

## 3. Vocabulary

| Term | Meaning | Example |
|---|---|---|
| **Capability** | A vendor-neutral contract, in `Integration.Contracts`: one `.proto` file and one gRPC service. Stable ID, lower case | `party-verification` → `integration.v1.PartyVerification` |
| **Operation** | One request/response of a capability, with its **mode** (`Sync` or `Async`) and whether it is `Idempotent`. ID `<capability>.<operation>`, never renamed | `party-verification.verify` (Sync, Idempotent), `crm.upsert-customer` (Async) |
| **Connector** | Code that implements one or more capabilities for one vendor. Stable ID | `mockpartner` |
| **Connection** | The configured instance of a connector in this environment: enabled, settings, secrets, per-operation timeouts and policies | `mockpartner` (default connection) |
| **Binding** | Which connection serves a capability now; set by operators | `party-verification → mockpartner` |
| **Caller** | A service allowed to use a capability (machine client ID) | `sales` |
| **Partner** | An external system that calls us through the Gateway, with its own keys, bound to a connector | `mockpartner` |
| **Inbound event** | A webhook type a partner may send, mapped by the connector to an internal event | `party-verification.revoked` |
| **Call** | One logged execution: a sync call, one async attempt, one inbound message or query | `INT_CALLS` row |

---

## 4. Architecture

```
                          Browser (React, module "integrations")
                               │ /api/integration/...
                               ▼
                           Web.Bff ── YARP ──────────────┐
                                                          ▼
 Sales.Api ── sync: gRPC :8081, round-robin ──────► Integration.Api (N pods)
   │   over EVERY ready pod (headless Service)          │  REST :8080  management API (users)
   │   (Platform.Integration.Client, service token)    │  gRPC :8081  capability services (services)
   │                                                   │  connectors ──► third party
   │ async: outbox → integration.requests.v1           │
   │                         │                         ▼
   │                         ▼                   INTEGRATION schema
   │                  Integration.Worker (N pods)  INT_CONNECTIONS, INT_SECRETS, INT_BINDINGS,
   │                    request consumer ──────►   INT_CALLS, INT_ASYNC_REQUESTS,
   │                    inbound pump               INT_PARTNERS, INT_PARTNER_KEYS,
   │                    outbox publisher           INT_INBOUND_MESSAGES, outbox/inbox
   │                         │  connectors ──► third party
   │ ◄── integration.results.sales.v1
   │ ◄── integration.inbound.party-verification.v1
   │
   │ ◄── gRPC sales.internal.v1 (service token) ── Integration.Gateway (public, N pods) ◄── Partner (REST)
                                                    API key + HMAC, rate limit,
                                                    stores webhooks, answers queries
```

Deployables: `integration-api`, `integration-worker`, `integration-gateway` (three Helm releases of the shared chart).
`integration-api` and `sales-api` also get a headless Service for their gRPC port (§5).

Projects (`backend/Platform/Integration/`):

```
src/
  Integration.Api/                      REST management endpoints + gRPC capability services, permissions manifest
  Integration.Worker/                   async request consumer, inbound pump, outbox publisher
  Integration.Gateway/                  partner-facing webhooks and queries
  Integration.Application/              use cases (connections, bindings, partners, calls, replay), invoke pipeline
  Integration.Domain/                   Connection, Binding, Partner, PartnerKey, Call, AsyncRequest, InboundMessage
  Integration.Infrastructure/           EF (IntegrationDbContext, schema INTEGRATION), secret protector, config cache,
                                        resilience pipelines, connector registry
  Integration.Contracts/                Protos/integration/v1/*.proto (capability services and messages, CallInfo),
                                        operation IDs, Kafka message envelopes; Grpc.Tools generates messages + stubs
  Integration.Connectors.Abstractions/  connector SDK (§6)
  Integration.Connectors.MockPartner/   the reference connector (§16)
  Platform.Integration.Client/          what a service references (§7, §8, §9): typed wrappers over the generated
                                        gRPC clients (through BB.Grpc), EnqueueAsync, result handlers
tests/
  Integration.Domain.Tests, Integration.Application.Tests, Integration.IntegrationTests (Oracle, Kafka, mock partner),
  Platform.Integration.Client.Tests, Integration.Connectors.MockPartner.Tests
deploy/
  Dockerfile, Dockerfile.worker, Dockerfile.gateway, helm/values.yaml, values.worker.yaml, values.gateway.yaml
backend/Tools/MockPartner/              dev-only fake third party (never deployed to Production)
```

Architecture tests (`Solution.ArchitectureTests`):
- Business services may reference only `Platform.Integration.Client` and `Integration.Contracts` from Integration.
- `Integration.Connectors.*` reference only `Integration.Connectors.Abstractions` and `Integration.Contracts` (no EF, no Kafka, no hosts).
- Only `Integration.Api`, `Integration.Worker` and `Integration.Gateway` reference connector projects.
- Only `BB.Grpc` creates `GrpcChannel`s; no project calls `GrpcChannel.ForAddress` or `AddGrpcClient` directly (so no client can skip the load balancing of §5).
- gRPC service implementations are mapped only on the gRPC port (`RequireHost("*:8081")`), never on the REST port.

---

## 5. Service-to-service: authentication and gRPC transport

Built in **I1**, before any Integration code, because every sync path depends on it. It is a platform feature: every
future internal sync call uses it, not only Integration.

### 5.1 Authentication (Identity + BB.Security)

**Identity**
- Enable the OpenIddict `client_credentials` grant on `/connect/token`.
- Machine clients in the client registry, one per calling deployable: `sales-api`, `sales-worker`, `inventory-api`, …, `integration-api`, `integration-worker`, `integration-gateway`. Secrets from Kubernetes Secrets (dev: `appsettings.Development.json`). Seeded per environment; rotation = two active secrets per client.
- Scopes: `integration.invoke` (call Integration's capability services), `<service>.internal` (call a service's internal gRPC services, e.g. `sales.internal`). A client gets only the scopes listed for it.
- Tokens: short lifetime (5 min), `sub` = `client_id`, claim `token_use = service`, audience = the target service.

**BB.Security**
- `IServiceTokenProvider`: gets and caches a token per (client, audience) and renews it before expiry (at 80 % of its lifetime); one in-flight token request per key, so a burst of calls never makes a burst of Identity calls.
- `RequireServiceCaller(scope)` authorization policy: accepts only service tokens (`token_use = service`) with the scope; user tokens are refused on every internal gRPC service. `VerifyEveryEndpointRequiresAPermission()` treats it as a permission, gRPC services included.

**Who may use which capability:** `Integration:Callers:<clientId>:Capabilities` (config, per environment), e.g. `sales-api: [party-verification, crm]`. A call outside the list returns `PERMISSION_DENIED` (client outcome `Forbidden`) and is logged. Shown read-only in the dashboard (§13).

### 5.2 BB.Grpc (new building block)

`backend/BuildingBlocks/BB.Grpc/` (+ `backend/Tests/BB.Grpc.Tests/`). References `Grpc.AspNetCore`, `Grpc.Net.ClientFactory`, `Grpc.AspNetCore.Server.Reflection` (Development only), `BB.Security`, `BB.Observability`.

**Server side: `builder.AddPlatformGrpcServer()` + `app.MapPlatformGrpcService<TService>()`**
- Kestrel gets a second endpoint, **`8081`, `HttpProtocols.Http2`** (h2c); the existing `8080` stays HTTP/1.1 for REST, health, readiness and metrics. Ports from config (`Grpc:Port`); local dev ports in §2.
- Interceptors, in order: **observability** (trace from the incoming metadata, `labels.grpc_service`, `labels.grpc_method`, duration), **exception → status** (unexpected exception → `INTERNAL` with an `error-id` trailer, one error log; never a stack trace to the caller), **validation** (`INVALID_ARGUMENT` with field errors in the `grpc-status-details-bin` trailer).
- Authentication through the normal ASP.NET Core pipeline; every service is `[Authorize(Policy = RequireServiceCaller(...))]`.
- Limits: max receive message 4 MB, max send 4 MB, `MaxConcurrentStreams` 100 per connection (Kestrel default kept).
- **Graceful shutdown:** on SIGTERM the pod first waits `Grpc:Shutdown:DrainDelay` (10 s, a `preStop` sleep in Helm) while it is already removed from the headless Service, so clients stop picking it; Kestrel then sends HTTP/2 `GOAWAY`, finishes running calls (up to 30 s) and closes. Clients move the sub-connection's calls to the other pods (§5.3).
- Reflection and the gRPC health service (`grpc.health.v1`) on the gRPC port in Development only, for `grpcurl`.

**Client side: `services.AddPlatformGrpcClient<TClient>(target, audience, scope)`**

The method every service uses; it is the only way to create a gRPC client (architecture test, §4). It configures:

| Setting | Value | Why |
|---|---|---|
| Address | `dns:///<target>-grpc.<namespace>.svc.cluster.local:8081` from `Grpc:Clients:<target>:Address` | The **headless** Service name returns the IP of **every ready pod**, not one virtual IP |
| Load balancing | `ServiceConfig.LoadBalancingConfigs = [ bb_round_robin ]`: `SkipRefusingRoundRobinBalancer`, Grpc.Net.Client's round-robin over the ready sub-connections that skips a pod whose new connection just failed (refused, or none within the connect timeout) until its sub-connection has connected again | One sub-connection per pod; calls go A, B, C, A, B, C… (D23). Grpc.Net.Client keeps a stopping pod Ready while its old connection drains (it does not see the GOAWAY), so the built-in round-robin kept sending it every third call and retry |
| Resolver | `DnsResolverFactory(refreshInterval: 15 s)`; it also re-resolves at once when a sub-connection fails | New pods after a scale-out get calls within ~15 s; dead pods leave the rotation at the first failure |
| Credentials | `ChannelCredentials.Insecure` (h2c in the cluster) + `UnsafeUseInsecureChannelCallCredentials = true` + call credentials from `IServiceTokenProvider` | Bearer token on every call (D10); cleartext in the cluster as today (§19 mTLS) |
| HTTP handler | `SocketsHttpHandler` with `EnableMultipleHttp2Connections = true`, `KeepAlivePingDelay` 60 s, `KeepAlivePingTimeout` 30 s, `PooledConnectionIdleTimeout` infinite, `ConnectTimeout` (`Grpc:Clients:<target>:ConnectTimeout`, 1 s); `ConnectTimeoutHandler` around it: a call waits at most that long for a connection, then fails as `UNAVAILABLE` | More than 100 concurrent calls to one pod open a second connection instead of queueing; dead connections are detected by pings. SocketsHttpHandler makes one connect attempt at a time per pod and a failed attempt fails one waiting call, so without the bound the k-th call waiting for a pod that refuses waited k connect timeouts |
| Deadline | Required: a call without a deadline is refused by an interceptor; default per client `Grpc:Clients:<target>:Timeout` | Every sync call is bounded (D8) |
| Retries | gRPC retry policy for `UNAVAILABLE` only, 3 attempts (`MaxAttempts`, the first included), back-off 100–500 ms, **only for methods marked idempotent** in the proto (`option idempotency_level = NO_SIDE_EFFECTS` / `IDEMPOTENT`) | A call that failed because a pod was going away is retried on **another** pod (round-robin picks the next one) |
| Circuit breaker | Per target (Polly, in a client interceptor): opens after 50 % failures of ≥ 20 calls in 30 s, 15 s break | A dead target fails fast instead of making every user wait for the deadline |
| Context propagation | `EnableCallContextPropagation()` when the call is made inside a gRPC server call | Deadline and cancellation flow along chains (Gateway → Sales) |
| Observability | Trace context in metadata; client metrics `grpc_client_calls_total{target,method,status}`, `grpc_client_call_duration_seconds` | Same traces from caller to Integration to vendor |

Development with one local instance: `Grpc:Clients:<target>:Address = http://localhost:<port>` is allowed only when `ASPNETCORE_ENVIRONMENT = Development`; any other environment refuses to start unless the address starts with `dns:///` (D23). In **docker compose** the service name with replicas resolves to every container, so compose uses `dns:///integration-api:8081` and exercises the same balancing.

### 5.3 How the spreading over pods is guaranteed (D23)

The problem: HTTP/2 keeps one long-lived connection, and the normal Kubernetes Service (kube-proxy) balances **connections**, not calls. A Sales pod would open one connection to one Integration pod and send it every call for days; Integration pods added later would get nothing.

The rules that prevent it:

1. **Headless Service per gRPC server.** The shared chart gets `grpc.enabled`, `grpc.port` (8081); when enabled it adds the container port and a second Service `<release>-grpc` with `clusterIP: None` and `publishNotReadyAddresses: false`, so DNS returns only **ready** pods.
2. **Round-robin per call on the client** (§5.2 table), with a sub-connection to every pod.
3. **Re-resolution** every 15 s and on failure, so scale-out, scale-in and rolling restarts change the pod list without restarting the callers.
4. **Draining** on shutdown (`preStop` 10 s + `GOAWAY`), and idempotent retries on `UNAVAILABLE` to another pod, so a rolling restart does not fail calls. A caller that still lists the pod when it stops (its DNS refresh is 15 s) skips it after the first refused connection, and no call waits more than the connect timeout for a connection to it (§5.2 table).
5. **No shortcut:** only `BB.Grpc` builds channels (architecture test); a non-`dns:///` address fails start outside Development.
6. **Proof in tests and metrics** (I1 exit and I9): every gRPC server exports `grpc_server_calls_total{service,method,status}` labelled with the **pod**; Grafana shows calls per pod; an alert fires when one pod of a target receives more than 2× the average of its peers for 15 min.

What I1 must demonstrate (compose with 3 replicas of the target and 2 of the caller, then Kubernetes in I9):
- 3,000 calls from two caller instances → each target pod receives between 25 % and 42 % of them.
- Scale the target from 2 to 3 → the new pod receives calls within 20 s, without restarting the callers.
- Stop one target pod during a load of idempotent calls → no failed calls (retried on the other pods); its share moves to the others.
- Rolling restart of the target under load → no failed idempotent calls; non-idempotent calls fail only as `UNAVAILABLE` before they were sent (never twice).

### 5.4 Contracts and tooling

- `.proto` files live in the server's `Contracts` project (D25), package `<owner>.<area>.v<N>` (`integration.v1`, `sales.internal.v1`), C# namespace option set, `Grpc.Tools` generates messages and both stubs (`GrpcServices="Both"`) in the Contracts assembly.
- Compatibility: never reuse or renumber a field, `reserved` for removed fields and names, new fields optional, a breaking change is a new package version (`v2`) served side by side until callers move.
- CI: `buf lint` and `buf breaking --against '.git#branch=main'` on every pull request (Buf CLI in the CI image); a failure blocks the merge.
- Local tools: `grpcurl` against the Development reflection endpoint; HOW-TO-RUN gets examples.

---

## 6. Connectors and capabilities

### Capability contract (in `Integration.Contracts`, D25)

```proto
// Integration.Contracts/Protos/integration/v1/common.proto
syntax = "proto3";
package integration.v1;
option csharp_namespace = "Integration.Contracts.V1";

enum Outcome {
  OUTCOME_UNSPECIFIED = 0; OUTCOME_SUCCESS = 1; OUTCOME_REJECTED = 2; OUTCOME_INVALID = 3;
  OUTCOME_DISABLED = 4; OUTCOME_NOT_CONFIGURED = 5; OUTCOME_UNAVAILABLE = 6; OUTCOME_TIMEOUT = 7;
}
message Rejection { string code = 1; string message = 2; }
message CallInfo {               // in every reply
  Outcome outcome = 1;
  string call_id = 2;            // INT_CALLS row
  string error_id = 3;           // set on any failure
  Rejection rejection = 4;       // set when REJECTED
  bool outcome_unknown = 5;      // TIMEOUT on a non-idempotent operation
  optional bytes error_status = 6; // set on any failure: google.rpc.Status with the outcome's ITG ErrorInfo (ERROR-HANDLING-PLAN.md E5)
}

// Integration.Contracts/Protos/integration/v1/party_verification.proto
service PartyVerification {
  rpc Verify (VerifyPartyRequest) returns (VerifyPartyReply) {
    option idempotency_level = NO_SIDE_EFFECTS;   // read: may be retried (§5.2)
  }
}
message VerifyPartyRequest { string tax_number = 1; optional string country_code = 2; }
message VerifyPartyResult  { bool is_valid = 1; optional string legal_name = 2; optional string status = 3; }
message VerifyPartyReply   { CallInfo info = 1; VerifyPartyResult result = 2; }   // result set only on SUCCESS

// inbound event of the capability, published on integration.inbound.party-verification.v1 (protobuf JSON)
message PartyVerificationRevoked { string tax_number = 1; string reason = 2; google.protobuf.Timestamp occurred_at = 3; }

// Integration.Contracts/Protos/integration/v1/crm.proto: async operation, messages only (no rpc),
// carried on integration.requests.v1 / integration.results.<service>.v1
message UpsertCustomerRequest { string external_ref = 1; string name = 2; string email = 3; optional string tax_number = 4; }
message UpsertCustomerResult  { string crm_customer_id = 1; }
```

Operation IDs and modes are constants next to the generated code (`IntegrationOperations.PartyVerificationVerify =
"party-verification.verify"`, `Sync`, idempotent; `IntegrationOperations.CrmUpsertCustomer = "crm.upsert-customer"`,
`Async`). Compatibility follows §5.4 (protos) and EVENT-COMPATIBILITY.md (Kafka); a breaking change is a new package
`integration.v2` served next to `v1` until every caller moved.

### Connector SDK (`Integration.Connectors.Abstractions`)

| Type | Purpose |
|---|---|
| `ConnectorDescriptor` | ID, names en/ar, vendor, version, capabilities and operations implemented, **settings type** (a record; its JSON Schema is generated with `JsonSchemaExporter` for the dashboard form), **secret names** (`ApiKey`, `ClientSecret`, …), inbound events and queries it accepts |
| `ISyncHandler<TRequest, TResponse>` | `Task<ConnectorResult<TResponse>> HandleAsync(TRequest, ConnectorContext, CancellationToken)` |
| `IAsyncHandler<TRequest, TResult>` | Same signature; run by the worker with retries |
| `IInboundEventHandler` | Validates and maps a partner webhook body to an internal event (`InboundMapResult`) |
| `IInboundQueryHandler` | Answers a partner query; gets the owning service's generated internal gRPC client (e.g. `SalesInternal.SalesInternalClient`, registered through `AddPlatformGrpcClient`, so it is load-balanced like every other gRPC client) |
| `IConnectionTester` | "Test connection" from the dashboard (cheap, read-only vendor call) |
| `ConnectorContext` | Settings (typed), `ISecretReader`, a named `HttpClient` already wrapped with the connection's resilience pipeline and logging handler, `CallId`, idempotency key, deadline |
| `ConnectorResult<T>` | `Success(T)`, `Rejected(code, message)`, `Invalid(message)`, `TransientFailure(reason)`, `PermanentFailure(reason)`; the pipeline maps exceptions, HTTP 5xx and timeouts to the transient kinds |

Registration in each Integration host: `services.AddConnector<MockPartnerConnector>()`. At start the registry checks that every bound capability has a connector and that operation IDs are unique.

Rules for connector code: HTTP only through `ConnectorContext.Http` (logging, masking, resilience, metrics come with it); no static state; no database; secrets only through `ISecretReader`; vendor error codes mapped to `Rejected` with a stable `code` the caller can switch on.

---

## 7. Outbound sync calls

### From the caller's point of view

```csharp
// Sales.Application, CreateCustomerCommandHandler
var verification = await integration.PartyVerification.VerifyAsync(
    new VerifyPartyRequest { TaxNumber = command.TaxNumber, CountryCode = "SA" }, ct);

if (!verification.IsSuccess)
{
    return verification.Outcome == IntegrationOutcome.Rejected
        ? CustomerErrors.TaxNumberRejected(verification.Rejection!.Code)   // → 422
        : CustomerErrors.TaxNumberVerificationUnavailable(verification);  // → 503 with error id
}
// continue: save the customer with verification.Value.LegalName
```

`Platform.Integration.Client` registers the generated gRPC clients through `AddPlatformGrpcClient` (§5.2, so the
load balancing, token, deadline, retries and circuit breaker come with it) and wraps each capability in a small typed
facade (`IIntegrationClient.PartyVerification.VerifyAsync(request, ct, InvokeOptions? options = null)`) that returns
`IntegrationResult<TResult>`. The facade turns both the reply's `CallInfo` and gRPC transport errors into one result, so
callers never catch `RpcException`. `InvokeOptions` carries an idempotency key (required for non-idempotent operations;
the facade refuses the call without one) and an optional shorter timeout. `IntegrationResult.ToProblem()` (in
`Platform.Integration.Client`) maps the outcome to the platform's RFC 9457 answer for callers that just pass it on
(422 `INT-PLT-0002` with the vendor's code as `vendorCode`, 503 `INT-PLT-0001`, 500 `SYS-PLT-0001`;
[ERROR-HANDLING-PLAN.md](ERROR-HANDLING-PLAN.md) §8, phase E4). Inside Integration each failed outcome is one `ITG`
code (`CallOutcomeErrors`).

| Outcome | Comes from | Meaning | Suggested HTTP from the caller |
|---|---|---|---|
| `Success` | `CallInfo` | The vendor answered and the connector mapped it | — |
| `Rejected` | `CallInfo` | The vendor refused for a business reason; `code` + message | 422 |
| `Invalid` | `CallInfo` or status `INVALID_ARGUMENT` | Our request failed the contract's validation | 400 / 500 (a bug in the caller) |
| `Disabled` | `CallInfo` | The connection or the binding is disabled in the dashboard | 503 |
| `NotConfigured` | `CallInfo` | No binding for the capability in this environment | 503 |
| `Unavailable` | `CallInfo` (circuit open, vendor down) or status `UNAVAILABLE` / `INTERNAL` / client circuit open (Integration unreachable) | Nobody could answer | 503 |
| `Timeout` | `CallInfo` (vendor too slow) or status `DEADLINE_EXCEEDED` | No answer within the deadline. For a non-idempotent operation the vendor may have applied it (`OutcomeUnknown = true`) | 503 (no 504: ERROR-HANDLING-PLAN.md §5) |
| `Forbidden` | status `PERMISSION_DENIED` / `UNAUTHENTICATED` | The caller is not allowed to use the capability | 500 (configuration error) |

Rule: **business outcomes travel in the reply with status `OK`; gRPC status codes are only for transport and platform
failures.** A caller can therefore tell "the vendor refused" from "the network failed", and the client's retry policy
never retries a business answer.

Every result carries `CallId` (the `INT_CALLS` row shown in the dashboard) and, on any failure, an `ErrorId`
(LOGGING-PLAN; from `CallInfo` or the `error-id` trailer), so the user's error message and the operator's call log meet.
Since ERROR-HANDLING-PLAN.md E5 every failure also carries its `ITG` code (`CallOutcomeErrors.Of`): in
`CallInfo.error_status` (a `google.rpc.Status` with one `ErrorInfo`, written and read by `BB.Grpc`), or in the
`ErrorInfo` of a `PERMISSION_DENIED`. The client exposes it as `IntegrationResult.Error`, and `ToProblem()` passes a
Rejected / Disabled / NotConfigured / Unavailable / Timeout code on (422 / 503).

### Inside Integration (gRPC service `integration.v1.<Capability>` on port 8081)

Each capability service is a thin generated-base implementation that hands the request to one shared **invoke pipeline**:

1. Service token with scope `integration.invoke` (`RequireServiceCaller`); caller allowed for the capability (§5.1) → else `PERMISSION_DENIED`.
2. Read binding + connection from the config cache (§10). Missing → `NotConfigured`; disabled → `Disabled` (no vendor call, still logged).
3. Validate the request → `Invalid`.
4. Budget = `min(connection timeout for the operation, ServerCallContext.Deadline − 250 ms)`; if ≤ 0 → `Timeout` without calling. The vendor call uses a token linked to `ServerCallContext.CancellationToken`, so it stops when the caller gives up (D8).
5. Run the handler in the connection's **sync pipeline**: timeout → circuit breaker → (one retry, idempotent operations only, only when the budget allows) → concurrency limit → rate limit.
6. Write the `INT_CALLS` row (metadata always; masked payloads per the logging level), metrics, one log line; an error id on failure.
7. Reply with status `OK` and `CallInfo` for every outcome Integration decided (including `Rejected`, `Disabled`, `Timeout`); a non-OK status only when Integration itself fails.

**Idempotency of sync writes:** the client sends the `idempotency-key` metadata; Integration stores (caller, operation,
key) → reply for 24 h (the `BB.Web` idempotency store, used from the gRPC pipeline) and passes the key to the connector
so it can forward it to the vendor when the vendor supports it. A repeated key returns the stored reply without a second
vendor call. Because of this, a non-idempotent call that the client retried after `UNAVAILABLE` on another pod still
reaches the vendor at most once.

**Client side defaults** (`Grpc:Clients:integration` in the caller): address `dns:///integration-api-grpc...:8081`,
`Timeout` 10 s, per-capability overrides in `Integration:Client:Timeouts:<capability>`; the retry and circuit-breaker
rules of §5.2 (only transport failures are retried; the vendor-level retry is Integration's).

Latency note: the call goes to an already open HTTP/2 connection of the next pod in the rotation (no handshake) with a
cached token, so the extra hop costs about a millisecond; the vendor's own latency dominates.

---

## 8. Outbound async requests

### Caller

```csharp
await integration.EnqueueAsync(IntegrationOperations.CrmUpsertCustomer,
    new UpsertCustomerRequest { ExternalRef = customer.Id.ToString(), Name = customer.Name, ... },
    new EnqueueOptions { CorrelationId = customer.Id.ToString(), OrderingKey = customer.Id.ToString() }, ct);
await unitOfWork.SaveChangesAsync(ct);   // the request leaves with the business change, or not at all
```

`EnqueueAsync` writes an `IntegrationRequest` message to the caller's **outbox** (same transaction). The message: request ID (GUID, idempotency key end to end), operation ID, caller, correlation ID, ordering key, payload, created at, trace context.

Result handling in the caller: `services.AddIntegrationResultHandler<UpsertCustomerResultHandler>()` subscribes to `integration.results.<service>.v1` (inbox-deduplicated). The handler receives `IntegrationAsyncResult<T>` (`Succeeded`, `Rejected`, `Failed` after the last attempt, `Cancelled` by an operator) with the correlation ID.

### Integration.Worker

1. Consume `integration.requests.v1` (key = ordering key, so requests for one entity stay ordered); inbox dedupe by request ID.
2. Insert `INT_ASYNC_REQUESTS` (state `Pending`), then execute through the connection's **async pipeline**: timeout → circuit breaker → rate limit. No in-process retry loop.
3. On a transient failure: state `WaitingRetry`, `NEXT_ATTEMPT_AT_UTC` with exponential back-off + jitter (default 30 s, ×2, max 1 h, `MaxAttempts` 8, per operation in the dashboard). A retry pump (in the worker, row lock `FOR UPDATE SKIP LOCKED`) picks due rows. The Kafka offset is committed once the row is stored, so retries never block the partition.
4. Rejected or permanent failure, or the last attempt failed → state `Failed` (the dead-letter state): visible in the dashboard with **Replay** (new attempt, same request ID) and **Cancel**.
5. Disabled connection or binding → state `Paused` (not attempted, not counted as an attempt); **resumes by itself** when the connection is enabled again. This is the difference to sync, where `Disabled` returns at once.
6. Every final state publishes the result on `integration.results.<caller>.v1` through the Integration outbox. Every attempt is an `INT_CALLS` row.

Ordering: the retry pump keeps per-ordering-key order (a later request for the same key waits while an earlier one is `WaitingRetry`), configurable per operation (`Ordered: true` by default for upserts).

---

## 9. Inbound: webhooks and queries

### Partners and keys

- `INT_PARTNERS`: partner ID, name, connector ID, enabled, allowed inbound events and queries, IP allow-list (optional), rate limit.
- `INT_PARTNER_KEYS`: key ID (public, sent in `X-Partner-Key`), the **HMAC secret encrypted** (D16; it must be decryptable to verify signatures, so it is not hashed), created/expires/revoked. Two active keys per partner for rotation. The secret is shown **once** at creation in the dashboard.

### Webhook (`POST /partners/v1/events/{eventType}` on the Gateway)

1. Body limit (256 KB), partner rate limit, IP allow-list.
2. Find the key, check partner enabled and event allowed, verify `HMAC-SHA256(secret, timestamp + "." + rawBody)` in constant time, timestamp within ±5 min → else **401** with no detail.
3. Required header `X-Partner-Event-Id`: insert `INT_INBOUND_MESSAGES` (partner, event type, event ID unique per partner, raw body ≤ 256 KB, received at, state `Received`, trace ID). A duplicate event ID → **200** with the original receipt (idempotent for partners that resend).
4. Answer **202** `{ receiptId }`. No connector code runs in the request.
5. `Integration.Worker` inbound pump: the connector's `IInboundEventHandler` validates and maps → internal event on `integration.inbound.<capability>.v1` through the outbox → state `Processed`. A mapping failure → `Failed` with error id, **Replay** in the dashboard.
6. A business service subscribes like any Kafka consumer (`PartyVerificationRevoked` from `Integration.Contracts`).

### Query (`GET /partners/v1/queries/{queryName}?...` on the Gateway)

Same authentication (signature over `timestamp + "." + method + path + query`). The connector's `IInboundQueryHandler` calls the owning service's internal endpoint with the Gateway's service token (scope `<service>.internal`), maps the answer to the partner contract and returns it. Timeout 5 s; a failing service → 503 to the partner. Logged as an `INT_CALLS` row (direction `InboundQuery`).

Internal services in business services: gRPC package `<service>.internal.v1` (`Sales.Contracts/Protos/sales/internal/v1/*.proto`) on the gRPC port only, `RequireServiceCaller("<service>.internal")`, never in the BFF routes, never in the public OpenAPI. The Gateway reaches them through `AddPlatformGrpcClient` (load-balanced over every Sales pod, deadline propagated).

---

## 10. Storage, secrets and configuration

Oracle user/schema **`INTEGRATION`** (dev password in `appsettings.Development.json`; HOW-TO-RUN gets the `CREATE USER` line). EF migrations run by `Integration.Api --migrate` (Helm pre-install/pre-upgrade Job), like every service.

| Table | Content |
|---|---|
| `INT_CONNECTIONS` | `CONNECTION_ID` (PK), `CONNECTOR_ID`, name, `ENABLED`, `SETTINGS_JSON` (validated against the connector's settings type), `LOG_LEVEL`, `VERSION` (optimistic concurrency), changed by/at |
| `INT_CONNECTION_POLICIES` | per (connection, operation): timeout, retry/back-off and max attempts (async), circuit-breaker thresholds, concurrency limit, rate limit, ordered |
| `INT_SECRETS` | (connection ID, name) → `CIPHER_TEXT`, `NONCE`, `KEY_ID`, updated by/at. Never selected by any read API |
| `INT_BINDINGS` | `CAPABILITY_ID` (PK) → `CONNECTION_ID`, `ENABLED`, changed by/at |
| `INT_PARTNERS`, `INT_PARTNER_KEYS` | §9 |
| `INT_CALLS` | `CALL_ID`, direction (`Sync`, `AsyncAttempt`, `InboundEvent`, `InboundQuery`), operation/event, connection, caller or partner, outcome, HTTP status of the vendor, duration, attempt, request ID / correlation ID, `ERROR_ID`, `TRACE_ID`, masked request/response (≤ 16 KB each), at. Indexes `(CONNECTION_ID, AT_UTC)`, `(OUTCOME, AT_UTC)`, `(CORRELATION_ID)` |
| `INT_ASYNC_REQUESTS` | §8 states, attempts, next attempt at, last error id |
| `INT_INBOUND_MESSAGES` | §9 |
| `OUTBOX_MESSAGES`, `INBOX_MESSAGES`, `OUTBOX_LOCK`, idempotency records | building blocks, as every service |

**Secrets (D16):** `ISecretProtector` (AES-256-GCM). Keys from `Integration:Secrets:Keys` (`[{ id, key (base64, 32 bytes), active }]`, a Kubernetes Secret). Encrypt with the active key; decrypt with the row's key ID. Key rotation = add a new active key + an admin action "re-encrypt all secrets". The app refuses to start when a row's key ID is unknown. Secrets are read only inside `ConnectorContext` and never logged (the logging handler masks `Authorization`, `X-Api-Key` and every configured secret value).

**Config cache:** connections, policies, bindings and partners are read through `BB.Caching` (HybridCache, L1 per pod + Redis), invalidated on every change through the Redis invalidation channel, fallback TTL 30 s. Enabling or disabling a connection takes effect on every pod within about a second (bounded by 30 s if Redis is down). Decrypted secrets are cached in memory only (L1, 5 min), never in Redis.

**Code defaults vs dashboard:** a connector ships default settings and policies; an environment can pre-seed connections from `Integration:Seed` (dev and test); after that the database is the source of truth and the dashboard edits it.

**Retention:** `INT_CALLS` 30 days, `INT_INBOUND_MESSAGES` and final `INT_ASYNC_REQUESTS` 90 days; purged by `integration.calls.purge` and `integration.history.purge` jobs (`BB.Jobs`, D21). Until PR #9 is on `main`, a `BackgroundService` with `IJobLock` does the purge (replaced in I9).

---

## 11. Management API

`Integration.Api`, all routes under `/integration` (the BFF forwards `/api/integration/...` → `/integration/...`). RFC 7807 errors, `Idempotency-Key` required on every POST, optimistic concurrency (`If-Match` = `VERSION`) on every change, every change audited.

| Route | Permission | Behaviour |
|---|---|---|
| `GET /integration/overview` | View | Per connection: enabled, health (last test, circuit state per pod aggregated from metrics/last calls), calls and failures in 24 h, async `WaitingRetry`/`Failed` counts, inbound `Failed` count |
| `GET /integration/connectors` | View | Catalog from code: ID, names, capabilities/operations (mode), settings JSON Schema, secret names, inbound events and queries |
| `GET /integration/connections` / `{id}` | View | Settings, policies, which secrets are **set** (names + updated at, never values), bindings that point to it, `actions` the caller may take |
| `PUT /integration/connections/{id}/settings` | Manage | Validated against the schema |
| `PUT /integration/connections/{id}/policies/{operationId}` | Manage | Timeout, retries, circuit breaker, limits; validated ranges |
| `PUT /integration/connections/{id}/secrets/{name}` | ManageSecrets | Write-only; 204 |
| `POST /integration/connections/{id}/enable` / `disable` | Manage | 204 |
| `POST /integration/connections/{id}/test` | Manage | Runs `IConnectionTester`; returns outcome, duration, call ID |
| `GET /integration/bindings` · `PUT /integration/bindings/{capabilityId}` | View · Manage | Bind a capability to a connection whose connector implements it; enable/disable the binding |
| `GET /integration/callers` | View | Read-only: which machine clients may use which capabilities (§5) |
| `GET /integration/calls` / `{callId}` | View · **ViewPayloads** for the masked bodies | Paging and filters (connection, operation, direction, outcome, caller/partner, correlation ID, time range) |
| `GET /integration/async-requests` / `{id}` | View | Filters by state, operation, caller, correlation ID; attempts are the call rows |
| `POST /integration/async-requests/{id}/replay` · `/cancel` | Replay | `Failed` (replay) or `Pending`/`WaitingRetry`/`Paused` (cancel); 409 otherwise |
| `GET /integration/inbound` / `{id}` · `POST .../{id}/replay` | View · Replay | Inbound messages; replay re-runs the mapping (same event ID) |
| `GET /integration/partners` / `{id}` · `PUT` · `enable` / `disable` | View · Manage | Partner settings, allowed events/queries, IP allow-list, rate limit |
| `POST /integration/partners/{id}/keys` · `DELETE .../keys/{keyId}` | ManageSecrets | Create (secret returned **once**) and revoke; max two active |

Not in v1: creating connections for a second account of the same connector (D17), bulk replay, editing the callers list from the UI (§19).

---

## 12. Web.Bff

| Route | Match | Cluster | Transform |
|---|---|---|---|
| `integration` | `/api/integration/{**catch-all}` | `integration` | `PathRemovePrefix /api` |
| `integration-openapi` | `/api/integration/openapi/{**catch-all}` | `integration` | `PathRemovePrefix /api/integration` |
| `integration-swagger` (Development) | `/api/integration/swagger/{**catch-all}` | `integration` | `PathRemovePrefix /api/integration` |

Cluster `integration` → `http://integration-api:8080/` (dev `http://localhost:5081/`). The BFF **must not** route to any service's gRPC port (8081) or to gRPC paths; an architecture test checks the BFF route table and clusters for it. "Integration" is added to the gateway Swagger UI.

---

## 13. Frontend: the Integrations module

`frontend/src/modules/integrations` (`npm run generate:module`), Administration group, after Background jobs. Orval client `integration` from the BFF OpenAPI.

| Screen | Route | Content |
|---|---|---|
| Overview | `/integrations` | A card per connection: name, vendor, enabled switch, health, calls/failures 24 h, async queue and failed counts, inbound failures. Badge **Disabled** / **Circuit open** / **Not bound** |
| Connection | `/integrations/connections/:id` | Tabs: **Settings** (form from the JSON Schema), **Secrets** (set/replace, shows "set on …", never a value), **Policies** (per operation), **Bindings**, **Activity** (calls of this connection). Buttons Enable/Disable, **Test connection** |
| Capabilities | `/integrations/capabilities` | Capability → bound connection (change binding), operations and their mode, allowed callers (read-only) |
| Activity | `/integrations/activity` | Calls log with filters; details with outcome, duration, error id (copyable), trace id, masked request/response (only with `ViewPayloads`) |
| Async requests | `/integrations/requests` | States, attempts timeline, **Replay** / **Cancel** |
| Inbound | `/integrations/inbound` | Partner messages, state, **Replay** |
| Partners | `/integrations/partners/:id` | Settings, allowed events/queries, keys (create → secret shown once in a copy dialog, revoke) |

- Polling (React Query, 10 s on overview and lists while visible); details poll while a request is not final.
- Buttons from the DTOs' `actions`; the server still enforces permissions.
- `Idempotency-Key` per user action; `If-Match` from the loaded version; a 412 shows "changed by someone else, reload".
- English and Arabic (RTL) like the other modules.

---

## 14. Security, permissions and audit

| Permission | en / ar | Grants |
|---|---|---|
| `Integration.View` | View integrations / عرض التكاملات | Overview, connections, bindings, calls metadata, requests, inbound, partners |
| `Integration.ViewPayloads` | View integration payloads / عرض محتوى رسائل التكامل | Masked request/response bodies |
| `Integration.Manage` | Manage integrations / إدارة التكاملات | Settings, policies, enable/disable, test, bindings, partners |
| `Integration.ManageSecrets` | Manage integration secrets / إدارة أسرار التكامل | Set secrets, create/revoke partner keys |
| `Integration.Replay` | Replay integration messages / إعادة تشغيل رسائل التكامل | Replay and cancel async requests and inbound messages |

- Declared by `Integration.Api` (single manifest publisher, as in the jobs plan D13); Worker and Gateway only enforce.
- Every management change is audited (`Platform.Audit.Client`, same outbox transaction): actor, connection/partner/binding, action, before/after **without secret values** (secret changes audited as "secret `ApiKey` replaced").
- `Integration.Api` and `Integration.Worker` have no ingress, and no gRPC port of any service has an ingress (D24). `Integration.Gateway` is the only public host: TLS at the ingress, body limits, rate limits, no Swagger in Production, generic 401/403 bodies, no stack traces.
- Masking: configured header names and JSON paths per connector (`ConnectorDescriptor.SensitiveFields`) plus every secret value; national IDs and tax numbers are masked to the last 4 characters in logs and `INT_CALLS`.
- Outbound calls only to hosts allowed by the connector's settings schema (`BaseUrl` must match `ConnectorDescriptor.AllowedHosts` in Production), so a settings change cannot turn a connector into an SSRF tool.

---

## 15. Many pods, failure behaviour and observability

| Topic | Rule |
|---|---|
| Replicas | 2+ per deployable. Api and Gateway are stateless; the worker shares work through the Kafka consumer group and row locks (`SKIP LOCKED`) for retries and the inbound pump |
| gRPC spreading | Every gRPC caller balances **per call** over every ready pod of the target (client-side round-robin through the headless Service, §5.3). Scale-out is picked up within ~15 s without restarting callers; a terminating pod drains first. Checked by the per-pod call metric and its alert |
| Circuit breaker | Per pod, per (connection, operation). The overview aggregates states from metrics. A shared (Redis) breaker is §19 |
| Rate limits | Outbound: per pod, configured as the vendor's limit ÷ replicas (documented); inbound: per partner on the Gateway, per pod. A distributed limiter is §19 |
| Config change | Redis invalidation → every pod within ~1 s; 30 s TTL fallback |
| One Integration.Api pod down | Its sub-connection fails, the client re-resolves and keeps sending to the other pods; idempotent calls in flight are retried on another pod |
| Integration.Api down | Sync callers get `Unavailable` fast (client circuit breaker); async requests wait in the callers' outboxes/Kafka; nothing is lost |
| Worker killed mid-attempt | The row is still `Pending`/`WaitingRetry` with a lease; another pod retries after the lease (2 min). Connectors must accept the request ID as idempotency key (at-least-once to the vendor) |
| Gateway down | Partners retry (documented in the partner guide); nothing stored is lost |
| Oracle down | Readiness fails on all three hosts; sync calls return `Unavailable` |
| Logs | Every call: `labels.integration_connection`, `labels.integration_operation`, `labels.integration_call_id`, outcome, duration; one error log with an error id per failure; trace propagated caller → Integration → vendor |
| Metrics | `integration_calls_total{connection,operation,direction,outcome}`, `integration_call_duration_seconds{connection,operation}`, `integration_circuit_state{connection,operation}`, `integration_async_pending{operation,state}`, `integration_inbound_total{partner,event,outcome}`, `integration_inbound_failed_current`, and from `BB.Grpc` `grpc_server_calls_total{service,method,status,pod}`, `grpc_client_calls_total{target,method,status}`; Grafana row (incl. calls per pod) + alerts in METRICS.md ("failure rate > 20 % for 10 min", "circuit open > 5 min", "async Failed > 0", "inbound Failed > 0", "one pod of a gRPC target > 2× its peers' average for 15 min") |

---

## 16. The reference example and the mock partner

### Mock partner (`backend/Tools/MockPartner`, port 5099, Development and CI only)

A small ASP.NET Core app that plays an external vendor:
- `POST /registry/verify` — tax-number verification; `X-Api-Key` required. Test numbers decide the answer: ending `000` → invalid, `503` → 503, `999` → sleeps 30 s (timeout), otherwise valid with a fake legal name. A `/admin/mode` endpoint switches it to "all 503" or "slow" for resilience tests.
- `PUT /crm/customers/{externalRef}` — accepts an upsert, returns a CRM ID; failure modes the same way.
- `POST /admin/send-webhook` — sends a signed `party-verification.revoked` webhook to the Gateway with a configured key (to test inbound).
- `GET /admin/query-customer?taxNumber=` — calls the Gateway query endpoint, signed, and shows the answer.

### Connector `mockpartner`

Implements `party-verification.verify` (sync), `crm.upsert-customer` (async), inbound event `party-verification.revoked`, inbound query `customer-status`. Settings: `BaseUrl`; secrets: `ApiKey`.

### Sales flows

1. **Sync (the user's case):** `Customer` gets an optional **`TaxNumber`** with `TaxNumberStatus` (`Unverified`, `Verified`, `Revoked`), `VerifiedLegalName`, `TaxNumberVerifiedAtUtc`. When `CreateCustomer` or `UpdateCustomer` sets or changes the tax number, the handler calls `party-verification.verify` and **waits**. `Success` + valid → saved as `Verified`; `Success` + invalid or `Rejected` → 422, nothing saved; any other outcome → 503 "verification is unavailable, try again later" with the error id, nothing saved. `Sales:Customers:TaxNumberVerification` = `Required` (default) or `Off` (environments without the integration). React shows the field and the status chip.
2. **Async:** after a customer with a verified tax number is created or changed, the handler enqueues `crm.upsert-customer` in the same transaction. The result handler stores `CrmCustomerId` (or logs the failure; the operator replays it from the dashboard).
3. **Inbound webhook:** `party-verification.revoked` → `integration.inbound.party-verification.v1` → Sales marks every customer with that tax number `Revoked` (+ realtime notification + audit).
4. **Inbound query:** partner `GET /partners/v1/queries/customer-status?taxNumber=` → Gateway → gRPC `sales.internal.v1.SalesInternal/GetCustomerStatusByTaxNumber` on Sales (scope `sales.internal`, load-balanced over Sales pods) → `{ exists, status }` (no other customer data leaves).

---

## 17. Deployment and local run

- **Images:** `Platform/Integration/deploy/Dockerfile` (Api), `Dockerfile.worker`, `Dockerfile.gateway`; same base and non-root user as the others.
- **Helm:** three releases of `deploy/helm/platform-service`: `integration-api` (`migrations.enabled: true`, no ingress, `grpc.enabled: true` → port 8081 + headless Service `integration-api-grpc`), `integration-worker` (no ingress), `integration-gateway` (**ingress** on its own host, TLS, body size and rate-limit annotations). Secrets: connection string, Kafka, Redis, `Integration:Secrets:Keys`, machine-client secret. `sales-api` gets `grpc.enabled: true` too (headless `sales-api-grpc`). The shared chart gains `grpc.enabled` / `grpc.port`, the headless Service, the `preStop` drain sleep and a NetworkPolicy for the gRPC port (§5.3).
- **Compose:** callers use `dns:///<service>:8081` so Docker's DNS returns every replica and the same round-robin is exercised.
- **Kafka:** topics `integration.requests.v1`, `integration.results.<service>.v1`, `integration.inbound.<capability>.v1` (+ `.dlq`) in `deploy/kafka`; the ACL table in `deploy/kafka/README.md` gets the producers and consumers (each service reads only its own results topic).
- **Compose:** `docker-compose.multipod.yml` gets the three deployables ×2 and the mock partner.
- **Local:** Api 5081 (REST) + 5084 (gRPC), Worker 5082, Gateway 5083, Sales gRPC 5086, MockPartner 5099; `grpcurl` examples; `Integration.slnf`; BFF dev cluster; HOW-TO-RUN.md, README and the architecture diagram updated.
- **CI:** new projects in `Company.sln`; `buf lint` + `buf breaking` against `main` (§5.4); integration tests run against the mock partner in-process (`WebApplicationFactory`).

---

## 18. Phases and deliverables

Each phase ends with build + tests green, an "As built" section under the phase in this document, and a commit on `feature/integration-service`. One phase per session, in order; verify, then start the next.

**Dependency on PR #9:** I1–I8 do not need `BB.Jobs`. Before **I9**, PR #9 (background jobs) must be merged to `main` and this branch rebased; I9 then moves the purge to `BB.Jobs`.

### Phase I0: This plan
Plan written and committed on `feature/integration-service`.

### Phase I1: Service-to-service: authentication and gRPC transport (§5)
- Identity: `client_credentials` grant, machine clients and scopes (seeded per environment), token lifetime, two secrets per client.
- `BB.Security`: `IServiceTokenProvider`, `RequireServiceCaller(scope)`.
- `BB.Grpc` (§5.2): server setup on port 8081 (h2c), interceptors, graceful drain; `AddPlatformGrpcClient` with `dns:///` + round-robin, DNS refresh, call credentials, keep-alive, multiple HTTP/2 connections, required deadline, idempotent-only retries, circuit breaker, context propagation, metrics with the pod label; start-up refusal of non-`dns:///` addresses outside Development.
- Shared Helm chart: `grpc.enabled` / `grpc.port`, headless Service `<release>-grpc`, `preStop` drain, NetworkPolicy; compose entries with replicas.
- Buf in CI (`buf lint`, `buf breaking` against `main`); `grpcurl` in HOW-TO-RUN; the communication standard (§1) in `backend/README.md`.
- Architecture tests of §4 (only `BB.Grpc` builds channels; gRPC services only on the gRPC port).
- Probe: `sales.internal.v1.SalesInternal/Ping` on Sales and a small test caller host (`backend/Tests/Grpc.LoadBalancing.Probe`) that calls it with a service token; refused with a user token or without the scope.
- **Exit:** the token tests (expiry, cache, refusal) pass, and the **load-balancing checks of §5.3 pass on compose** (3 target replicas, 2 callers): even spread (25–42 % per pod over 3,000 calls), new replica receives calls within 20 s, one replica stopped under load → no failed idempotent calls, rolling restart → no failed idempotent calls. Results recorded in "As built".

#### As built (phase I1, 2026-12-11)

**What was built**

- **Identity.** The token endpoint handles `client_credentials`. It accepts only clients listed in `Identity:MachineClients` (`unauthorized_client` otherwise) and only scopes that are both granted to the client and mapped in `Identity:ServiceScopes`; each scope maps to the audience of its target service (`sales.internal` → `sales`, `integration.invoke` → `integration`). The token carries `sub` = `client_id`, `token_use=service`, the scopes and `aud`, and lives `Identity:Tokens:ServiceTokenLifetime` (5 minutes). The seeder upserts machine clients from configuration (confidential, token endpoint + client-credentials permissions only, marked with `machine_client=true`, removed when no longer configured). **Two secrets per client:** `RotatingSecretApplicationManager<T>` (in `Identity.Infrastructure/Clients/`) also accepts the hash in the `secondary_client_secret` property. Start-up validation refuses a machine client without secrets, with more than two, with an unmapped scope, a duplicate id, or the id `web-bff`. Development clients: `sales-api`, `integration-gateway`, `grpc-probe` (two secrets).
- **BB.Security.** `ServiceTokens/`: `IServiceTokenProvider` (`AddServiceTokenProvider`, section `ServiceClient`): one cache entry per client + audience + scope, renewal in the background at 80 % of the lifetime while the old token is still served, one request in flight per key, the old token kept and a 5 s pause after a failed renewal, `ServiceTokenException` when there is no usable token. `ServiceCallers/`: a second JwtBearer scheme `ServiceBearer` (audience `Authentication:ServiceAudience`), `RequireServiceCaller(scope)` (an `[Authorize]` attribute with its own requirement: `token_use=service` and the scope). `VerifyEveryEndpointRequiresAPermission` accepts it.
- **BB.Grpc** (new, + `BB.Grpc.Tests`). Server: `AddPlatformGrpcServer()` adds the gRPC port (`Grpc:Port`, 8081; HTTP/2 only) beside the configured HTTP addresses, the interceptors (observability with `grpc_service`/`grpc_method` log fields, exceptions → `INTERNAL` with an `error-id` trailer, request validation → `INVALID_ARGUMENT` with `google.rpc.BadRequest`), a port guard (gRPC only on the gRPC port, nothing else on it), service-caller authentication, an optional in-app drain, and reflection + health in Development. `MapPlatformGrpcService<T>()` maps a service with `RequireHost("*:<grpc port>")`. Client: `AddPlatformGrpcClient<TClient>(target, audience, scope)` with one long-lived `GrpcChannel` per target: `dns:///` + round-robin, `DnsResolverFactory` with a 15 s refresh, call credentials from `IServiceTokenProvider`, `SocketsHttpHandler` with keep-alive pings and multiple HTTP/2 connections, a default deadline (5 s; a call without one gets it, and a server call's own deadline and cancellation flow into outgoing calls), a retry policy on `UNAVAILABLE` only for methods whose proto says `NO_SIDE_EFFECTS` or `IDEMPOTENT` (read from the generated descriptor), a Polly circuit breaker per target, and metrics (`grpc.server.calls`, `grpc.client.calls`, two duration histograms, meter `Company.Grpc`, with a `pod` label). Outside Development, start-up refuses an address that is not `dns:///`.
- **Helm** (shared chart): `grpc.enabled`, `grpc.port`, `grpc.drainDelaySeconds`, `grpc.networkPolicy`; headless Service `<release>-grpc` (`publishNotReadyAddresses: false`, `appProtocol: kubernetes.io/h2c`), container port, `preStop` sleep and a longer `terminationGracePeriodSeconds`, `Grpc__Port`, and a NetworkPolicy that lets only pods of the namespace (plus listed namespaces) reach the gRPC port. Enabled for `sales-api`. `helm template` / `helm lint` checked for Sales and for Inventory (unchanged).
- **Sales.** `Sales.Contracts/Protos/sales/internal/v1/sales_internal.proto`: `SalesInternal/Ping` (`NO_SIDE_EFFECTS`), served on 8081 (local 5086) with `RequireServiceCaller("sales.internal")`; it answers with the pod name and the calling client.
- **Probe.** `backend/Tests/Grpc.LoadBalancing.Probe` (modes `count`, `load`, `auth`) and `backend/multipod/grpc-lb-check.sh` (checks `auth spread scale stop rolling` on `docker-compose.multipod.yml`: 3 × `sales-api`, 2 × `grpc-probe` calling `dns:///sales-api:8081`).
- **Buf** (`backend/buf.yaml`, CI job `protos`: `buf lint`; on pull requests `buf breaking` against `main` once `main` has a `buf.yaml`). `grpcurl` examples and gRPC settings in HOW-TO-RUN, the communication standard and `BB.Grpc` usage in `backend/README.md`, the gRPC row in `docs/reference/METRICS.md`.
- **Architecture tests** (`GrpcRulesTests`, 7): only `BB.Grpc` builds channels or references the gRPC client/server packages; no bare `MapGrpcService`; every gRPC service requires a service caller; `Web.Bff` never calls a gRPC port; the chart has the headless Service, `preStop` and NetworkPolicy; compose callers use `dns:///`.

**Measured on docker compose** (3 × `sales-api`, 2 × `grpc-probe`, `dns:///sales-api:8081`; `sh multipod/grpc-lb-check.sh`)

| Check | Result |
|---|---|
| Auth (real Identity) | 8/8: token with the primary secret → 200, `exp - iat` = 300 s, `token_use=service`, `aud=sales`; Ping with it → ok; second secret → 200; wrong secret → `invalid_client`; scope not granted → `invalid_request`; no token, garbage token, token for audience `integration` → `UNAUTHENTICATED` |
| Spread, 2 × 1,500 calls (concurrency 8) | 1,003 / 1,003 / 994 = **33.4 / 33.4 / 33.1 %**, 0 failed, 1 token request per caller |
| Scale 2 → 3 under load (callers not restarted) | first call on the new pod **3.8 s** after it listened (**8.0 s** after the scale command); 43,819 calls, 0 failed |
| Stop one pod under load (`docker stop -t 30`) | 24,145 calls, **0 failed** |
| Rolling restart under load (each pod in turn, 15 s apart) | 88,431 calls, **0 failed**; afterwards 33.0 / 33.7 / 33.2 % |

**Tests:** `dotnet build Company.sln` 0 warnings, 0 errors; `dotnet test Company.sln` **787 passed, 9 skipped** (34 projects), of them new: `BB.Grpc.Tests` 28, `BB.Security.Tests` 20, `GrpcRulesTests` 7. Three timing- or IO-sensitive tests from earlier phases (`ElasticsearchUnavailableTests`, `ForwardedHeadersTests`, `MetricsDeployRulesTests`) each failed once while the docker load checks or a parallel build ran, and pass when run again.

**Deviations from the plan**

- `BB.Grpc` builds its own `GrpcChannel` per target instead of using `Grpc.Net.ClientFactory`: one channel that lives as long as the process keeps its subchannels and DNS state (the factory's handler rotation would drop them), and context propagation (deadline, cancellation) is a small interceptor instead of `EnableCallContextPropagation`.
- Retry `MaxAttempts` defaults to **3** (the original call + 2 retries); §5.2 said "max 2 attempts". Configurable per target.
- Buf lint is `STANDARD` except `SERVICE_SUFFIX` (`SalesInternal`, not `SalesInternalService`).
- A scope the client has no permission for is refused by OpenIddict's own check with `invalid_request`, before the endpoint's `invalid_scope`; the endpoint's check remains for a scope that is permitted but no longer in `MachineClients`.
- The in-app drain (`Grpc:Shutdown:DrainDelay`) defaults to 0 because Helm's `preStop` sleep does the drain; compose relies on retries alone, and the stop/rolling checks pass with that.

**Left / caveats**

- Docker DNS lists a container before it listens, so the scale-out time is shown both from "listening" and from the scale command; Kubernetes (`publishNotReadyAddresses: false`) lists only ready pods.
- Only an idempotent method exists, so "a non-idempotent call fails with `UNAVAILABLE` and is not retried" is covered by `BB.Grpc.Tests`, not live; the same for the refusal of a user token (tests use signed test tokens).
- Identity has no unit tests for `client_credentials`; it is covered by the live `auth` check.
- Prometheus may rename the `pod` metric label to `exported_pod` when the scrape adds its own; the dashboard panel and alert for gRPC are in I9.
- The compose migrate step seeds the shared `IDENTITY` schema, machine clients included.

### Phase I2: Integration skeleton, storage and connector SDK
- Projects of §4 (Api, Worker, Gateway as empty hosts with health/readiness), schema `INTEGRATION`, EF migrations for §10 tables, `--migrate`.
- `Integration.Connectors.Abstractions`, connector registry, `ISecretProtector` (+ key rotation tests), config cache with invalidation, `Integration:Seed`.
- Permissions manifest (§14), audit wiring, management endpoints for connectors, connections (settings, secrets, enable/disable), policies and bindings.
- `backend/Tools/MockPartner` and the `mockpartner` connector with its `IConnectionTester`; `POST .../test` works.
- Dockerfiles, Helm values, compose, `Integration.slnf`, HOW-TO-RUN.
- **Exit:** a connection configured and tested through the API; secrets never readable; enable/disable visible on a second pod within a second.

#### As built (phase I2, 2026-12-11)

**What was built**

- **Projects** (`backend/Platform/Integration`, layout as Audit, `Integration.slnf`, in `Company.sln`): `Integration.Contracts` (operation catalog `IntegrationOperations`/`IntegrationCapabilities`: `party-verification.verify` sync and idempotent, `crm.upsert-customer` async; topic names), `Integration.Connectors.Abstractions` (§6 SDK), `Integration.Connectors.MockPartner`, `Integration.Domain`, `Integration.Application`, `Integration.Infrastructure`, `Platform.Integration.Client` (empty project, filled in I3), and three hosts: `Integration.Api` (REST 8080 / local 5081, gRPC 8081 / local 5084 through `BB.Grpc`, no capability service yet), `Integration.Worker` (5082) and `Integration.Gateway` (5083), both with `/health` and `/health/ready` only. Tests: `Integration.Domain.Tests`, `Integration.Application.Tests`, `Integration.Connectors.MockPartner.Tests`, `Integration.IntegrationTests`.
- **Storage.** `IntegrationDbContext`, Oracle user/schema `INTEGRATION`, one migration `InitialIntegration` with every §10 table (`INT_CONNECTIONS`, `INT_CONNECTION_POLICIES` with one column per policy value, `INT_SECRETS`, `INT_BINDINGS`, `INT_PARTNERS`, `INT_PARTNER_KEYS`, `INT_CALLS`, `INT_ASYNC_REQUESTS`, `INT_INBOUND_MESSAGES`) plus the building blocks' `OUTBOX_MESSAGES`, `OUTBOX_LOCK`, `INBOX_MESSAGES`, `IDEMPOTENCY_KEYS`; `IS JSON` checks on settings and payload columns; `ROW_VERSION` concurrency tokens. `Integration.Api.dll --migrate` migrates and exits (Helm Job); Development migrates on start.
- **Connector SDK.** `IConnector` (descriptor + `ConfigureServices`), `ConnectorDescriptor` (ids, en/ar names, vendor, version, operations, settings type, secret names, inbound events and queries, sensitive fields, allowed hosts), `ConnectorContext`, `ISecretReader`, `ConnectorResult<T>` (Success / Rejected / Invalid / TransientFailure / PermanentFailure), handler interfaces (`ISyncHandler`, `IAsyncHandler`, `IInboundEventHandler`, `IInboundQueryHandler`, `IConnectionTester`) registered as keyed scoped services (`"{connectorId}/{name}"`) by `services.AddConnector<T>()`. Settings: one record drives the JSON Schema (`JsonSchemaExporter` + data annotations: required, lengths, range, pattern, `[Url]` → `format: uri`, description, `additionalProperties: false`) and the server-side check (schema validation with field paths, then strict binding); outside Development every URL must point to one of the connector's `AllowedHosts`.
- **Connector registry** with a start-up check (`IntegrationStartupCheck`): refuses to start on an invalid or duplicate connector id, missing names, an operation not in the contract or listed twice, a handler for an undeclared operation/event/query or of the wrong mode, duplicate secret names, a settings type without a usable schema, a stored secret whose key id is not configured, or a binding whose connection's connector is not compiled in. Database checks are skipped (with a warning) when Oracle is unreachable, so readiness reports it instead.
- **Secrets.** `ISecretProtector` = AES-256-GCM (random 12-byte nonce, 16-byte tag, the key id as associated data), keys from `Integration:Secrets:Keys` (id, base64 of 32 bytes, exactly one `Active`; validated on start, values never logged). Rotation: add a new active key, `POST /integration/secrets/re-encrypt` (connection secrets and partner keys, one transaction, reports what moved), then remove the old key.
- **Config cache** through `BB.Caching` (HybridCache, Redis L2 and Redis tag invalidation): connection and binding config 30 s, tags `integration:connections:{id}` and `integration:bindings`, invalidated after each committed change; decrypted secrets only in L1 (`DisableDistributedCache`, 5 min, same connection tag). `GET /integration/connections/{id}/effective` shows what this pod's runtime reads through the cache.
- **Seed** (`Integration:Seed`): connections (settings JSON validated against the connector, secrets encrypted) and bindings; only missing items are created. Development seeds `mockpartner` (http://localhost:5099, `ApiKey`) and binds `party-verification` and `crm` to it.
- **Management API** (§11, the I2 part): `GET /integration/connectors`; `GET /integration/connections`, `/{id}`, `/{id}/effective`; `PUT /{id}/settings`, `/{id}/policies/{operationId}`, `/{id}/secrets/{name}` (write-only, 204); `POST /{id}/enable`, `/disable`, `/test`; `GET /integration/bindings`, `PUT /integration/bindings/{capabilityId}`; `POST /integration/secrets/re-encrypt`. RFC 7807 problems; every change needs `If-Match` (428 without, 412 when stale; `ETag` = `"<version>"`); every POST needs `Idempotency-Key` (400 without; replays answered from `IDEMPOTENCY_KEYS`). Connection tests run with a 10 s budget, are logged as an `INT_CALLS` row (direction `Test`), and failures carry an error id.
- **Permissions manifest** (en/ar) and **audit**: changes to connections, policies, secrets (name and key id only; cipher text and nonce are not audited) and bindings go through `Platform.Audit.Client`.
- **MockPartner** (`backend/Tools/MockPartner`, port 5099, refuses to start outside Development/CI): `POST /registry/verify` (`X-Api-Key`, compared in fixed time; tax number ending `000` → not valid, `503` → 503, `999` → slow, else valid), `PUT /crm/customers/{externalRef}`, `GET/PUT /admin/mode` (`normal`, `all503`, `slow`), `GET /admin/stats`, `POST /admin/reset`. The `mockpartner` connector registers its `IConnectionTester` (one registry lookup of a fixed valid number; 401/403 → permanent, 5xx/429/unreachable → transient).
- **Deploy.** `deploy/Dockerfile`, `Dockerfile.worker`, `Dockerfile.gateway` (non-root); Helm `values.yaml` (integration-api, migrations, `grpc.enabled: true`), `values.worker.yaml`, `values.gateway.yaml` (ingress host `partners.example.com`, path `/partners`, 256 KB body); compose (`docker-compose.multipod.yml`): `integration-api` ×2, `integration-worker`, `integration-gateway`, `mockpartner`; Kafka: KafkaUsers `integration-api`, `integration-worker`, `integration-gateway`, topic `integration.requests.v1` (+ `.dlq`) in `deploy/kafka` and the local compose, ACL rows in its README; HOW-TO-RUN (`createAppUser INTEGRATION`, ports, run commands, master keys), `backend/README.md`, SCAFFOLD-REVIEW.
- **Architecture tests** (`IntegrationRulesTests`, 7): connectors reference only the SDK and the contracts and no EF/Kafka/Redis/ASP.NET/gRPC/Hangfire package; only the three hosts reference connectors; the SDK depends only on the contracts; other services reach Integration only through `Platform.Integration.Client` and `Integration.Contracts`; nothing references `Tools/MockPartner`.

**Exit checks** (`Integration.IntegrationTests`, `COMPANY_INTEGRATION_LIVE_TESTS=1`: two `Integration.Api` hosts in one test process, each with its own memory cache, on the real Oracle `INTEGRATION` schema, Redis and Kafka; the real MockPartner app in memory; test seams only for the access token and the permission cache)

| Check | Result |
|---|---|
| Configure and test through the API | settings `PUT` (If-Match) → 200, secret `PUT` → 204, `POST .../test` → `Success`; MockPartner counted exactly 1 `registry.verify` call |
| Wrong key | `POST .../test` → `Unavailable` with "HTTP 401" in the detail, the key not in the answer |
| Secrets never readable | a unique secret value set and used: absent from every GET of both instances (connectors, connections, connection, effective, bindings, OpenAPI), from everything the two hosts logged to the console, and from Redis (only the config entry without secrets and tag markers are stored there) |
| Enable/disable seen by the second instance | disable on A seen by B after **15 ms**, enable after **40 ms** (limit in the test: 1.5 s) |
| Preconditions | no If-Match → 428 problem, stale ETag → 412, POST without Idempotency-Key → 400, invalid settings → 400 with `errors["settings.baseUrl"]` and `["settings.extra"]`, unknown secret name → 404 |

**On docker compose** (`docker-compose.multipod.yml`, Production settings): `integration-api` ×2, `integration-worker`, `integration-gateway` and `mockpartner` build from their Dockerfiles and start; all four Integration containers answer `/health/ready` 200 (the start-up check passed: registry valid, stored secrets on the configured key `dev-1`), and the API containers reach `http://mockpartner:8080`.

**Tests:** `dotnet build Company.sln` 0 warnings, 0 errors; `dotnet test Company.sln` **885 passed, 15 skipped, 0 failed** (38 projects). New: `Integration.Domain.Tests` 34, `Integration.Application.Tests` 42 (secret protector incl. rotation, tampering, unknown key and key options; settings schema and validation; connector registry; re-encrypt), `Integration.Connectors.MockPartner.Tests` 8 (the tester against the real MockPartner app), `Integration.IntegrationTests` 3 + 6 live (skipped without `COMPANY_INTEGRATION_LIVE_TESTS=1`; 9/9 pass with it), `IntegrationRulesTests` 7. In the full run three tests from earlier phases failed once under load (`ElasticsearchUnavailableTests` ×2, `Audit.IntegrationTests` retention with "database is locked") and pass when run again, as noted in I1.

**Deviations from the plan**

- Permission codes have three parts as the permissions registry requires: View = `Integration.Connections.View`, ViewPayloads = `Integration.Payloads.View`, Manage = `Integration.Connections.Manage`, ManageSecrets = `Integration.Secrets.Manage`, Replay = `Integration.Messages.Replay`.
- Settings are checked by a small validator for the JSON Schema subset the exporter produces (types, enum, required, additional properties, lengths, pattern, range, `format: uri`), not a general JSON Schema library.
- `PermanentFailure` from a connection test is reported as `Unavailable` (the caller-facing outcome of D7); the detail says why.
- `GET /integration/connections/{id}/effective` was added (the runtime view through the cache, used by the "seen on a second pod" check and useful for support).
- Every host registers the outbox publisher (the outbox lock keeps one publisher at a time), not only the Worker: the API's audit entries are published even when no Worker runs.
- `Idempotency-Key` is required (400 without) on Integration's POSTs through a small `WithRequiredIdempotencyKey()`; `BB.Web`'s `WithIdempotency()` treats it as optional.
- `Platform.Integration.Client.Tests` is not created yet (the client is empty until I3). No `JOB_LOCK` / retention purge (I9). MockPartner's `/admin/send-webhook` and `/admin/query-customer` come with I5/I6.
- `Microsoft.AspNetCore.Mvc.Testing` is pinned at 10.0.11 (10.0.16 needs `System.Diagnostics.EventLog` 10.0.16, which the package feed does not have).

**Left / caveats**

- Handler presence for every declared operation is not enforced yet (I2 has no sync or async handlers); I3/I4 turn it on.
- Connections are created by the seed only (no create endpoint in §11 v1).
- The live tests replace the token and the permission cache; a run with real tokens through Web.Bff is the I7 exit check.
- In compose (Production) the connection's base URL must be an allowed host (`http://mockpartner:8080`), while the development seed uses `http://localhost:5099`.


### Phase I3: Outbound sync path and the Sales verification flow (§7, §16.1)
- `integration.v1` protos (`common`, `party_verification`), the `PartyVerification` gRPC service and the shared invoke pipeline (caller check, binding, validation, deadline budget, resilience, idempotency, `INT_CALLS`, metrics, logs).
- `Platform.Integration.Client`: generated client through `AddPlatformGrpcClient`, the typed facade, `IntegrationResult<T>` (from `CallInfo` and from gRPC status), `ToProblem()`.
- Sales: `TaxNumber` fields + migration, verification in Create/Update, errors 422/503, React field and status chip.
- Calls log endpoints (`GET /integration/calls`).
- Tests: every outcome of the table in §7 (valid, invalid, 503 → `Unavailable`, slow → `Timeout` with the vendor call cancelled at the deadline, disabled, not bound, forbidden caller, circuit open after N failures, Integration down → `Unavailable`), idempotency of a repeated write, and Sales → Integration spread over 2 Integration pods.
- **Exit:** creating a customer waits for the mock registry and stops with the right message in each failure case (checked in the browser).

#### As built (phase I3, 2026-12-12)

**Built**

- **Contracts.** `Integration.Contracts/Protos/integration/v1/common.proto` (`Outcome`, `Rejection`, `CallInfo` with `outcome`, `call_id`, `error_id`, `rejection`, `outcome_unknown`) and `party_verification.proto` (`PartyVerification/Verify`, `idempotency_level = NO_SIDE_EFFECTS`; `VerifyRequest{tax_number, country_code}`, `VerifyResponse{info, result}`, `VerifyPartyResult{is_valid, legal_name, status}`), a second module in `buf.yaml`; `buf lint` and `buf format` clean. `OperationInfo` names its request and result message types; `IntegrationMetadata` holds the `idempotency-key` header and the `error-id` / `call-id` trailers.
- **Pipeline** (`Integration.Infrastructure/Invocation/SyncInvoker.cs`, one for every sync capability), in order: caller allow-list `Integration:Callers:<client_id>:Capabilities` (else `PERMISSION_DENIED` with both trailers) → binding and connection from the config cache (missing → `NotConfigured`, connector without the operation → `NotConfigured`, disabled binding or connection → `Disabled`) → the contract's validators (`ISyncRequestValidator<T>`; `VerifyRequestValidator`) → idempotency key required for a non-idempotent operation → the connector's keyed handler and its settings → kept reply for a repeated key (`IDEMPOTENCY_KEYS`, key = SHA-256 of caller, operation and key) → budget = min(policy timeout, caller deadline − 250 ms), none left → `Timeout` without a vendor call → per-pod circuit breaker (Polly; counts only transient failures and timeouts) around at most two attempts (the retry only for idempotent operations, only after a transient failure, only when the rest of the budget fits another attempt plus 100 ms) → concurrency limiter and token-bucket rate limiter (both without a queue: past the limit → `Unavailable`). The vendor call gets a token cancelled at the budget or when the caller cancels. Every call writes one `INT_CALLS` row (bodies only at the `Masked` level, protobuf JSON with the connector's sensitive fields and every `taxNumber` / `nationalId` masked to the last 4 characters; a failed row write is logged and does not change the reply), the metrics `integration_calls_total{connection,operation,direction,outcome}`, `integration_call_duration_seconds` and the gauge `integration_circuit_state`, and one log line with `labels.integration_*` and `error.id`. Every outcome but `Success` carries an error id. Business outcomes are returned in `CallInfo` with status OK.
- **gRPC service** `PartyVerificationGrpcService` on the gRPC port, `RequireServiceCaller("integration.invoke")`; the start-up check now refuses a connector whose declared sync operation has no handler of exactly `ISyncHandler<RequestType, ResultType>`. **mockpartner** registers `MockPartnerVerifyHandler` (`POST /registry/verify` with `X-Api-Key`; 401/403 → permanent, 5xx/429 → transient, 400 → invalid).
- **Calls log API**: `GET /integration/calls` (filters connection, operation, direction, outcome, caller, correlation id, from/to; keyset cursor on `AT_UTC` and id; page size ≤ 200) and `GET /integration/calls/{callId}` (View or Manage; bodies only with `Integration.Payloads.View` and only when stored).
- **`Platform.Integration.Client`**: `AddPlatformIntegrationClient(configuration)` (BB.Grpc client `integration`, audience `integration`, scope `integration.invoke`, `dns:///` round-robin), `IIntegrationClient.PartyVerification.VerifyAsync(request[, InvokeOptions])`, `IntegrationResult<T>` from `CallInfo` or from the gRPC status (`INVALID_ARGUMENT` → Invalid, `DEADLINE_EXCEEDED` → Timeout, `PERMISSION_DENIED`/`UNAUTHENTICATED` → Forbidden, anything else → Unavailable; the trailer ids when present, else an error id made and logged by the client), `InvokeOptions` (idempotency key, timeout), per-capability timeouts `Integration:Client:Timeouts`, `ToProblem()`.
- **Building blocks**: `ErrorType.Unprocessable` → 422 validation problem; `ErrorType.Unavailable` → 503 problem with the error's `errorId` (it wins over every other error); `Error.ErrorId`.
- **Sales**: `Customer.TaxNumber`, `TaxNumberStatus` (Unverified / Verified / Revoked), `VerifiedLegalName`, `TaxNumberVerifiedAtUtc`, migration `CustomerTaxNumber` (4 nullable columns + `IX_CUSTOMERS_TAX_NUMBER`). Create and Update normalise the number (upper case, `^[A-Z0-9-]{3,30}$`), run every local check first, then `TaxNumberRule`: unchanged → nothing asked; removed → cleared; `Off` → stored Unverified; else `ITaxNumberVerifier` (Infrastructure: `IntegrationTaxNumberVerifier` over `Platform.Integration.Client`) and wait: valid → Verified with the legal name; not valid or Rejected → 422 `Customer.TaxNumber.Rejected` on `TaxNumber`; Timeout → 503 `Customer.TaxNumber.VerificationTimedOut`; anything else → 503 `Customer.TaxNumber.VerificationUnavailable`; both 503s carry Integration's error id; nothing is saved on any error. `Sales:Customers:TaxNumberVerification` = `Required` (default) / `Off`; `Sales:Customers:TaxRegistry:CountryCode` (default `SA`). The customer cache key version moved to 2.
- **React** (Sales → Customers): tax number field (optional, checked format), a column with the number and a status chip (Verified / Not verified / Revoked, legal name as tooltip), 422 shown on the field, the two 503 messages above the form with the error reference; en/ar; regenerated orval client.
- **Deploy and tools**: compose `sales-api` gets `ServiceClient` (`sales-api`) and `dns:///integration-api:8081`, `integration-api` gets `Integration:Callers`; Helm values the same (`dns:///integration-api-grpc:8081`); MockPartner counts `registry.verify.cancelled`; `Grpc.LoadBalancing.Probe` mode `integration`; HOW-TO-RUN and `backend/README.md`.

**Exit checks**

Live (`Integration.IntegrationTests`, `COMPANY_INTEGRATION_LIVE_TESTS=1`, the real Integration.Api on Oracle/Redis/Kafka, gRPC over the in-memory server with a test service token, the real MockPartner app in memory; 10 new, 19/19 pass):

| §7 row | Result |
|---|---|
| Valid | `Success`, `is_valid`, legal name "Mock Trading Company 0003", no error id; the `INT_CALLS` row readable through `GET /integration/calls/{id}` |
| Not valid (`…000`) | `Success` with `is_valid = false` (Sales turns it into 422) |
| Registry 503 (`all503`) | `Unavailable` with an error id after **2** vendor requests (one retry); the row has `attempt = 2` and the same error id |
| Slow (`…999`), caller deadline 2 s | `Timeout` after **1,769 ms**, `outcome_unknown = false`; MockPartner counted `registry.verify.cancelled = 1` (the vendor call was cancelled) |
| Disabled connection | `Disabled` with an error id, 0 vendor requests |
| Forbidden caller (`inventory-api`) | `PERMISSION_DENIED` with an `error-id` trailer, 0 vendor requests; no token → `UNAUTHENTICATED`, wrong scope → `PERMISSION_DENIED` |
| Invalid request | `Invalid`, 0 vendor requests |
| Circuit open | policy min. throughput 3, no retry, `all503`: 3 × `Unavailable` (3 vendor requests), the 4th `Unavailable` "circuit … open" with no vendor request; the default policy again → `Success` |
| Calls log | list filtered by operation and caller, paged with the cursor (page size 1, newest first); details with the tax number masked (`***********0003`) at the `Masked` level |

Unit (`SyncInvokerTests`, 29, every dependency faked): the rows above plus not bound → `NotConfigured`, stale settings → `NotConfigured`, the deadline cap (700 ms deadline → vendor call cancelled at ≈ 450 ms, not at the 10 s policy), a deadline already too close → `Timeout` without a call, caller cancellation, 503 then success on the retry, concurrency and rate limits, a throwing connector, a changed policy resetting the breaker, business answers not opening it, and idempotency: a repeated key replays the kept reply (same call id, one vendor call), another caller's equal key is another call, a key reused with another request → `Invalid`, a failed or timed-out write releases its key (the timeout is marked `outcome_unknown`), writes are never retried, writes need a key. Client (`Platform.Integration.Client.Tests`, 31): every `CallInfo` outcome and gRPC status, trailer ids, metadata and deadline, a write without a key refused, cancellation, `ToProblem()`, and **Integration down** (the real registration against a closed port) → `Unavailable` with an error id.

**Spread on docker compose** (`docker-compose.multipod.yml`, Production settings: `integration-api` ×2, `mockpartner`, Identity; the probe's `integration` mode through `Platform.Integration.Client` with Sales' machine client, 2,000 calls at concurrency 8, counts from each pod's `grpc_server_calls_total`):

| Run | Pod A | Pod B | Outcomes | Token requests |
|---|---|---|---|---|
| 1 (stack just started) | 1,004 (50.2 %) | 996 (49.8 %) | 1,992 `Success`, 8 `Timeout` at the client | 1 |
| 2 | 1,004 (50.2 %) | 996 (49.8 %) | 2,000 `Success`, 12.8 s | 1 |

In run 1 all 2,000 calls were answered `Success` by Integration (2,000 `INT_CALLS` rows, average 27 ms, max 1,661 ms), but the first eight came back after the probe's 5 s default deadline: the first token request and the first calls of freshly started containers. Sales uses a 10 s deadline (`Grpc:Clients:integration:Timeout`).

**Browser exit check: not done, needs the user's sign-in.** The compose stack (nginx 5180 → Web.Bff ×3 → Sales ×3 → `integration-api` ×2 → `mockpartner`, frontend `dist` built from this branch) was up and answered, but the seeded `admin` password has been changed on the shared `IDENTITY` schema, so nobody could sign in during this session (no other password was tried, nothing was reset). Steps still to do once signed in at http://localhost:5180 → Sales → Customers → New customer (mock partner controls: `PUT http://mockpartner:8080/admin/mode` inside the compose network, or the connection's enable/disable):

1. Tax number `300123456700003` → saved; the list shows the number with the **Verified** chip (legal name "Mock Trading Company 0003" as tooltip).
2. Tax number ending `000` (e.g. `300123456789000`) → 422, the message on the tax number field, nothing saved.
3. MockPartner in `all503` mode, or the mockpartner connection disabled → 503 "Tax number verification is unavailable…" with the error reference, nothing saved.
4. Tax number ending `999` → after about 10 s, 503 "The tax registry did not answer in time…" with the error reference, nothing saved.

The same paths are covered below the UI: Sales' rule and handlers (`CustomerTaxNumberTests`), the React screen against the API's problem shapes (`customers.test.tsx`), the client mapping, and Integration's live §7 table.

**Tests:** `dotnet build Company.sln` 0 warnings, 0 errors; `dotnet test Company.sln` (39 projects) **962 passed, 25 skipped, 0 failed** after two fixes found by the first full run: `CachedCustomerReadStoreTests.The_key_is_versioned` expected the old `customers:v1` key (now `v2`, the DTO gained the tax-number fields), and `ElasticsearchUnavailableTests` failed once under load (passes alone, as noted in I1/I2). Skipped = live tests without their variable; `Integration.IntegrationTests` with `COMPANY_INTEGRATION_LIVE_TESTS=1`: **19/19** (16 live + 3). New: `SyncInvokerTests` 29 (+1 registry test), `Platform.Integration.Client.Tests` 31 (new project), `CustomerTaxNumberTests` 10 (11 cases), `ResultHttpExtensionsTests` 4, `SyncCallLiveTests` 10. Architecture tests unchanged and green (`Solution.ArchitectureTests` 108, Sales 12). Frontend: `npm run typecheck` and `npm run lint` clean, `vitest` **180/180** (customers: 22, 5 new); in one run with the Docker build going, 4 tests of other modules timed out and passed when run again. `buf lint` / `buf format -d` clean.

**Deviations from the plan**

- Buf STANDARD lint requires `<Method>Request/Response` names, so the messages are `VerifyRequest` / `VerifyResponse` (the result message is `VerifyPartyResult`), not `VerifyPartyRequest` / `VerifyPartyReply`.
- `ToProblem()` is in `Platform.Integration.Client` (`IntegrationResultHttpExtensions`), not in BB.Web, so BB.Web does not depend on Integration.
- The start-up check requires handlers for sync operations only; async handler presence comes with I4 (mockpartner declares `crm.upsert-customer` without one yet).
- Resilience wraps the connector's handler (breaker → attempts → limits), not the named `HttpClient`, so connectors keep a plain `HttpClient` and the pipeline sees business outcomes; the sync retry is one fixed 100 ms pause, at most one retry.
- Only definite replies (`Success`, `Rejected`, `Invalid`) of a non-idempotent call are kept for its key; anything else releases the key, so a retry with the same key runs again.
- `Rejected` also gets an error id (the plan lists error ids for failures only); `TaxNumberStatus` is a string in the Sales DTO.
- In the live tests the service token is a test scheme (`Bearer test-service:<client>:<scope>`); real token validation stays covered by `BB.Grpc.Tests` and the compose run.

**Left / caveats**

- The circuit breaker, limits and kept replies are per pod (§15); a shared breaker is §19.
- The calls list has no React screen yet (I8 dashboard); Web.Bff has no route to Integration's management API.
- Sales has no Revoked flow yet (I5 webhook); `Revoked` only exists as a status.
- The mockpartner connection in the shared `INTEGRATION` schema was pointed to `http://mockpartner:8080` for the compose run; the live tests and the development seed use `http://localhost:5099` (allowed hosts differ by environment, see I2).

### Phase I4: Outbound async path and the CRM flow (§8, §16.2)
- `EnqueueAsync` (outbox), `integration.requests.v1`, worker consumer, `INT_ASYNC_REQUESTS`, retry pump, back-off, `Paused` on disabled, ordering per key, results topic per caller, `AddIntegrationResultHandler`.
- Async request endpoints with replay and cancel.
- Sales: enqueue on create/update, result handler stores `CrmCustomerId`.
- Tests: success, transient failures then success, permanent failure → `Failed` → replay → success, disabled → paused → enabled → resumes, ordering, worker killed mid-attempt.
- **Exit:** the CRM upsert reaches the mock partner once per change, through failures and restarts.

#### As built (phase I4, 2026-12-12)

**Built**

- **Contracts.** `Protos/integration/v1/crm.proto` (no service: async messages only): `UpsertCustomerRequest{external_ref, name, email, optional tax_number, optional legal_name}` and `UpsertCustomerResult{crm_customer_id}`, the request and result types of `crm.upsert-customer`; `buf lint` / `buf format -d` clean. Kafka envelopes in `Integration.Contracts/Messaging`: `IntegrationRequestMessage` (request id, operation, caller, correlation id, ordering key, payload as protobuf JSON, created at; the trace context travels as the outbox's `traceparent` header) and `IntegrationResultMessage` (request id, operation, caller, correlation id, outcome `Succeeded` / `Rejected` / `Failed` / `Cancelled`, result payload, error id, rejection code, detail, attempts, completed at). `Topics.Requests = integration.requests.v1` (key = ordering key, else the request id), `Topics.ResultsFor(service)` = `integration.results.<service>.v1`, `Topics.ServiceOf(clientId)` drops `-api` / `-worker` (`sales-api` → `sales`).
- **Kafka deploy.** `integration.results.sales.v1` (6 partitions) and its `.dlq` in `kafka-topics.yaml` and the compose `kafka-init` (with the dead-letter loop); ACLs: `sales-api` writes `integration.requests.v1` and `integration.results.sales.v1.dlq` and reads `integration.results.sales.v1`; `integration-worker` writes the prefix `integration.results.` (every caller's results topic). `KafkaDeployRulesTests` green; README ACL table updated.
- **Client** (`Platform.Integration.Client`): `IIntegrationClient.EnqueueAsync(operationId, request, EnqueueOptions { CorrelationId, OrderingKey })` checks that the operation is async and the message is its request type, writes one `IntegrationRequestMessage` to the caller's `IOutbox` (so it leaves with the business change or not at all) and returns the request id. `Integration:Client:Caller` defaults to `ServiceClient:ClientId`; the results topic follows it. `services.AddIntegrationResults<TDbContext>()` + `AddIntegrationResultHandler<THandler>(operationId)`: one inbox consumer (`IntegrationResultConsumer<TDbContext>`, the service's consumer group, inbox dedupe) hands each result to the handler of its operation as `IntegrationAsyncResult<T>` (outcome, value, correlation id, error id, rejection code, attempts), then runs the handler's `AfterSaveAsync` after the save. The client is scoped now (it needs the caller's outbox).
- **Integration.Worker.** `AsyncRequestConsumer` (inbox on `integration.requests.v1`) stores each request once in `INT_ASYNC_REQUESTS` (`Pending`, due now; `Ordered` from the connection's policy) and wakes the pump. `AsyncRequestPump` leases up to `BatchSize` due rows (`Pending`, `WaitingRetry`, `Paused`, lease free or run out) with `SELECT … FOR UPDATE OF r.REQUEST_ID SKIP LOCKED`, skipping a row while an earlier request (`SEQ`, identity column) of the same ordering key, operation and caller is unfinished; it stamps `LEASE_TOKEN` / `LEASE_UNTIL_UTC` (`Integration:Async:Lease`, default 2 min) and runs up to `Parallelism` at once, each in its own scope. `AsyncRequestProcessor` reloads the row by id **and** lease token (the token is the EF concurrency token, so a cancel or a takeover makes a late save fail instead of overwriting), and `AsyncInvoker` makes one attempt through the same parts as the sync pipeline: caller allow-list, binding and connection from the config cache, the connector's `IAsyncHandler<Req, Res>` with its settings, the policy timeout, the per-pod circuit breaker, concurrency and rate limits, and the **request id as the vendor's idempotency key**; one `INT_CALLS` row per attempt (`direction = AsyncAttempt`, attempt number, request id, correlation id, masked bodies at the `Masked` level), the metrics and log line of I3. Outcome → state: success → `Succeeded` (result JSON kept); `Rejected` → `Failed` with the rejection code; permanent / invalid / forbidden / not configured → `Failed`; transient, timeout, open circuit → `WaitingRetry` at `min(initial × 2^(n−1), max) ± jitter` (policy `RetryInitialDelayMs`, `RetryMaxDelayMs`, jitter 20 %) until `MaxAttempts` in this round, then `Failed`; disabled connection or binding → `Paused` (no vendor call, no row, not an attempt; checked again every `PausedRecheck`, 5 s, so it resumes by itself). Every final state enqueues its `IntegrationResultMessage` to `integration.results.<caller service>.v1` through Integration's outbox in the same save. `Integration:Async:*` (topic names, poll interval, batch, parallelism, lease, paused recheck, jitter) are settings. The start-up check now also refuses a connector whose declared **async** operation has no `IAsyncHandler<RequestType, ResultType>`.
- **mockpartner**: `MockPartnerUpsertCustomerHandler` (`PUT /crm/customers/{externalRef}`, `X-Api-Key`, `Idempotency-Key` = request id; 401/403 → permanent, 5xx/429 → transient, 400 → invalid, 422 → `Rejected("crm.refused")`). The MockPartner app keeps one effect per `Idempotency-Key` (a repeat answers the kept CRM id and counts `crm.upsert.repeated`), records each customer's names in order, has the new mode `reject` (422), applies before answering late in `slow` mode (the timed-out-but-done case), and serves `GET /admin/crm/{ref}` and `GET /admin/crm-keys`.
- **Operator endpoints** (Integration.Api): `GET /integration/async-requests` (filters state, operation, caller, correlation id; keyset cursor, newest first) and `GET /integration/async-requests/{id}` (the request, payload and result only with `Integration.Payloads.View`, payload masked, and its attempt calls oldest first) with View or Manage; `POST /{id}/replay` (only `Failed`: `Pending` now, a new round of attempts, same request id, attempt numbers go on) and `POST /{id}/cancel` (only before a final state; publishes a `Cancelled` result) with `Integration.Messages.Replay` and a required `Idempotency-Key`; 404 unknown, 409 `AsyncRequest.State.Wrong`. Each operator action is an audited row of `INT_ASYNC_REQUEST_ACTIONS` (action, state before, actor).
- **Storage.** Migration `AsyncRequestsWorker`: `INT_ASYNC_REQUESTS` gains `SEQ` (identity, unique), `ORDERED`, `ROUND_START_ATTEMPTS`, `LEASE_TOKEN`, `LAST_OUTCOME`, `LAST_DETAIL`, `REJECTION_CODE`, `RESULT_JSON` (CLOB, `IS JSON`); new table `INT_ASYNC_REQUEST_ACTIONS`.
- **Sales.** `Customer.CrmCustomerId` (migration `CustomerCrmId`, `NVARCHAR2(100)`), in `CustomerDto` and the generated React model; the customer cache key moved to `customers:v3`. Create and Update call `CrmSyncRule` before the save: a customer whose tax number is **Verified** is enqueued (`IntegrationCrmCustomerSync` → `crm.upsert-customer`, correlation id and ordering key = customer id) on create, and on update only when what the CRM keeps changed (name, e-mail, tax number, status, legal name); the request is in the same transaction as the change. `CrmCustomerResultHandler` stores the CRM id on success (and clears the customer's cache tag after the save), logs a warning with Integration's error id otherwise. `Sales:Customers:CrmSync` = `Enabled` (default) / `Off`; with tax-number verification `Off` there is no CRM sync either.
- **Deploy.** Compose runs `integration-worker` ×2; the worker's appsettings and Helm values get `Integration:Callers`, Helm `Integration:Async:Lease`. The worker registers a "nobody signed in" `ICurrentUser` (its writes are by the system); without it the Development host refused to start (the management handlers need one).

**Exit checks**

Live (`Integration.IntegrationTests`, `COMPANY_INTEGRATION_LIVE_TESTS=1`; real `Integration.Worker` hosts built from the same registrations as its `Program`, on Oracle `INTEGRATION`, Kafka and Redis, the real MockPartner app in memory, the operator endpoints through the real Integration.Api; every test on topics and consumer groups of its own, lease 6 s, retry 1 s → 2 s, 3 attempts; `AsyncWorkerLiveTests`, 8 new, **27/27** with the earlier ones):

| Case | Result |
|---|---|
| Success | `Succeeded` after 1 attempt, the CRM applied it once (`crm-keys[requestId] = 1`), one `AsyncAttempt` row, the `Succeeded` result with the CRM id on the results topic |
| Transient (`all503`), then normal | 3 attempts (503, 503, success; rows numbered 1..3), applied once |
| Permanent (`reject`) → replay | `Failed` with `crm.refused` after 1 attempt and a `Rejected` result; replay without `Idempotency-Key` → 400, cancel of a failed request → 409; replay → `Succeeded` (attempt 2, same request id, one effect), replay again → 409, unknown id → 404 |
| Disabled → enabled | `Paused` with 0 attempts and 0 vendor requests; after enabling, `Succeeded` with 1 attempt |
| Ordering, 2 workers | first change of a key keeps failing (tax number `…503`) → the 5 later ones wait; after it fails for good they reach the CRM as Name 1..5 in order |
| Worker killed mid-attempt | `slow` mode: the CRM applied the change, the worker was stopped before the answer; the request stayed `Pending` under its lease and another worker took it over after **6.1 s** (lease 6 s); `crm.upsert.applied = 1`, `crm.upsert.repeated = 1` (answered from the Idempotency-Key) |
| Two workers | 40 requests over 8 keys: each `Succeeded` after 1 attempt, 40 vendor requests, 40 applied, 0 repeated, every key once, names in order per key, exactly one result per request |
| Cancel | a `WaitingRetry` request cancelled → `Cancelled` result to the caller, never retried, found by `?correlationId=…&state=Cancelled` |

**Compose** (`docker-compose.multipod.yml`, Production settings: `integration-worker` ×2, `integration-api` ×2, `sales-api` ×3, `mockpartner`, rebuilt from this branch; 20 `IntegrationRequestMessage`s as caller `sales-api` on `integration.requests.v1`, 4 changes each for 5 customers): MockPartner in `slow` mode; when it had applied 3 changes, `docker kill` of worker 1 (a real crash, its 3 attempts in flight), MockPartner switched to `all503`, worker 1 started again, MockPartner normal after 1 min. Result: all **20 `Succeeded`** within **2 min 8 s** (the crashed leases ran out after 2 min), 26 attempts (17 × 1, 3 × 3); MockPartner: 28 requests, **20 applied, 3 repeated** (the crashed attempts' retries, answered from their keys), every request id once, each customer's names "Change 1..4" in order; worker 1 and worker 2 finished 10 each; `integration.results.sales.v1` got exactly one `Succeeded` result per request, consumed by the three Sales pods (4 / 8 / 8), which logged "names no existing customer" (the test customers do not exist in Sales).

**Tests:** `dotnet build Company.sln` 0 warnings, 0 errors; `dotnet test Company.sln` (39 projects) **1,008 passed, 33 skipped, 0 failed** (skipped = live tests without their variable); `Integration.IntegrationTests` with the variable **27/27**. New: `AsyncInvokerTests` 14 cases (outcomes, idempotency key = request id, attempt numbers, timeout, pause without a row, forbidden / unbound / bad payload, circuit, masking), `AsyncRequestTests` 15 cases (states, replay / cancel conflicts, result per final state, results topic, back-off), a registry test for a missing async handler, `AsyncClientTests` 10 (envelope, key, refusals, caller and topic, handler registration, dispatch per outcome with `AfterSaveAsync`), `CustomerTaxNumberTests` +5 (6 cases, Sales' CRM rule), `AsyncWorkerLiveTests` 8. Frontend: `typecheck` and `lint` clean, `vitest` **180/180**. `buf lint` / `buf format -d` clean.

**Deviations from the plan**

- The plan's `AddIntegrationResultHandler<T>()` takes the operation id (`AddIntegrationResultHandler<THandler>(operationId)`) and needs `AddIntegrationResults<TDbContext>()` once (the consumer runs in the caller's inbox and DbContext).
- The result topic name comes from the caller's client id without `-api` / `-worker` (`sales-api` → `integration.results.sales.v1`).
- `Paused` requests are rechecked every 5 s (they are not woken by the enable itself); a pause writes no `INT_CALLS` row.
- Replay starts a new round of `MaxAttempts`; the attempt count and the row numbers go on from the earlier round.
- The live tests enqueue through Integration's own outbox onto their own topics; `EnqueueAsync` and Sales' enqueue are covered by unit tests (`AsyncClientTests`, `CustomerTaxNumberTests`). The compose run put the 20 requests on the real topic with the Kafka console producer, as `sales-api` would.
- A worker that stops (or crashes) mid-attempt writes no row for that attempt; the takeover's attempt is the first one counted.

**Left / caveats**

- The lease is one setting per worker (default 2 min), not sized per operation; it must stay longer than every async operation's timeout, or a slow attempt can be taken over while it runs (the vendor's idempotency key keeps the effect single, but two attempts may overlap).
- No gauge of pending / waiting requests yet (only `integration_calls_total{direction="AsyncAttempt"}`); the dashboard and alerts come with I8.
- The Sales flow through the browser (a verified customer gets its CRM id) waits for the same sign-in as I3's browser check; below the UI it is covered by `CustomerTaxNumberTests`, the client tests and the live and compose runs.
- The compose stack and the development processes share `INT_ASYNC_REQUESTS`: run the live tests with the compose workers stopped (they would lease the test rows). The live tests now put the shared `mockpartner` connection's settings back at the end (compose needs `http://mockpartner:8080`).

### Phase I5: Inbound webhooks (§9, §16.3)
- Gateway webhook endpoint, partners and keys (create once, revoke, two active), HMAC check, replay window, idempotent event IDs, body and rate limits, IP allow-list.
- Inbound pump, mapping, `integration.inbound.party-verification.v1`, inbound endpoints with replay.
- Sales consumer marks customers `Revoked` (+ realtime + audit).
- A short partner guide `Platform/Integration/docs/PARTNER-GUIDE.md` (signing, headers, retries, examples in curl and C#).
- Tests: bad signature, old timestamp, duplicate event, disabled partner, unknown event, mapping failure → replay.
- **Exit:** the mock partner's webhook revokes a customer in Sales, visible in the UI.

#### As built (phase I5, 2026-12-12)

**Built**

- **Gateway** (`Integration.Gateway`, `Integration.Infrastructure/Inbound`): `POST /partners/v1/events/{eventType}` with `X-Partner-Key`, `X-Partner-Timestamp` (Unix seconds), `X-Partner-Event-Id` (≤ 200 characters) and `X-Partner-Signature: sha256=<lowercase hex HMAC-SHA256(UTF-8 secret, timestamp + "." + raw body)>`. Body cap 256 KB (`Integration:Gateway:MaxBodyBytes`; Kestrel limit + a read cap → 413). `WebhookAuthenticator` checks, cheapest first: headers → key (by key id, decrypted secret cached in this pod's memory only, tag `integration:partner-keys`) → partner (L1 + Redis, 30 s, tag per partner) → per-partner rate limit (`RateLimitPerMinute`, fixed one-minute window per pod → 429 + `Retry-After`) → IP allow-list (addresses or CIDR, the forwarded address) → partner enabled → event allowed by the partner **and** declared by its connector → key active (not revoked, not expired) → timestamp within ±5 min (`TimestampTolerance`) → signature (`FixedTimeEquals`). Every refusal but 429 and 413 is a bare `401 Unauthorized.`; the reason is logged (event 50) and counted (`integration_inbound_total{outcome}`). Then `X-Partner-Event-Id` missing or too long → 400, a body that is not UTF-8 → 400. `InboundReceiver` stores the message once (`INT_INBOUND_MESSAGES`, unique partner + event id, receipt = `Guid.CreateVersion7()`) → 202 `{receiptId}`; a resend (or a lost insert race) → 200 with the first receipt. No connector code runs in the request. The Gateway has no OpenAPI/Swagger in any environment, trusts `X-Forwarded-For` only from `ForwardedHeaders` networks and refuses to start outside Development without them. Partners never get the Gateway's errors' detail.
- **Partners and keys** (`INT_PARTNERS`, `INT_PARTNER_KEYS`, tables of I2): `Partner.Create/Update` validate the id, name, connector, allowed events and queries (each declared by the connector), IP list (≤ 50, valid entries) and rate limit (1–100000, default 600); new partners start disabled. Keys: `pk-` + 24 hex characters; secret = 32 random bytes, base64url, encrypted with `ISecretProtector` (cipher text, nonce and master key id are not audited); at most **two active** keys (409 `PartnerKey.TooManyActive`); revoke is final (409 when revoked already). Management API (Integration.Api): `GET /integration/partners`, `GET /{id}` (ETag; keys without secrets), `PUT /{id}` (201 create / 200 update, `If-Match` on update; `Integration.Connections.Manage`), `POST /{id}/enable|disable` (`If-Match` + `Idempotency-Key`), `POST /{id}/keys` (`Integration.Secrets.Manage`, 201, the secret in this answer only, `Cache-Control: no-store`) and `POST /{id}/keys/{keyId}/revoke` (`Integration.Secrets.Manage`, `Idempotency-Key`). Every change is audited (partners and keys are auditable entities). The development seed (`Integration:Seed:Partners`) creates partner `mockpartner` (enabled, event `party-verification.revoked`, query `customer-status`) with key `pk-mockpartner-dev` / `mock-partner-webhook-dev-secret`.
- **Inbound pump** (`Integration.Worker`): `InboundPump` polls every `Integration:Inbound:PollInterval` (1 s); one batch (`BatchSize` 20) is one transaction: `SELECT RECEIPT_ID … WHERE STATE = 'Received' ORDER BY RECEIVED_AT_UTC FOR UPDATE SKIP LOCKED`, so every worker pod can run it. `InboundMapper` finds the partner, its connector (which must declare the event), the keyed `IInboundEventHandler` and the connector's first connection (settings and secrets), and calls `MapAsync` with the receipt id as idempotency key and a timeout (`MapTimeout` 30 s). Success (a protobuf message of a capability the connector serves) → `IntegrationInboundEvent` (receipt, partner, event type, event id, capability, message type, protobuf JSON payload, received at) enqueued through Integration's outbox to `integration.inbound.<capability>.v1` (key `partner:eventId`), state `Processed`, in the same save. Anything else → `Failed` with an error id and the detail (≤ 1000 characters), logged with the error id. One `INT_CALLS` row per attempt (`direction = InboundEvent`). States Received / Processed / Failed; replay: Failed → Received.
- **Inbound endpoints** (Integration.Api): `GET /integration/inbound` (filters `partner`, `eventType`, `state`, `eventId`; keyset cursor, newest first), `GET /integration/inbound/{receiptId}` (the body, masked with the connector's sensitive fields, only with `Integration.Payloads.View`), `POST /integration/inbound/{receiptId}/replay` (`Integration.Messages.Replay`, `Idempotency-Key`; 404 unknown, 409 `InboundMessage.State.Wrong` unless Failed), audited as a row of `INT_INBOUND_MESSAGE_ACTIONS`. Migration `InboundWebhooks`: `UPDATED_AT_UTC`, `CAPABILITY_ID`, `LAST_DETAIL` on `INT_INBOUND_MESSAGES` and the actions table.
- **Contracts and Kafka**: `PartyVerificationRevoked { tax_number, reason, occurred_at }` in `party_verification.proto` (`buf lint` / `buf format -d` clean); `Topics.PartyVerificationInbound`. `integration.inbound.party-verification.v1` (6 partitions) and its `.dlq` in `kafka-topics.yaml` and the compose `kafka-init`; ACLs: `integration-worker` writes the prefix `integration.inbound.`, `sales-api` reads the topic and writes its `.dlq`.
- **mockpartner connector**: `MockPartnerRevokedHandler` maps `{taxNumber, reason?, occurredAt?}` (number 3–30 letters, digits or `-`, upper-cased, spaces removed) to `PartyVerificationRevoked`; anything else is a mapping failure. The registry's start-up check now refuses a connector whose declared inbound event has no handler.
- **MockPartner app**: `POST /admin/send-webhook {taxNumber, reason?, eventId?, eventType?, keyId?, secret?, timestampOffsetSeconds?, tamperBody?}` signs and sends a revoked webhook to the Gateway (`MockPartner:Webhook:GatewayUrl`, default http://localhost:5083; key and secret of the dev seed) and returns `{eventId, status, response}`.
- **Client** (`Platform.Integration.Client`): `AddIntegrationInboundHandler<TEvent, THandler, TDbContext>(capabilityId)` runs an inbox consumer of `integration.inbound.<capability>.v1` (`Integration:Client:InboundTopicFormat`) in the service's consumer group that hands each event of the proto type to `IIntegrationInboundHandler<TEvent>` as `IntegrationInboundEvent<TEvent>`, then its `AfterSaveAsync`; unknown JSON fields are ignored.
- **Sales**: `PartyVerificationRevokedHandler` (registered with tax-number verification) marks every customer with the number `Revoked` (`Customer.RevokeTaxNumber`, no version bump), one `sales.customers` realtime change per customer (new topic, `Sales.Customers.View`), audit through the customer's auditable entity in the same save, and drops the customers' cache tags after it. The React customer list subscribes to `sales.customers` and refreshes by itself.
- **Docs and deploy**: `Platform/Integration/docs/PARTNER-GUIDE.md` (signing, headers, answers, retries, curl and C#); Gateway Helm values: own host with TLS (`force-ssl-redirect`), `proxy-body-size: 256k`, edge `limit-rps` / `limit-connections`, `Integration:Gateway:*`, `ForwardedHeaders:KnownNetworks`; worker values `Integration:Inbound:*`; compose: mockpartner sends to `http://integration-gateway:8080`.

**Exit checks**

Live (`Integration.IntegrationTests`, `COMPANY_INTEGRATION_LIVE_TESTS=1`; `InboundLiveTests`: a real Gateway host and a real Worker host built from the same registrations as their `Program`s, the management API, Oracle `INTEGRATION`, Kafka and Redis, the real MockPartner app in memory sending through `/admin/send-webhook`; each test on an inbound topic of its own), **8/8**:

| Case | Result |
|---|---|
| Signed webhook | 202 with a receipt; worker → `Processed` (capability `party-verification`, 1 attempt); one `IntegrationInboundEvent` on the topic with the mapped `PartyVerificationRevoked`; the stored body masked (only the last 4 characters of the tax number) |
| Same event id again | 202 then 200 with the same receipt; one event published |
| Refusals | wrong secret, body changed after signing, timestamp 6 min old, 6 min ahead, unknown key, event the partner may not send, no signature at all: each a bare 401, nothing stored |
| Disabled partner | 401; enabled again → 202 |
| Keys | a new key works at once, its secret never in a read; a third active key → 409; after revoke → 401 (the seed key still 202) |
| Limits | 257 KB → 413; signed but no `X-Partner-Event-Id` → 400 |
| Mapping failure → replay | `Failed` with an error id and the detail, nothing published; replay without `Idempotency-Key` → 400; after the fix, replay → `Processed` (attempt 2), one event; replay again → 409; unknown receipt → 404 |
| **Exit: revoke in Sales** | Sales' consumer (Sales.Infrastructure's registrations, SALES schema) on the run's topic: both customers with the number `Revoked` within 2 s of the 202 (1.6 s and 1.9 s in two runs), a customer with another number still `Verified`, one `sales.customers` realtime change per revoked customer |

**Compose** (`docker-compose.multipod.yml`, Production settings, rebuilt from this branch: `integration-gateway`, `integration-worker` ×2, `integration-api` ×2, `sales-api` ×3, `mockpartner`; topic `integration.inbound.party-verification.v1` created on the local Kafka; two customers added to `SALES.CUSTOMERS`, A with `RVCOMPOSE5001`, B with `RVCOMPOSE5002`, both Verified): `POST http://mockpartner:8080/admin/send-webhook {"taxNumber":"rvcompose5001","eventId":"i5-compose-exit-1"}` → the Gateway answered **202** with receipt `01a2678e-7f95-…`; worker 2 mapped it and its outbox published the `IntegrationInboundEvent` (key `mockpartner:i5-compose-exit-1`) about 1 s later; Sales pod 2 logged "1 customers marked Revoked"; customer A **`Revoked`**, B still `Verified`; Sales' outbox published the `sales.customers` realtime change and the audit entry (`Customer` "ZZI5 Compose A", `TaxNumberStatus` Verified → Revoked, actor System). The same event id again → **200** with the same receipt; a wrong secret → bare **401** (the Gateway logged `BadSignature` with the forwarded address).

**Tests:** `dotnet build Company.sln` 0 warnings, 0 errors; `dotnet test Company.sln` (39 projects) **1,051 passed, 41 skipped, 0 failed** (skipped = live tests without their variable); `Integration.IntegrationTests` with the variable **35/35** (the compose workers stopped meanwhile). New: `WebhookAuthenticatorTests` 13 (each check and its order on a fixed clock, the ±5 min edges, rate limit, IP list, signature format), `PartnerTests` 14 (partner validation, enable, IP list and CIDR, key active / revoke, inbound states and replay), `MockPartnerRevokedHandlerTests` 9, `InboundClientTests` 3 (dispatch with after-save, unknown JSON fields ignored, other types skipped, topic), `PartyVerificationRevokedHandlerTests` 3 (Sales), a registry test for a missing inbound handler, `InboundLiveTests` 8; the architecture rule for create endpoints lists the key create as exempt. Frontend: `typecheck` and `lint` clean, `vitest` **180/180**. `buf lint` / `buf format -d` clean. Found and fixed on the way: `PartnerKey.SecretKeyId` was named like a secret and stopped the audit capture (now not audited), and the client parsed inbound JSON with the binary parser's unknown-field option (an added field would have failed every event).

**Deviations from the plan**

- `POST /integration/partners/{id}/keys` takes no `Idempotency-Key`: BB.Web's idempotency filter keeps the first answer for 24 h, and this answer holds the secret. A retried create makes a second key (the two-active limit bounds it); the architecture rule lists it as the one exempt create endpoint.
- The pump has no lease columns: a batch is mapped inside its `SKIP LOCKED` transaction (mapping is local and bounded by `MapTimeout`), so a crashed pod's rows are simply unlocked.
- The mapping uses the connector's first connection (by id) for settings and secrets; partners are not tied to a connection yet.
- Partner key lookups are cached in each pod's memory only (never in Redis, the secret is decrypted); a revoke reaches every pod through the tag invalidation.
- Rate limits are per partner per Gateway pod (as §15); Helm adds a coarse per-IP limit at the ingress.
- The start-up check of inbound **query** handlers comes with I6.

**Left / caveats**

- The browser part of the exit (the customer shows `Revoked` in the UI) needs the user's sign-in, like I3's and I4's browser checks: pending. Below the UI it is covered by the live exit test, the compose run, `PartyVerificationRevokedHandlerTests` and the realtime wiring.
- The compose workers and the live tests share `INT_INBOUND_MESSAGES` (as `INT_ASYNC_REQUESTS`): with I5 images the compose workers would map the live tests' rows and publish them on the real topic; stop them while the live tests run.
- No dashboard or alert for Failed inbound messages yet (I8); `integration_inbound_total` and the logs carry them.

### Phase I6: Inbound queries (§9, §16.4)
- Gateway query endpoint, `IInboundQueryHandler`, Sales gRPC `SalesInternal/GetCustomerStatusByTaxNumber` (`sales.internal.v1`).
- Tests: signed query answered; deadline propagated from the Gateway to Sales; Sales down → 503; scope missing → refused; BFF has no route or cluster to a gRPC port.
- **Exit:** the mock partner reads a customer's status through the Gateway only.

#### As built (phase I6, 2026-12-12)

**Built**

- **Sales.** `sales.internal.v1.SalesInternal/GetCustomerStatusByTaxNumber` (`NO_SIDE_EFFECTS`; `GetCustomerStatusByTaxNumberRequest{tax_number}` → `GetCustomerStatusByTaxNumberResponse{exists, status}`, enum `TaxNumberStatus` with `TAX_NUMBER_STATUS_UNSPECIFIED` = none), served by `SalesInternalGrpcService` on the gRPC port with `RequireServiceCaller("sales.internal")` like `Ping`; `buf lint` / `buf format -d` clean, additions only. `GetTaxNumberStatusQueryHandler` (Sales.Application) normalises the number as Create/Update store it (invalid → validation error → `INVALID_ARGUMENT`) and reads `ICustomerReadStore.GetTaxNumberStatusesAsync` (only the status column, `IX_CUSTOMERS_TAX_NUMBER`, never cached so a revoke shows at once); with several customers Verified wins over Revoked over Unverified. Nothing else about customers is in the answer.
- **SDK port** (`Integration.Connectors.Abstractions/Internal/ICustomerDirectory`): `GetStatusByTaxNumberAsync(taxNumber, deadline)` → `ConnectorResult<CustomerTaxNumberStatus>` (Invalid when Sales refuses the number, TransientFailure when Sales cannot answer, PermanentFailure when Sales refuses the Gateway). Connectors stay free of gRPC, tokens and addresses (the I2 architecture rule). Implemented in `Integration.Infrastructure/Inbound/Queries/SalesCustomerDirectory` over BB.Grpc (`AddPlatformGrpcClient<SalesInternalClient>("sales", "sales", "sales.internal")`: `dns:///` round-robin over every Sales pod, the Gateway's own service token, the partner's deadline passed as the call's deadline); Integration.Api and the Worker register `NoCustomerDirectory` (always PermanentFailure).
- **mockpartner** `customer-status` (`MockPartnerCustomerStatusHandler`): only `taxNumber` (3–30 letters, digits or `-`, spaces removed, upper-cased; any other parameter refused) → `{ "exists": bool, "status": "verified" | "unverified" | "revoked" | null }`. The registry's start-up check now refuses a connector whose declared inbound query has no handler.
- **Gateway** (`PartnerQueryEndpoints`, `InboundQueryRunner`): `GET /partners/v1/queries/{queryName}` with `X-Partner-Key`, `X-Partner-Timestamp`, `X-Partner-Signature`; the signed message is `timestamp + "." + METHOD + path + query` exactly as sent (`WebhookSignature.QueryMessage`; the raw request target). `WebhookAuthenticator` takes a kind (event or query) and runs the I5 checks in the same order; a query the partner may not ask (or its connector does not declare) is checked **after** the signature and answered **403** (unsigned callers get a bare 401 and learn nothing). Then: a parameter given twice → 400; the connector's handler with the connector's connection (settings and secrets, as the inbound mapper) and a budget of `Integration:Gateway:QueryTimeout` (5 s, also the internal call's deadline). Answers: 200 with the handler's JSON; Invalid → 400 with the connector's reason; Rejected → 422; NotConfigured / Unavailable / Timeout → **503** with an `errorId` and no reason; path + query over `MaxQueryLength` (2,048) → 414; rate limit → 429 (shared with webhooks). One `INT_CALLS` row per query (direction `InboundQuery`, caller = partner, error id, trace id; parameters and answer masked at the `Masked` level), `integration_calls_total{direction="InboundQuery"}`, `integration_inbound_total{event=<query>,outcome}` and one log line (events 52, 70–73).
- **MockPartner app**: `GET /admin/query-customer?taxNumber=` (options `queryName`, `keyId`, `secret`, `timestampOffsetSeconds`, `tamper`) signs and sends the query to the Gateway and returns `{url, status, answer, text, durationMs}`.
- **Config and deploy**: Gateway `ServiceClient` (`integration-gateway`; dev secret `integration-gateway-dev-secret`), `Authentication:Authority`, `Grpc:Clients:sales:Address` (dev `http://localhost:5086`, default `dns:///sales-api-grpc:8081`), `Integration:Gateway:QueryTimeout`; Helm `values.gateway.yaml` and compose `integration-gateway` the same (`dns:///sales-api:8081`). Identity's machine client `integration-gateway` already had the scope `sales.internal` (I1). Partner guide §7 (request, `customer-status`, signing with curl and C#, answers, retries), HOW-TO-RUN and `backend/README.md`.

**Exit checks**

Live (`Integration.IntegrationTests`, `COMPANY_INTEGRATION_LIVE_TESTS=1`, compose workers stopped meanwhile; `QueryLiveTests`, 5 new, **40/40** with the earlier ones): the real MockPartner app → a real Gateway host (its Program's registrations) → Sales' **real** `SalesInternalGrpcService` (Sales.Application + Sales.Infrastructure's read store on the SALES schema) served by BB.Grpc on a Kestrel h2c port; only the service token is a test one, and a recording interceptor on the Sales side sees caller, deadline and cancellation.

| Case | Result |
|---|---|
| **Exit** | three customers' numbers asked through `/admin/query-customer`: a verified one (sent in lower case with spaces) → 200 `{"exists":true,"status":"verified"}`, a revoked one → `revoked`, an unknown one → `{"exists":false,"status":null}`; the answers have exactly these two properties; Sales got 3 calls, each from `integration-gateway`; 3 `InboundQuery` rows (17–130 ms) |
| Refusals | wrong secret, query changed after signing, timestamp 6 min old / ahead, unknown key, a not-allowed query with a wrong secret → 401 without detail; a not-allowed query signed correctly → 403; tax number `x` → 400; no partner headers → 401; Sales called 0 times |
| Deadline | Sales saw **4,998 ms** left of the 5 s budget; with Sales made slow (12 s) the partner got **503 after 5.1 s**, Sales' call was **cancelled after 5.0 s**, the row is `Timeout` with the 503's error id |
| Sales down | 503 with an error id and no reason; the row `Unavailable` ("Sales did not answer: Unavailable.") in 4.2 s (on Windows each refused localhost connection takes about 2 s, so the client's retries used most of the budget; the partner saw 6.2 s including the fresh host's warm-up) |
| Scope missing | the Gateway's token with `integration.invoke` instead of `sales.internal` → Sales `PERMISSION_DENIED` before the service runs → partner 503; the row's detail names the scope; back to `sales.internal` → 200 |

**Compose** (`docker-compose.multipod.yml`, Production settings, real Identity tokens; `integration-gateway`, `sales-api` ×3 and `mockpartner` rebuilt from this branch): `GET http://mockpartner:8080/admin/query-customer?taxNumber=…` → `RVCOMPOSE5001` → `{"exists":true,"status":"revoked"}` (revoked by I5's compose run), `rvcompose5002` → `verified`, `NOSUCH6006` → `{"exists":false,"status":null}`; the first query took 4.1 s (the Gateway's first service token, Sales' first key download and connections), later ones 14–15 ms at the Gateway. **Spread:** 300 queries → each Sales pod's `grpc_server_calls_total` for `GetCustomerStatusByTaxNumber` grew by exactly **100 / 100 / 100** (33.3 % each), 300 × 200. Wrong secret → 401, `customer-orders` → 403.

**Tests:** `dotnet build Company.sln` 0 warnings, 0 errors; `dotnet test Company.sln` 39 assemblies, **1,123 tests: 1,077 passed, 46 skipped (the live and opt-in ones), 0 failed**; the Integration live suite alone (`COMPANY_INTEGRATION_LIVE_TESTS=1`) **40/40**. New: `QueryLiveTests` 5, `WebhookAuthenticatorTests` +5 (query accepted, changed query string / wrong secret, 403 after and 401 before the signature, event vs query names, the query message), `ConnectorRegistryTests` +1 (missing query handler), `MockPartnerCustomerStatusHandlerTests` 10 cases, `TaxNumberStatusQueryTests` (Sales) 9 cases, `GrpcRulesTests` +1 (no gRPC address in Web.Bff's compose service or Helm values; Integration.Api's local gRPC port 5084 is among the checked ports). `buf lint` / `buf format -d` clean; `helm template` of the Gateway renders the new settings.

**Deviations from the plan**

- The connector does not call Sales' gRPC API itself: connectors may reference only the SDK and the contracts (I2 rule), so the SDK has a port per internal API (`ICustomerDirectory`) and the Gateway implements it over BB.Grpc. `Integration.Infrastructure` now references `Sales.Contracts` and `BB.Grpc`.
- A signed query the partner may not ask is **403**, not a bare 401 (the plan lists "401/403"); it is checked after the signature.
- Sales refusing the number (`INVALID_ARGUMENT`) reaches the partner as 400 with the connector's reason; a `Rejected` answer would be 422 (no connector uses it yet).
- The query budget is one setting for the Gateway (`QueryTimeout`), not per query or per partner.

**Left / caveats**

- The first query after a Gateway or Sales start took 4.1 s in compose, close to the 5 s budget (token request to Identity, Sales' JWKS download, Oracle connections). Warming the Gateway's service token at start would take most of it away.
- Queries share the partner's per-pod rate limit with webhooks; answers are not cached (on purpose: a revoke shows at once).
- The handler uses the connector's first connection, as the inbound mapper (partners are not tied to a connection yet).
- In a real environment the Gateway's secret must hold `Authentication__Authority` and `ServiceClient__ClientSecret`, and Identity's `MachineClients` must list `integration-gateway` with `sales.internal` (only Development and compose have it).
- The compose workers were stopped while the live tests ran and started again; `integration-gateway`, `sales-api` ×3 and `mockpartner` now run this branch's images.

### Phase I7: Management API completion and Web.Bff (§11, §12)
- Overview endpoint, partner management endpoints, every remaining route of §11, OpenAPI with strict typing, BFF routes and Swagger entry.
- **Exit:** every §11 route verified through the BFF with a signed-in admin and with a View-only user.

#### As built (phase I7, 2026-12-12)

**Built**

- **`GET /integration/overview`** (View or Manage; `OverviewEndpoints`, `GetOverviewQueryHandler`, `OverviewReadStore`): `OverviewDto{generatedAtUtc, connections[], totals}`. Per connection (`ConnectionOverviewDto`): id, name, connector id and name, enabled, bound capabilities, `health` (enum `Healthy` / `Degraded` / `Failing` / `Unknown` / `Disabled`), `lastTest` (outcome, time, call id, error id of the newest `Test` row), last call time and outcome, `circuitOpen` and `lastCircuitOpenAtUtc`, `calls24h` and `failures24h` (failure = `Unavailable` or `Timeout`; business answers such as `Rejected` are not), async `WaitingRetry` / `Paused` / `Failed` counts of its requests, `inboundFailed` (failed messages of its connector's partners), `badges` (`disabled`, `circuitOpen`, `notBound`) and `actions` (`enable`/`disable`, `test` with Manage). `totals`: async `Pending` / `WaitingRetry` / `Paused` / `Failed` and inbound `Received` / `Failed`, connection or not. Health: disabled → `Disabled`; circuit open → `Failing`; else the newest of the last call and the last test decides (`Failing` when it failed, `Unknown` when there is none), and failures in 24 h make a working connection `Degraded`.
- **Circuit state across pods** without metrics or a new table: a call refused by an open circuit writes an `Unavailable` row whose detail starts with "The circuit of " (both invokers, I3/I4). The overview reads, per connection, the newest such row; the circuit counts as open while it is newer than the last success and younger than the connection's longest `breakerBreakSeconds` (default 15 s). Queries per connection use `IX_INT_CALLS_CONNECTION_AT`; one grouped count each for async requests and inbound messages.
- **`GET /integration/callers`** (View or Manage; `ListCallersQueryHandler`): `Integration:Callers` as read now (it reloads), sorted, each `CallerDto{clientId, capabilities, unknownCapabilities, resultsTopic, actions: []}`; `unknownCapabilities` are configured ids the contract does not have (a typo means the caller is refused). Read-only (§19).
- **`actions` on every DTO the UI acts on** (`Features/Access/IntegrationAccess` + `IntegrationActions`, from `IntegrationPermissions.IntegrationAccessOf`): connections (unchanged from I2), overview cards, bindings (`edit` with Manage), partners (`enable`/`disable` and `edit` with Manage, `createKey` with ManageSecrets while fewer than `PartnerErrors.MaxActiveKeys` keys are active), partner keys (`revoke` with ManageSecrets until revoked), async requests (`replay` when Failed, `cancel` when Pending / WaitingRetry / Paused, both with Replay; `viewPayloads` with ViewPayloads), inbound messages (`replay` when Failed with Replay; `viewPayloads`). Lists and details alike, and the answers of `PUT` partner / binding. The connector catalog and the calls log have no actions (nothing to do on them; call details already say `payloadsVisible`). The server still checks every change itself.
- **OpenAPI**: one document per service at `/openapi/v1.json`, public, through Web.Bff at `/api/integration/openapi/v1.json` with the server URL `…/api` (the paths are `/integration/...`). 31 operations, each with an `operationId`; every success answer except 204 has a JSON schema; `actions` is `required` (`[Required]`); numbers strict (`JsonNumberHandling.Strict`: `integer`, never "integer or string"); enums as strings. orval 8.52 generates a client from the compose gateway's document (50 models, 16 query hooks, `actions: string[]` required, `ConnectionHealth` a string union). `frontend/orval.config.ts`: `service()` takes a base path, and a commented `integration` entry with `''` (the paths already start with `/integration`); I8 enables it.
- **Web.Bff** (`appsettings.json`): routes `integration` (`/api/integration/{**catch-all}`, policy default, `PathRemovePrefix /api`, `X-Forwarded-Prefix /api`), `integration-openapi` (anonymous, `PathRemovePrefix /api/integration`, prefix `/api` so the document's server URL plus its paths is the gateway route), `integration-swagger` (anonymous, `PathRemovePrefix /api/integration`); cluster `integration` → `http://integration-api:8080/` (Development `http://localhost:5081/`). Response headers `X-Gateway` / `X-Upstream-Service` like the other services. "Integration" in the gateway's Swagger UI (`/swagger`, Development).
- **Gateway warm-up** (`Inbound/Queries/ServiceTokenWarmUp`, a hosted service of `AddIntegrationGateway`): gets the `sales` / `sales.internal` service token right after start; when Identity cannot answer it tries again after 2, 5 and 15 s, then leaves it to the first query; never holds up or fails the start (log events 1 and 2).
- **Live test hygiene** (`Live/LiveOutbox`): before a live run deletes its own Kafka topics it waits up to 15 s for its outbox rows to go out and marks the rest processed. Found in this phase: a row left for a deleted run topic blocked the whole shared `INTEGRATION` outbox (the publisher keeps the per-key order and stops at the first row it cannot send: "Local: Unknown topic"), so 10 later live tests timed out. The 57 leftover test rows (topics `it.*`) were marked processed with the `INTEGRATION` account; the audit rows behind them then went out.

**Exit checks**

The signed-in browser check needs the user's sign-in (the seed `admin` password was changed on the shared `IDENTITY` schema; nothing was tried or reset), and `admin`'s Platform Administrator role has no `Integration.*` permission anyway: a role with them must be created and assigned. Pending. Verified instead, with every route through Web.Bff's own route table:

| Check | Result |
|---|---|
| **Every §11 route, admin and View-only** (`ManagementThroughBffLiveTests`, live: Web.Bff's integration routes and cluster read from its `appsettings.json`, YARP in front of a real Integration.Api on the local Oracle; the test user's permissions narrowed per request) | 15 read routes (overview, connectors, connections, connection, effective, bindings, callers, calls, async requests, inbound, partners, and the details of the first call, request, message and partner): 200 for both; the View-only user gets **no `actions` anywhere** and no bodies (`payloadsVisible` false), the admin gets `test` on the mockpartner card, `edit` on every binding and bodies. 16 change routes (settings, policy, secret, enable, disable, test, binding, re-encrypt, async replay and cancel, inbound replay, partner put / enable / disable / keys / revoke): **403 for the View-only user**; for the admin each reached its handler (404 / 400 / 412 problem from the service on targets that do not exist, so nothing shared changed) |
| No token / no permission | 401 from the gateway (service not called); a user without an Integration permission → 403 |
| OpenAPI | one public document, 31 operations, all typed (see above) |
| **Web.Bff.Tests** `IntegrationRouteTests` (9) | `/api/integration/connections?pageSize=5` → service `/integration/connections?pageSize=5` with the token, `X-Forwarded-Prefix /api`, `X-Upstream-Service integration`; overview / callers / partners without a token → 401, service not called; document and Swagger UI public (`/openapi/v1.json`, `/swagger/index.html` on the service; server URL `/api`, path `/integration/overview`); `/integration.v1.PartyVerification/Verify`, `/sales.internal.v1.SalesInternal/…` and `/api/integration.v1.…` match no route (404, service not called) |
| Architecture | `GrpcRulesTests.Web_Bff_routes_match_no_gRPC_path_and_integration_goes_to_its_HTTP_port`: every route's first segment is literal and has no dot (no root catch-all, so no `/package.Service/Method`), the three integration routes exist, the cluster is `integration-api:8080` / local 5081 and neither is a gRPC port |
| **Compose** (nginx :5180 → Web.Bff ×3 → `integration-api` ×2, all rebuilt from this branch, Production settings) | `GET /api/integration/openapi/v1.json` → 200 without a token, `X-Upstream-Service: integration`, server `http://localhost:5180/api`, 31 operations; `/api/integration/overview`, `/callers`, `/connections` without a token → 401; a gRPC path → 405 from nginx (never reaches Web.Bff). Swagger UI answers 401 there, as Sales' does: services serve it only in Development |
| **Warm-up** (compose, Gateway restarted) | "Service token for sales obtained at start (attempt 1)" within a second of start; the first partner query after it took **0.74 s** (I6: 4.1 s), the next ones 65 and 34 ms |

**Tests:** `dotnet build Company.sln` 0 warnings, 0 errors; `dotnet test Company.sln` 39 assemblies, **1,155 tests: 1,103 passed, 50 skipped (live and opt-in), 2 failed under load** and passed alone: `ServiceTokenProviderTests.A_failed_renewal_keeps_the_still_valid_token_and_is_retried_later` (1/1 alone) and `BB.Grpc.Tests.ClientTests.Idempotent_calls_do_not_fail_when_a_pod_stops_under_load` (one `DeadlineExceeded`; 3 of 4 alone; BB.Grpc and BB.Security are unchanged in this phase). Integration live suite alone (`COMPANY_INTEGRATION_LIVE_TESTS=1`, compose workers stopped meanwhile) **44/44**. New: `ManagementActionsTests` 18 (actions per state and permission, overview health / badges / circuit window, callers, warm-up retry and give-up), `IntegrationRouteTests` 9, `ManagementThroughBffLiveTests` 4, `GrpcRulesTests` +1. Frontend: eslint and `tsc` clean for `orval.config.ts`.

**Deviations from the plan**

- The circuit state on the overview comes from the calls log of every pod (the refused-by-circuit rows), not from metrics: no Prometheus dependency in the API. It is approximate: a circuit that opened on one pod shows for the break time after the last refused call, and a pod whose circuit is open but gets no traffic is not seen.
- `integration-swagger` is in `appsettings.json` like every service's swagger route, not only in Development; the service serves Swagger UI only in Development, so elsewhere it answers 401 or 404.
- §11 lists key revocation as `DELETE …/keys/{keyId}`; it is `POST …/keys/{keyId}/revoke` since I5 (unchanged).
- The connector catalog and the calls log carry no `actions` (read-only).

**Left / caveats**

- Signed-in check through the browser, with a real admin and a real View-only user: needs the user's sign-in and a role with the `Integration.*` permissions (Administration → Roles). Below the UI the same matrix is covered by `ManagementThroughBffLiveTests`.
- A row for a deleted Kafka topic stops a service's whole outbox (BB.Messaging keeps order and retries forever). Live runs no longer leave such rows, but in production a removed topic would do the same; a dead-letter step after N attempts belongs in BB.Messaging (not changed here).
- `BB.Grpc.Tests.ClientTests.Idempotent_calls_do_not_fail_when_a_pod_stops_under_load` is flaky on this machine (about one run in four gets a `DeadlineExceeded`).
- The compose stack now runs this branch's `integration-api` ×2, `integration-worker` ×2, `integration-gateway` and `web-bff` ×3.

### Phase I8: Frontend Integrations module (§13)
- Every screen of §13, en/ar, tests.
- **Exit:** in the browser: disable a connection → creating a customer with a tax number shows "unavailable"; enable → works; break the mock partner → circuit open on the overview; failed CRM request → replay → succeeded; create a partner key → webhook accepted; revoke → refused.

#### As built (phase I8, 2026-12-12)

**Built**

- **Module `frontend/src/modules/integrations`** (plop `generate:module` + `generate:feature`), registered in `app/modules.ts` after Audit (the Jobs module is not on this branch), sidebar section `common:nav.administration`. Nav: Integrations, Capabilities, Calls log, Async requests, Inbound messages, Partners; every route needs `Integration.Connections.View` or `.Manage` (`permissions.ts` mirrors `IntegrationPermissions`).
- **Client**: orval project `integration` enabled in `orval.config.ts`, generated from `/api/integration/openapi/v1.json` through Web.Bff (`src/shared/api/generated/integration`, 30 paths). Feature `api/` hooks only; types elsewhere.
- **Routes (§13)**: `/integrations` (overview), `/integrations/connections/:id` (tabs Settings, Secrets, Policies, Bindings, Activity; the tab is in `?tab=`), `/integrations/capabilities` (bindings + callers), `/integrations/activity` (calls log), `/integrations/requests`, `/integrations/inbound`, `/integrations/partners`, `/integrations/partners/:id`.
- **Overview**: a card per connection with health, 24 h calls / failures, async waiting / failed, inbound failed, last call, and the `disabled` / `circuitOpen` / `notBound` badges; queue totals above. The enabled switch and "Test connection" appear only when the card's `actions` have `enable`/`disable` and `test`. The overview DTO has no version, so the switch reads `GET connections/{id}` first and sends that version in `If-Match` (backend unchanged).
- **Connection page**: header with Enable / Disable (disable asks first) and Test (outcome, duration, error id with copy). *Settings*: a form generated from the connector's JSON Schema (`lib/schemaForm.ts`: string, `format: uri`, integer, number, boolean, `enum`, nullable types, min/max length and value, `pattern`, `required`; any other shape is a JSON textarea), plus display name and calls log level; read-only without `editSettings`; a 400 shows the server's messages. *Secrets*: name, set or not and since when, Set / Replace in a password field; a value is never shown or read back. *Policies*: per operation, "Default" chip, an edit dialog with the API's ranges (`ordered` for async operations). *Bindings*: the capabilities of the connector and whether they use this connection. *Activity*: the connection's calls.
- **Capabilities**: each capability, its connection (link), operations with mode, "Change" (connection + on/off) when the binding allows `edit`; `If-Match` only when the binding has a version. Callers table read-only, unknown capability ids flagged.
- **Calls log**: filters in the URL (connection, direction, outcome, operation, caller, correlation id), cursor pages with "Load more", details dialog: outcome, times, attempt, vendor status, **error id and trace id with copy buttons**, correlation and request ids, and the masked request / response bodies only when the API says `payloadsVisible` (else a note).
- **Async requests**: filters (state, operation, caller, correlation id), Replay / Cancel per row and in the details dialog from `actions`; details show attempts (each a call with its error id), last error id, payload and result (masked, permission-gated), and link the correlation id to the calls log.
- **Inbound**: filters (partner, event, state, event id), Replay from `actions`, details with error id, trace id, receipt id and the masked body.
- **Partners**: list (state, active keys), "New partner" with Manage (id rule `^[a-z][a-z0-9.-]*$`, connector, name, allowed events / queries from the connector, IP list, rate limit), partner page with Edit, Enable / Disable and keys. **Create key** shows the secret once in a dialog with copy buttons and a warning; it lives only in that dialog's state (not the query cache, not the URL); the request has no `Idempotency-Key` on purpose (§11). Revoke asks first.
- **Request rules** (`shared/lib/requests.ts`, `shared/components/ActionError.tsx`): buttons only from the DTOs' `actions`; `If-Match: "<version>"` from the loaded record on settings, policies, secrets, connection and partner enable / disable, and on bindings / partner edits when a version exists; a **412** (or 409 `Concurrency.Conflict`) shows "Changed by someone else" with a Reload button that refetches. `Idempotency-Key` per user action through `useIdempotencyKeys` (same key while one action is retried, a new one after success) on enable / disable, test, replay, cancel, revoke.
- **Polling**: overview, lists, bindings and the open connection refetch every 10 s (React Query pauses while the tab is hidden); an async request's details poll every 3 s until Succeeded / Failed / Cancelled, an inbound message's until it leaves Received.
- **en/ar**: `locales/{en,ar}/integrations.json` (same keys, same interpolation variables, checked by script); ids, operations, URLs and bodies render `dir="ltr"` inside RTL pages.
- **Sales customers**: the table already showed the tax number with Verified / Not verified / Revoked; a **CRM id** column now shows `crmCustomerId`, or a dash titled "Not in the CRM yet (sent in the background)" (en/ar).
- **Mocks**: `src/test/msw/integrations/handlers.ts`, a stateful mock of the management API with the backend's rules (412 on a stale `If-Match`, 428 when a required one is missing, 400 without `Idempotency-Key`, state changes on enable / disable / replay / cancel / revoke / key creation) that records every request; tests use a fresh one each, and dev mode (`VITE_API_MOCKING=true`) spreads one into `handlers.ts`, whose dev user now has the five `Integration.*` permissions.

**Exit checks**

- Frontend: `npm run typecheck`, `npm run lint` (eslint + stylelint) and `npm run build` clean; `vitest run` **223/223 in 30 files** (180 in 23 files before I8): 42 new Integration tests in 7 files (overview 8, connection 9 incl. the schema form, capabilities 4, calls log 5, async requests 6, inbound 4, partners 6) and 1 new Sales test (Revoked chip + CRM id). The Integration suite passed 3 runs in a row.
- Backend untouched in I8 (no build or test run needed).
- **Dev app against the mocks** (Vite on port 5196 with `VITE_API_MOCKING=true`, signed in as the mock dev user, no real password involved), checked in the browser pane in Arabic / RTL: Administration shows the six entries; the overview card renders with totals; on the connection page Disable → confirm → the page shows "Enabled" → "Disabled" and the Enable button; back on the overview the card carries the Disabled badge; on the partner page "Create key" shows the one-time secret dialog with copy buttons. No console errors from the module (the only errors are the notification hub and BFF calls that have no mock).

**Pending the user's sign-in (live browser scenarios, not run)**

The seed `admin` password on the shared `IDENTITY` schema was changed; it was not reset or guessed. Before running: in Administration → Roles, give a role the five `Integration.*` permissions plus `Sales.Customers.Manage` and assign it to the signed-in user; the compose stack (`company-multipod-*`) runs this branch's Integration images and the mock partner.

1. **Disable → unavailable → enable.** Open `/integrations`, turn off the switch of the mock partner connection (it shows the Disabled badge). Open Sales → Customers → New customer with a tax number (e.g. `300123456700003`) → Save: the form says tax number verification is unavailable and nothing is saved. Turn the switch back on, save again: the customer is created with the Verified chip.
2. **Circuit open.** Put the mock partner in `all503` mode (`PUT /admin/mode {"mode":"all503"}` on `http://mockpartner:8080`, inside the compose network, e.g. through `docker compose exec`); create customers with tax numbers until the breaker opens (the policy's minimum calls); the overview card turns Failing with the **Circuit open** badge, and the calls log lists the `Unavailable` calls with error ids. Put the mode back with `{"mode":"normal"}`.
3. **Failed CRM request → replay → succeeded.** With the mock in `all503` mode, create a customer: the async request goes to WaitingRetry and, after its attempts, Failed (`/integrations/requests?state=Failed`; on a long policy, edit the CRM policy's max attempts to 1 first). Put the mode back, press **Replay**: the details dialog polls until Succeeded, and the customer row shows its **CRM id**.
4. **Partner key → webhook accepted; revoked → refused.** `/integrations/partners` → the mock partner (or New partner with `party.verification-revoked` allowed) → **Create key**, copy the key id and secret from the one-time dialog. Send a signed `party.verification-revoked` webhook for a customer's tax number with that key (as `backend/Platform/Integration/docs/PARTNER-GUIDE.md` describes, or through the mock's `/admin/send-webhook`): 202, `/integrations/inbound` lists it as Processed, and the customer's tax number shows **Revoked**. **Revoke** the key and send again: 401, nothing new in the inbound list.

**Left / caveats**

- The four scenarios above wait for the user's sign-in.
- The overview switch costs one extra `GET connections/{id}` (the overview DTO has no `version`); adding it to `ConnectionOverviewDto` would save that call.
- The secrets re-encryption endpoint (`POST secrets/re-encrypt`) has no button (not in §13).
- Polling uses React Query's default "pause while hidden"; there is no realtime push for these screens.

### Phase I9: Jobs, observability and many-pod verification (§10 retention, §15)
- Rebase on `main` with PR #9; purge jobs on `BB.Jobs` (`Integration.Worker` hosts them), metrics, Grafana row, alerts, log labels.
- Many-pod checks: compose ×2 per deployable; config change propagation; worker killed mid-attempt; gateway pod killed during webhooks (nothing lost or duplicated); Oracle stop/start; Integration.Api down while Sales serves users; the §5.3 load-balancing checks again **on Kubernetes** (kind or the test cluster), including a scale-out of `integration-api` and a rolling restart under load, with the per-pod Grafana panel as evidence.
- **Exit:** plan Status **Done**.

#### As built (phase I9, 2026-12-12)

**Rebase**

- `feature/integration-service` rebased onto `origin/main` @ `8910076` (PR #9, background jobs). Conflicts resolved keeping both sides: `Company.sln`, CI (`backend-oracle` + `protos` jobs), `LogFields`, the Helm chart (`terminationGracePeriodSeconds` = the chart's value + the gRPC drain delay when gRPC is on), Web.Bff settings and Swagger, `orval.config.ts`, `modules.ts` (Integrations after Background jobs), `HOW-TO-RUN.md`, the compose header. Fixes after the rebase in their own commit (`Integration service: fixes after rebasing on main (background jobs)`): Sales' Integration wiring moved out of `AddSalesPersistence` into `AddSalesIntegration` (Sales.Worker shares the persistence and must not need the Integration client), and the Web.Bff Helm values got the `integration` cluster override.

**Built**

- **Purge jobs** (`Integration.Worker`, `BB.Jobs` on the `INTEGRATION` schema, §10 retention):
  - `integration.calls.purge`, 02:45 UTC: `INT_CALLS` older than 30 days.
  - `integration.history.purge`, 03:00: `Succeeded` / `Failed` / `Cancelled` async requests (by `COMPLETED_AT_UTC`) and `Processed` / `Failed` inbound messages (by `UPDATED_AT_UTC`) older than 90 days, each batch with its `*_ACTIONS` rows in one transaction that checks the state again.
  - `integration.messaging.purge`, 03:15: sent outbox and handled inbox rows older than 7 days, through `IMessagePurge` (an addition: Integration has its own outbox and inbox).
  - `integration.jobs.history-purge`, and `integration.diagnostics.fail` in Development.
  - Every job: retries 3, timeout 1 h, never concurrent (`JOB_LOCK` rows seeded by the migration `AddJobHistory`), input `olderThanDays` / `batchSize` (1–3650 days, 1–10,000 rows) when run by hand, progress per batch.
  - The use cases live in `Integration.Application/Features/Maintenance`; the deletes are in `EfIntegrationRetention`.
  - `dotnet Integration.Worker.dll --migrate` applies the EF migrations and the `HF_*` tables (the Helm chart runs it as the worker release's migration Job; `values.worker.yaml`: 2 replicas, grace 45 s).
- **Job management**:
  - `Integration.Jobs.View` / `Integration.Jobs.Manage` are declared by Integration.Api (the worker publishes no manifest); the worker serves `/jobs/integration/*` with them and checks that every endpoint needs a permission.
  - Web.Bff: routes `jobs-integration`, `jobs-integration-openapi`, `jobs-integration-swagger`, cluster `integration-worker` (`:5082` locally, `http://integration-worker/` in Helm), and the `Jobs:Workers` overview entry, so Administration → Background jobs shows Integration.
  - The frontend's `integrations/permissions.ts` knows the two permissions; `kafka-users.yaml` lets integration-worker read `authz.effective-permissions.v1`.
- **Metrics (§15)**:
  - `integration_async_pending{operation,state}` (`Pending`, `WaitingRetry`, `Paused`, `Failed`; an operation seen once keeps reporting 0) and `integration_inbound_failed_current`, both from `IntegrationBacklogMonitor` (worker pods, every 30 s; two indexed counts).
  - The Grafana dashboard's **Integration** row: calls by outcome, failure ratio, p95 duration, **gRPC calls per answering pod**, circuit state, and async requests plus inbound failures.
  - The local Prometheus scrapes Integration's three hosts.
  - The `pod` caveat of I1: the scrape sets `pod`, so BB.Grpc's own `pod` arrives as `exported_pod` (the same pod in Kubernetes). The panel prefers `exported_pod` through `label_replace`, and the alert groups by both.
- **Alerts** (`alerts.yaml`, the `PrometheusRule`, METRICS.md):
  - `IntegrationCallFailureRate`: more than 20 % `Unavailable` / `Timeout` / `Forbidden` / `NotConfigured` for 10 min. `Rejected` and `Invalid` are answers, not failures.
  - `IntegrationCircuitOpen`: a circuit open for 5 min (an isolated one is not alerted).
  - `IntegrationAsyncRequestsFailed`: async requests in `Failed` (`> 0` for 5 min).
  - `IntegrationInboundFailed`: inbound messages in `Failed` (`> 0` for 5 min).
  - `GrpcPodImbalance`: a pod answering more than twice its peers' average for 15 min, on targets with more than 1 call/s.
  - promtool unit tests cover each alert, with negative cases (Rejected answers, an isolated circuit, an even spread, a single pod, a quiet target).
  - The architecture test that checks that every series used exists in the code now covers `integration_*` too.
- **Log labels**: already per §15 since I3–I5 (`labels.integration_connection`, `_operation`, `_call_id`, `_caller`, `_outcome`, plus the request or receipt id). The purge jobs log through BB.Jobs with `labels.job_run_id`.
- **gRPC calls survive a pod that goes away** (the flaky `Idempotent_calls_do_not_fail_when_a_pod_stops_under_load`, about 1 run in 4). The root cause, from a trace of the client's balancer logs:
  - Two calls picked the stopping pod in the ~3 ms before the round-robin picker dropped it. Its old HTTP/2 connection had received GOAWAY, so each call needed a new connection to a pod that was gone.
  - SocketsHttpHandler queues such requests behind one connect attempt at a time. A refused loopback connect takes ~2 s on Windows, and a node that drops SYNs takes the full connect timeout anywhere.
  - With `ConnectTimeout` 5 s equal to the call deadline of 5 s, the second queued call used 4 s before its first retry and ran out of deadline. Widening the timeout would have hidden this.
  - Fix in BB.Grpc:
    - `Grpc:Clients:<target>:ConnectTimeout`: default 1 s, or half of `Timeout` when that is shorter; validated at most half of `Timeout`.
    - `ConnectTimeoutHandler`: a connect timeout reaches gRPC as a connection failure over a `SocketException(TimedOut)`, so `UNAVAILABLE`, which is retried on another pod. Without it, SocketsHttpHandler's timeout is a `TaskCanceledException` that gRPC reports as `CANCELLED` (not retryable); a caller's own cancellation stays `CANCELLED`.
  - Proof: the test passed **20 runs in a row** (before the fix it failed 2 of 8), and the whole BB.Grpc suite passed 5 runs in a row (36 tests, 5 new).
  - **Later (2026-12-13): the real cause.** The test still failed now and then in CI (several `DEADLINE_EXCEEDED` at once, or one `UNAVAILABLE`), alone on the runner, so not for lack of CPU. Balancer and HTTP traces of failing runs (32 callers on Windows failed in each of 5 runs; Linux in a 4-CPU container) showed two client defects:
    - The stopping pod's sub-connection stays Ready while its old connection drains (Grpc.Net.Client tracks open streams, not GOAWAY), so round-robin keeps sending it calls. The calls picked in that window (here ~150 ms, in production until the old connection's last call ends) queue for a new connection, and SocketsHttpHandler fails one queued call per failed connect attempt: calls succeeded after 1.2, 2.1, 3.1 and 4.1 s, and the next ones ran out of their 5 s deadline together. A 1 s connect timeout only lowered the number of queued calls needed.
    - The retry of such a call is picked by the same round-robin, so on Linux, where the refusal is immediate, a call whose three attempts all landed on the stopping pod failed with `UNAVAILABLE` (32 callers in a 4-CPU Linux container: 47 of 200 runs).
  - Fix in BB.Grpc: `ConnectTimeoutHandler` bounds a call's wait for a connection by the connect timeout (it tells a queued call from one on the wire by whether the request body has started) and fails it over as `UNAVAILABLE`; `SkipRefusingRoundRobinBalancer` (policy `bb_round_robin`) skips a pod after its first failed connection until it has connected again. Neither the deadline nor the number of failures the test allows changed; the test now runs 32 callers, and a new test checks that a stopping pod with an open call gets at most one attempt after it refused.
  - Proof after the fix: the Timing tests passed 25 runs in a row on Windows; in two 4-CPU Linux containers (pinned and throttled) the load test passed 136 of 140 runs, and the 4 failures came in the two runs per container made while the whole solution's tests ran on the same host (the load test then took 25 s to 3 min instead of about 3 s, the overload the separate CI step avoids).
  - **Then (2026-12-13): the cause left in CI was in the test.** The test failed again in CI after that fix (several `DEADLINE_EXCEEDED` at once, the test taking 5 s). A traced reproduction on a CI runner failed in all 105 iterations: every one of the 32 callers was held 5 s at once, on the two healthy pods, not on the stopping one. Their HTTP/2 connections received nothing from 567 ms to 5.5 s, and the server-side requests for `http://identity.test/.well-known/openid-configuration`, started at 554–562 ms, failed at 5,567 ms. The test pods (one process) tried to discover the fake token authority on every call, because `TestTokens.AcceptTestTokens` set only `JwtBearerOptions.Configuration`, after JwtBearer's own post-configure had made a `ConfigurationManager` from the `Authority`. A lookup of `identity.test` usually failed in about a millisecond; one that ran into the runner's 5 s resolver timeout held every call until its deadline. The gRPC client was not involved.
    - Fix in the test: the pods use a `StaticConfigurationManager` with the test issuer and key; `ServerTests.No_authentication_scheme_of_a_test_pod_looks_up_the_authority` fails while any JWT scheme of a test pod could look up the authority; `.factory/rules-details/code/testing.md` §2 has the rule.
    - Proof: on a CI runner the Timing tests passed 20 runs in a row (7 s each, 12–24 s before) and the reproduction all 105 iterations (about 8,000 calls each instead of about 200); in a Linux container whose DNS never answers, the Timing tests passed 30 of 30 runs, while `main` without the fix failed 6 of 28 in each of 5 runs; on Windows they passed 25 of 25. The second CI runner had another CPU (AMD, the failing ones Intel); the container with the silent DNS shows the cause apart from the hardware.
- **Many-pod check script** `backend/multipod/integration-checks.sh` (checks: spread, scale, stop, rolling, apidown, webhooks, oracle) with two new probe modes in `Tests/Grpc.LoadBalancing.Probe`:
  - `integration-load`: Sales' Verify calls for a while, with per-second outcomes, the slowest call, and each pod's answered count from its `/metrics`;
  - `webhooks`: a partner that resends a failed webhook with the same event id.

**Exit checks**

- `dotnet build Company.sln`: 0 warnings, 0 errors.
- `dotnet test Company.sln`: 1,404 tests in 43 assemblies; 1,320 passed, 82 skipped (live tests without their switch), 2 failed:
  - `Platform.Integration.Client.Tests.Integration_down_is_unavailable_with_an_error_id` failed every time after the connect-timeout fix. Windows refuses a closed loopback port only after about 2 s, longer than the 1 s connect timeout, so the retries used up the 3 s deadline (Timeout instead of Unavailable). The test now sets `ConnectTimeout` 4 s / `Timeout` 8 s (Linux refuses at once); 44/44, 3 runs in a row.
  - `BB.Observability.Tests.Full_buffer_drops_new_lines_instead_of_waiting`: a timing flake under the full run's load (code untouched in I9); 79/79, 3 runs in a row alone.
- New or changed in I9: Integration.Worker.Tests 11 (new project), Integration.Application.Tests 149 (`RetentionTests`), BB.Grpc.Tests 36 (5 new), Solution.ArchitectureTests 116, Web.Bff.Tests 99 (jobs routes), promtool rule tests SUCCESS.
- **Live suite** (`COMPANY_INTEGRATION_LIVE_TESTS=1`, real Oracle / Kafka / Redis, compose workers stopped meanwhile): **46/46** in 1 min 46 s. Among them are the new `RetentionLiveTests` ("calls 5 deleted, 1 young kept; async requests 3 deleted, WaitingRetry and young kept; inbound 2 deleted, Received and young kept; actions 0 left") and `BacklogMetricsLiveTests` (Paused 1, Failed 1; inbound Failed 0 → 1).
- Frontend: `npm run typecheck` and eslint clean (only `integrations/permissions.ts` changed).

**Many-pod checks on compose** (`docker-compose.multipod.yml`, this branch's images, Production settings): integration-api ×3 (×2 before the scale-out), integration-worker ×2, integration-gateway ×2, sales-api ×3, and two callers with Sales' machine client calling `PartyVerification/Verify` through `Platform.Integration.Client`. The numbers are each Integration.Api pod's own `grpc_server_calls_total`.

| Check (§5.3, §15) | Target | Result |
|---|---|---|
| Spread: 3,000 calls from 2 callers | each pod 25–42 % | integration-api-1 995 (33.2 %), -2 1,010 (33.7 %), -3 995 (33.2 %); 0 failed — **pass** |
| Scale-out 2 → 3 under load (2 callers, 80 s, callers not restarted) | the new pod answers within 20 s | the new pod started listening at 02:29:08.7 and answered its first calls by 02:29:11.9 (3.2 s; 1 s resolution). Totals: 10,583 / 10,586 on the old pods, 5,287 on the new one; 26,957 calls, 0 failed — **pass** |
| One pod stopped (SIGTERM) under load | no failed call | 13,728 calls, 0 failed — **pass** |
| Rolling restart of the 3 pods under load (one every ~28 s, each back in ~9 s) | no failed call | 44,264 calls, 0 failed — **pass** |
| Integration.Api down (every pod stopped for 20 s) while Sales serves, 100 s of load | Sales keeps serving; Integration calls fail at once or at their deadline, never hang; they recover | Sales' own gRPC (Ping, a second caller) 20,778 calls, **0 failed**. Integration calls: 16,802 `Unavailable` and 24 `Timeout`, the slowest at 5.02 s (the 5 s deadline), most under 300 ms and under 50 ms once the client's circuit opened. Calls succeeded again 12 s after Integration listened (the breaker's 15 s break) — **pass** |
| 600 partner webhooks (4 at a time, 27 s), each Gateway pod killed (SIGKILL) in turn mid-run | nothing lost, nothing twice | kills at +4 s and +16 s of the run; 3 webhooks answered 5xx and were resent with the same event id; **600 rows, 600 distinct event ids, 600 Processed, 600 events published to Kafka** (the outbox) — **pass** |
| Oracle stopped for 30 s and started under load | calls fail no later than their deadline and recover | during the outage 74 of 28,610 calls ended `Timeout` at their 5 s deadline (none slower), a few still succeeded; full traffic 7 s after Oracle reported healthy — **pass** |

Config change propagation between the two API pods, and a worker killed mid-attempt, are proven by the live suite on the real Oracle, Kafka and Redis:

- `Enable_and_disable_on_one_instance_are_seen_by_the_other_within_about_a_second`: two Integration.Api hosts.
- `A_worker_killed_mid_attempt_is_taken_over_after_its_lease_and_the_change_happens_once`: the host is killed while the CRM is answering; another takes over after the 2-minute lease; the CRM applies the change once and answers the repeat from the Idempotency-Key.
- `Two_workers_share_the_requests_and_no_request_is_processed_twice`.

They ran again in I9 (see the test counts above). On compose these two need a management-API user token (config) or a connection pointed at the containers' mock partner (async), which the shared development data does not have.

**Kubernetes (§18 I9: "the §5.3 checks again on Kubernetes"): not run.**

- Neither kind nor helm is installed, kubectl has no context, and Docker Desktop's built-in Kubernetes is off.
- Installing kind (a download of the kind binary and its node image), pulling a k3s image, or turning on Docker Desktop's Kubernetes needs the user's go-ahead, so it waits for them. The compose numbers above are the evidence until then.
- Steps, once allowed:
  1. `kind create cluster`.
  2. `kind load docker-image company-multipod-integration-api company-multipod-grpc-probe`.
  3. Install `integration-api` with `deploy/helm/platform-service` and `Platform/Integration/deploy/helm/values.yaml` (images from step 2, `pullPolicy: Never`, Oracle / Redis / Kafka / Identity reachable from the cluster).
  4. Run two probe Jobs in `integration-load` mode with `Grpc__Clients__integration__Address=dns:///integration-api-grpc.<ns>.svc.cluster.local:8081`.
  5. During the load: `kubectl scale deploy/integration-api --replicas=3`, then `kubectl rollout restart deploy/integration-api`, and read the per-pod panel.
- One thing only Kubernetes can show: with every pod down, CoreDNS should answer the headless name with NXDOMAIN at once, so Docker's 5 s lookup (see apidown) should not occur.

**Left / caveats**

- The Kubernetes run above.
- In compose only: with every integration-api pod down, a lookup of the name takes 5.2 s (Docker forwards an unknown name to the host's resolver). Calls queued behind the re-resolution reach their deadline (Timeout) until the client's circuit breaker opens, which can take up to its 30 s window after much traffic.
- The client's breaker keeps answering `Unavailable` for its 15 s `BreakDuration` after Integration is back; that is by design.
- `Failed` async requests and inbound messages keep their alert on until an operator replays them; there is no "dismiss". Cancelling a `Failed` request is not allowed by the domain.
- **One undeliverable outbox message blocks the whole outbox** (BB.Messaging, all services): the publisher sends in order and retries the oldest message without limit. Found in I9: a result for a test caller whose results topic does not exist (`Local: Unknown topic`, left by a failed run of the retention live test, picked up by a compose worker) stopped every later Integration event, including the webhook checks' 1,500 events, for about 30 minutes (257 attempts). Deleting that row drained the backlog in 12 s. The test now schedules its kept request a day ahead and cleans up in `finally`, and the webhooks check now also requires the 600 events to be published. Fixing BB.Messaging itself (a dead-letter state after N attempts, or skipping a message whose topic is unknown, plus an alert on the oldest unsent message's age) is a follow-up for all services.
- On Windows, a caller whose Integration is not running locally now gets `Unavailable` after about 3.5 s (three 1 s connect timeouts) instead of about 2 s; Linux refuses at once.
- `BB.Observability`'s full-buffer test is timing-sensitive under a full parallel run.
- A sync call needs Oracle (Integration reads its connection, the calls log is written): with Oracle down, calls wait for their deadline instead of failing fast. An open-circuit-like fast path for "database unavailable" was not added.
- Unchanged from before: the four browser scenarios of I5/I7/I8 wait for the user's sign-in.

---

## 19. Still open

- Partner authentication with OAuth `client_credentials` and mTLS (D13).
- mTLS between services (in-cluster gRPC is cleartext h2c with bearer tokens, like today's HTTP) and a service mesh (Linkerd) if we ever want balancing, retries and mTLS outside the code (D23, D24).
- gRPC-Web or JSON transcoding for internal services: not needed; the browser stays on REST through the BFF.
- Vault or a cloud KMS for the master keys (D16).
- Several connections of one connector (two accounts of one vendor) and routing by rule (e.g. by country) instead of one binding per capability (D17).
- A shared (Redis) circuit breaker and distributed rate limits across pods (§15).
- Editing the callers list from the dashboard instead of config (§5).
- Polling connectors (vendor has no webhooks): a `BB.Jobs` recurring job per connector that pulls and feeds the inbound pump.
- File-based (SFTP) and SOAP connectors: possible with the same SDK; not needed yet.
- Moving the existing `IExchangeRateProvider` stub (MasterData ACL) to an Integration capability if exchange rates come from a vendor.
- The §5.3 load-balancing checks on Kubernetes (kind): waiting for the user to allow installing kind (I9, As built); compose evidence only so far.
- Failing fast when Integration's database is down (sync calls now wait for their deadline during an Oracle outage, I9).
- A way to dismiss a `Failed` async request or inbound message without replaying it (their alerts stay on until then).
- BB.Messaging: one undeliverable outbox message (e.g. an unknown topic) blocks every later message of the service; a dead-letter state after N attempts and an alert on the oldest unsent message (I9, As built).

---

## 20. Out of scope

- A low-code mapping or workflow designer (D5).
- Loading connectors at run time (plugins) (D5).
- Multi-tenancy (D17).
- A partner self-service portal.
- Real vendor connectors; the first real one is added after I9 with the same SDK and its own short plan.
