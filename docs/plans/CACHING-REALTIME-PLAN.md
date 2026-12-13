# Caching and Realtime Plan

| | |
|---|---|
| Status | **Done** (2026-12-09). C0–C6 done: plan, Redis + `BB.Redis`, `BB.Caching`, Notification realtime backend, frontend realtime client, Web.Bff and Identity on shared state, many-pod verification behind an nginx ingress (results in "As built (phase C6)"; follow-ups in §12) |
| Date | 2026-12-09 |
| Branch | `feature/caching-realtime` (from `main` @ `3913588`) |
| Scope | Redis in the architecture (`BB.Redis`), service-level caching (`BB.Caching`), realtime to clients through a new **Notification** platform service (SignalR + Redis backplane), the frontend realtime client, and moving `Web.Bff` / Identity per-pod state to Redis |
| Target | Kubernetes, **several pods** of every service, platform service and `Web.Bff` |
| Related | [PLATFORM-CHALLENGES.md](../reviews/readiness/PLATFORM-CHALLENGES.md) ("State inside a pod"), the implementation plan of Astra High Review Round 1 (in the repository's history at `a0b0f0e`, `docs/reviews/readiness/round-1/`) (phase 4: BFF keys and refresh; this plan uses Redis instead of the proposed Oracle `BFFSESSION` schema), [AUTH-PLAN.md](AUTH-PLAN.md), [LOGGING-PLAN.md](LOGGING-PLAN.md) |

The plan in one paragraph: a **Redis-compatible server** joins the platform in two roles: **Cache** (evictable, no
persistence) and **Coordination** (no eviction, persisted). Each service caches its own reads through
**`BB.Caching`** (the `HybridCache` API, implemented by FusionCache: memory L1 + Redis L2 + a backplane that keeps L1
coherent across pods) and invalidates by tag right after its own commit. Realtime lives in a new **Notification**
platform service: business services never reference SignalR. They write a thin "changed" message to their own outbox
(`notification.realtime.v1`), one consumer group in Notification forwards it to a SignalR group, and the **Redis
backplane** delivers it to every Notification pod and so to every connected client. The browser then invalidates the
matching React Query queries and refetches through the API (which answers from the cache). `Web.Bff` and Identity move
their per-pod state (Data Protection keys, refresh single-flight, rate-limit counters) to the Coordination Redis so they
can run on several pods.

---

## Contents

1. [Decisions](#1-decisions)
2. [Where we start from](#2-where-we-start-from)
3. [Architecture](#3-architecture)
4. [Redis: roles, configuration and BB.Redis](#4-redis-roles-configuration-and-bbredis)
5. [Caching: BB.Caching](#5-caching-bbcaching)
6. [Realtime: the Notification service](#6-realtime-the-notification-service)
7. [Frontend realtime client](#7-frontend-realtime-client)
8. [Web.Bff and Identity on shared state](#8-webbff-and-identity-on-shared-state)
9. [Many pods: rules and failure behaviour](#9-many-pods-rules-and-failure-behaviour)
10. [Security requirements](#10-security-requirements)
11. [Phases and deliverables](#11-phases-and-deliverables)
12. [Still open](#12-still-open)
13. [Out of scope](#13-out-of-scope)

---

## 1. Decisions

Agreed with the user on 2026-12-08 / 2026-12-09.

| # | Decision | Why |
|---|---|---|
| D1 | The **main cache lives inside each service** (around its read stores), not in the gateway. | The service enforces permissions (`RequirePermission`), knows exactly when its data changes (invalidate after commit), and service-to-service reads never pass through `Web.Bff`. A gateway cache would bypass the permission check. |
| D2 | Gateway output cache in `Web.Bff` is **not in v1**; later, opt-in per route, for shared lookup data only. | Only safe for responses identical for every allowed user, and it needs the route's permission declared again in the BFF. |
| D3 | `BB.Caching` exposes **Microsoft `HybridCache`** to code; the implementation is **FusionCache** (MIT) with the Redis L2 and the **Redis backplane**. | Plain `HybridCache` has no backplane: after a write on one pod, the L1 copies on the other pods stay stale until they expire. FusionCache also gives fail-safe (serve the last value when Redis or Oracle fails) and stampede protection. Code depends only on `HybridCache`, so the implementation can be swapped. |
| D4 | Realtime lives in a separate **`Platform/Notification`** service: the realtime + notification platform, away from the business services. | Long-lived connections scale differently from HTTP; a BFF deploy must not drop every connection; devices may later need a different auth and protocol. |
| D5 | Business services **never reference SignalR**. They publish thin realtime messages through their **outbox** to `notification.realtime.v1`; Notification consumes that one topic. | The message commits in the same transaction as the change; Notification does not need to know every service's integration events; a new service gets realtime without SignalR code. |
| D6 | Realtime messages are **thin** ("warehouse 42 changed, kind Updated"). The client invalidates and refetches through the API. | No data that needs a permission leaks through the hub; ordering problems disappear; cache and realtime work together. Fat payloads only later, for high-rate device data. |
| D7 | Between services, realtime **stays Kafka**. SignalR is only for clients (browsers, later devices). Redis pub/sub is never used for service-to-service events. | Kafka is durable and replayable; Redis pub/sub drops messages when nobody listens. |
| D8 | **WebSockets only** with `skipNegotiation` in the browser: **no sticky sessions**. | Kubernetes Services and ingresses balance per connection; negotiation + a second request could land on another pod. |
| D9 | Redis has **two roles**, two connection strings: `Redis:Cache` (evictable, no persistence) and `Redis:Coordination` (`noeviction`, AOF persistence: backplanes, Data Protection keys, refresh locks, rate-limit counters). Development points both at one container; production can split them by configuration only. | Data Protection keys in an evicting Redis would sign everybody out under memory pressure. The split follows *behaviour*, not *user*. |
| D10 | **Redis is never part of readiness.** Every Redis outage degrades, nothing fails closed except the BFF refresh path (§8). | If readiness depended on Redis, a Redis failover would take every pod out of the load balancer at once. |
| D11 | In production the ingress routes **`/hubs/*` straight to Notification**; everything else goes to `Web.Bff`. In development `Web.Bff` proxies `/hubs/*` with YARP. | BFF pods do not hold thousands of long connections, and BFF deploys do not cut realtime. Same origin either way. |
| D12 | Subscriptions are **permission-checked**: each service declares its realtime topics and the permission(s) needed (a manifest, like the permissions manifest); the hub checks `PermissionCache` before adding a connection to a group. | Same model as permissions; fail closed. |
| D13 | No multi-tenancy (now or expected): keys and groups have no tenant part. | User decision. |
| D14 | Production Redis HA: **Sentinel** (1 primary, 2 replicas, 3 sentinels, pod anti-affinity). `BB.Redis` supports Sentinel connection strings from day one. | Simpler than Redis Cluster for pub/sub-heavy use (classic pub/sub in Cluster is broadcast to every node). |
| D15 | Development uses **Valkey** (BSD, Redis protocol). The production server (Valkey or Redis) is still open (§12). | Redis 7.4+ changed its license; our code is identical for both. |
| D16 | Devices (cameras, gate barriers) are **out of v1**. They are commands with acknowledgement, not notifications, and need their own discussion. | Opening a gate needs ack, timeout, idempotency, permission and audit. |

---

## 2. Where we start from

Code baseline `main @ 3913588`.

- `Web.Bff` is a YARP gateway only (no data logic); `BFF/Web.Bff/Caching/` is an empty placeholder.
- Per-pod state that breaks with several pods (see PLATFORM-CHALLENGES.md "State inside a pod"):
  - `Web.Bff/Auth/RefreshCoordinator.cs`: single-flight refresh in a `ConcurrentDictionary` (its remarks already say
    several instances need a shared store).
  - `Web.Bff/Auth/BffAuthServiceCollectionExtensions.cs`: `AddDataProtection().SetApplicationName("Company.Web.Bff")`
    with the default (per-pod) key ring. Identity's `company.identity` sign-in cookie
    (`Identity.Api/OpenIdConnect/SessionCookie.cs`) also uses the default key ring.
  - `Web.Bff/RateLimiting/AuthRateLimiting.cs`: fixed-window limiters per pod.
  - `Audit.Infrastructure/Persistence/ReadModels/AuditRecordReadStore.cs`: `IMemoryCache` for `/facets` (5 minutes),
    different per pod.
- Each service checks permissions itself with `Platform.Authorization.Client` (`PermissionCache` from the compacted
  `authz.effective-permissions.v1` topic). `Web.Bff` has the same cache (for `/bff/auth/me`).
- Messaging: `BB.Messaging` (outbox `AddKafkaOutbox<TDbContext>`, `KafkaInboxConsumer`), Confluent.Kafka directly.
  `Platform.Audit.Client` is the pattern for a platform client that writes to the calling service's outbox.
- Reference slices: Inventory warehouses (`Inventory.Application/Features/Warehouses`,
  `Inventory.Infrastructure/Persistence/ReadModels/WarehouseReadStore.cs`) and the Sales copy
  (`Sales.Application/IntegrationEventHandlers/Inventory/WarehouseEventsHandler.cs`,
  `Sales.Infrastructure/Persistence/ReadModels/WarehouseReadStore.cs`).
- `BB.Observability` request logging writes the path only, never the query string (`RequestLoggingMiddleware.cs`), so
  the SignalR `access_token` query parameter is not logged by our middleware.
- Frontend: React Query (`shared/api/queryClient.ts`, default `staleTime` 30 s), access token from
  `shared/auth/tokenStorage.ts` with refresh in `shared/api/httpClient.ts` (`accessToken()`, single refresh at a time).
- `Platform/Notification/` contains only a README ("Same shape as Authorization: Service + Contracts + Client package").
- Used development ports: 5016 (Web.Bff), 5061 (Identity), 5063 (AuthZ), 5071 (Inventory), 5087 (Sales), 5097, 5133.
  **Notification.Api: 5065.**
- Central package versions in `backend/Directory.Packages.props`; SDK pinned in `backend/global.json`.

---

## 3. Architecture

```
                         ┌──────────── Kubernetes ingress (prod) / Web.Bff YARP (dev) ───────────┐
 Browser ── /api/* ────▶ │ Web.Bff pods ── YARP ──▶ Inventory pods ──┐                            │
         ── /hubs/* ───▶ │ Notification pods (SignalR hub)            │                            │
                         └───────────────────────────────────────────┼────────────────────────────┘
                                                                     │
 Inventory pod:  read  → HybridCache (L1 memory → L2 Redis:Cache → Oracle)
                 write → Oracle commit (+ outbox rows) → RemoveByTag("inventory:warehouses")
                                                     │        └─ FusionCache backplane (Redis:Coordination)
                                                     │           evicts L1 on every Inventory pod
                                                     ▼
                         Kafka: inventory.warehouses.v1 (integration)   notification.realtime.v1 (realtime)
                                     │                                              │
                         Sales consumer (inbox) → SALES.WAREHOUSES      Notification consumer group (1 pod per partition)
                           → RemoveByTag("sales:warehouses")              → hub group "inventory.warehouses"
                                                                            → SignalR Redis backplane (Redis:Coordination)
                                                                            → every Notification pod → its clients
 Browser: "changed" → queryClient.invalidateQueries(...) → GET /api/... → answered from the service cache
```

Rules that follow from it:

- A business service talks to Redis only through `BB.Caching` (and never through SignalR).
- Notification is stateless in v1 (no Oracle schema): the hub, the consumer, the topic manifests in memory and the
  permission cache.
- Every message to clients is "go and refetch": losing one is never a correctness problem, only a freshness one, and
  reconnect / `resync` covers it (§6, §7).

---

## 4. Redis: roles, configuration and BB.Redis

### Roles

| Role | Holds | Server settings | Loss of data means |
|---|---|---|---|
| **Cache** (`Redis:Cache`) | `BB.Caching` L2 entries | `maxmemory` set, `maxmemory-policy allkeys-lru`, no persistence | slower reads until warm again |
| **Coordination** (`Redis:Coordination`) | FusionCache backplane, SignalR backplane (pub/sub), Data Protection key rings, BFF refresh locks/results/revocations, rate-limit counters | `maxmemory-policy noeviction`, `appendonly yes` | Data Protection keys lost → everyone signs in again; must not happen in normal operation |

Every key written to either role has a TTL, **except** Data Protection key rings.

### Configuration

```json
"Redis": {
  "Environment": "dev",
  "Cache":        { "ConnectionString": "localhost:6379" },
  "Coordination": { "ConnectionString": "localhost:6379" }
}
```

- Connection strings are StackExchange.Redis strings. Sentinel:
  `sentinel-0:26379,sentinel-1:26379,sentinel-2:26379,serviceName=company-redis,password=...,ssl=true`.
- Required outside Development: both connection strings, `Environment`, a password; TLS where the cluster provides it.
- **Key and channel prefix**: `{Environment}:` on every key and every pub/sub channel (pub/sub ignores database numbers,
  so prefixes are the only isolation). Shapes:
  - cache: `{env}:cache:{service}:{entity}:v{n}:{id}` (e.g. `dev:cache:inventory:warehouse:v1:6f0c...`)
  - tags: `{service}:{entities}` (e.g. `inventory:warehouses`)
  - FusionCache backplane channel: `{env}:fusion:{service}`
  - SignalR backplane: `ChannelPrefix = {env}:signalr`
  - Data Protection: `{env}:dp:{app}` (`web-bff`, `identity`)
  - BFF: `{env}:bff:refresh:*`, `{env}:bff:revoked:*`, `{env}:ratelimit:{policy}:{partition}:{window}`

### `BB.Redis` (new building block)

- `AddPlatformRedis(configuration)`: binds and validates `RedisOptions` (fail at startup outside Development when
  missing), registers **one `IConnectionMultiplexer` per role** (singletons, `AbortOnConnectFail = false` so a pod starts
  while Redis is down), exposes them as `IRedisConnections { Cache, Coordination }` plus the prefix helper.
- Logs (through `ILogger`, `BB.Observability` conventions) connection failed / restored / failover events once per
  transition, never per command.
- Health check `redis` (PING on both roles) registered **without** the readiness tag: visible in a details endpoint
  and logs, never in `/health/ready` (D10).
- No business code references `BB.Redis` directly: only `BB.Caching`, Notification, `Web.Bff` and Identity.

### Development

`backend/docker-compose.redis.yml`: one Valkey container `company-redis` (port 6379, `appendonly yes`, a password from
the compose file for dev), and RedisInsight (`company-redisinsight`, port 5540) to browse keys. One container serves both
roles in development; its eviction policy is `noeviction` so Data Protection keys are safe, and cache entries still
expire by TTL. Pin exact image tags at implementation time and record them in "As built".

### Production (Kubernetes) notes

- Sentinel topology (D14) with anti-affinity; a Coordination instance separate from the Cache instance is recommended
  and is a configuration change only.
- Redis ACL users per role (cache user cannot touch `dp:` keys). TLS in transit.
- Connection budget: each pod opens one multiplexer per role (+ SignalR's own in Notification), so
  `pods × ~2–3` connections; set `maxclients` with headroom.

---

## 5. Caching: BB.Caching

### Use in a service

```csharp
builder.Services.AddPlatformCaching(builder.Configuration, serviceName: "inventory");
```

Registers FusionCache with: memory L1, `IDistributedCache` L2 on `Redis:Cache`
(`Microsoft.Extensions.Caching.StackExchangeRedis`), System.Text.Json serializer, the Redis backplane on
`Redis:Coordination` (channel `{env}:fusion:{service}`), and `.AsHybridCache()` so code receives
**`Microsoft.Extensions.Caching.Hybrid.HybridCache`**.

### Defaults (from configuration section `Caching`, overridable per call)

| Setting | Default | Why |
|---|---|---|
| L1 (memory) duration | 60 s | Safety net if a backplane message is lost (pod briefly disconnected from Redis) |
| L2 (Redis) duration | 10 min | Bounds staleness after a crash between commit and invalidation (§9) |
| Jitter | up to 10 % | Avoid many keys expiring together across pods |
| Fail-safe | on, max 1 h, throttle 30 s | Serve the last value when Oracle or Redis fails instead of piling load onto Oracle |
| Factory timeouts | soft 1 s (when a stale value exists), hard 5 s | Keep latency bounded |
| Backplane auto-recovery | on | Re-send invalidations after a Redis reconnect |

### Rules

1. **Where:** reads are cached in Infrastructure, as a decorator of the read store (e.g.
   `CachedWarehouseReadStore : IWarehouseReadStore` around `WarehouseReadStore`). Check the folder against
   `SCAFFOLD-REVIEW.md` before creating it; if it has no place for it, use `Infrastructure/Caching/` and note it.
2. **Invalidation after commit:** command handlers call a small port `ICacheInvalidator.InvalidateAsync(params string[]
   tags)` (defined in `BB.Application`, implemented in `BB.Caching` with `HybridCache.RemoveByTagAsync`) **after** the
   unit of work committed, never before. Projections invalidate in the inbox handler after their save.
3. **Keys** contain a schema version (`v1`): bump it when the cached DTO shape changes, so old and new pods during a
   rolling deploy never read each other's entries.
4. **What to cache:** by-id reads and *small, bounded* lists (lookups like warehouses). Do not cache paged/searched
   lists of large tables in v1. Never cache per-user data without the user id in the key, and never cache tokens or
   secrets.
5. **Permissions:** the endpoint's `RequirePermission` runs before the handler, so a cached value is only served to
   callers allowed to read it. Data whose content depends on the caller's permissions (row filtering) is not cached in v1.
6. Redis is never the source of truth: on any Redis error the factory (Oracle) runs; on Oracle errors fail-safe answers
   with the last value if one exists.
7. Logging: cache hits are not logged; factory errors and fail-safe activations are logged as Warning (once per key
   per throttle window).

### First use cases (phase C2)

| Service | Cached | Tag | Invalidated by |
|---|---|---|---|
| Inventory | warehouse by id, warehouse list | `inventory:warehouses` | create / update / delete command handlers, republish |
| Sales | warehouse list (the copy) | `sales:warehouses` | `WarehouseEventsHandler` after save |
| Audit | `/facets` (replace `IMemoryCache`) | `audit:facets` | TTL 5 min only (as today), now shared across pods |

---

## 6. Realtime: the Notification service

### Projects (`backend/Platform/Notification/`)

Same shape as Authorization/Audit, created only as far as v1 needs (no Domain/Infrastructure persistence yet):

- `Notification.Api`: host, `NotificationHub`, the Kafka consumer, port **5065**, `Dockerfile` like the others.
- `Notification.Contracts`: `RealtimeTopics` (Kafka topic names), `RealtimeChange` message, `RealtimeTopicManifest`.
- `Platform.Notification.Client`: what business services reference.
- `Notification.slnf`, tests project(s) under `tests/`, `deploy/` placeholders like the other services.
- Adopts `BB.Observability` (`AddPlatformObservability("notification")`), `BB.Security`, `Platform.Authorization.Client`
  (permission cache only; declares no permissions in v1).

### Kafka topics (added to `docker-compose.kafka.yml` kafka-init)

| Topic | Key | Config | Content |
|---|---|---|---|
| `notification.realtime.v1` | `{realtimeTopic}/{entityId}` | 3 partitions, delete, short retention (e.g. 1 h) | `RealtimeChange` |
| `notification.realtime-topics.v1` | service name | 3 partitions, compacted | `RealtimeTopicManifest` |

### Message

```csharp
public sealed record RealtimeChange(
    string Topic,          // "inventory.warehouses"
    string EntityType,     // "Warehouse"
    string? EntityId,      // "6f0c..." (null = the whole topic changed, e.g. republish)
    string Kind,           // "Created" | "Updated" | "Deleted" | "Changed"
    Guid? UserId,          // set = only this user's connections (Clients.User), null = the topic group
    DateTimeOffset OccurredAt);
```

No business fields. Trace context travels in the Kafka headers as everywhere else (LOGGING-PLAN §7).

### Client package (`Platform.Notification.Client`)

```csharp
services.AddPlatformRealtime(configuration, serviceName: "inventory", topics => topics
    .Topic("inventory.warehouses", InventoryPermissions.WarehousesView, InventoryPermissions.WarehousesManage));

// in a command handler, before the commit (same transaction as the change, through the outbox):
await realtime.ChangedAsync("inventory.warehouses", "Warehouse", id.ToString(), RealtimeKind.Updated, ct);
```

- `IRealtimeNotifier` writes a `RealtimeChange` row to the calling service's outbox (like `AuditOutboxWriter`), so it
  commits or rolls back with the change.
- A hosted service publishes the topic manifest to `notification.realtime-topics.v1` at startup (like
  `ManifestPublisher`). Several permissions on a topic mean "any of them" (same as `RequirePermission`).
- Topic names: `{service}.{entities}`, lower case, validated at registration.

### Hub

- Path `/hubs/notification`, class `NotificationHub`, `[Authorize]`.
- Authentication: `BB.Security` JWT bearer, plus reading `access_token` from the query string **only** for requests
  under `/hubs/` (WebSockets cannot send headers). `IUserIdProvider` = the token's `sub`.
- `HttpConnectionDispatcherOptions.CloseOnAuthenticationExpiration = true`: the connection closes when the access token
  expires (15 min) and the client reconnects with a fresh token, which also re-checks permissions.
- Transports: WebSockets only. `KeepAliveInterval` 15 s, `ClientTimeoutInterval` 30 s.
- Methods (client → server):
  - `Subscribe(topic)` → `{ status: "ok" | "forbidden" | "unknown" }`. Unknown topic (no manifest declares it) or
    missing permission → not added. Adds the connection to group `topic`.
  - `Unsubscribe(topic)`.
  - Nothing else in v1: business commands stay HTTP APIs (validation, audit, idempotency).
- Events (server → client): `changed` (a `RealtimeChange` without `UserId`), `resync` (no payload).
- Every connection is also in the user's group automatically (SignalR `Clients.User`).

### Kafka → hub

- One `BackgroundService` consumer, **one consumer group** `notification-realtime` for all Notification pods, so each
  message is sent once; partitions cap active consumers (3) and that is fine because forwarding is cheap.
- `UserId` set → `Clients.User(userId)`, else `Clients.Group(topic)`; commit the offset after sending. No inbox table:
  duplicates are harmless (invalidation is idempotent).
- Messages older than a limit (e.g. 2 min, configurable) are skipped with a debug log (a backlog after an outage must not
  flood clients; they get `resync` anyway).
- A second consumer reads the whole compacted manifest topic into memory (like the permission snapshot consumer) and
  makes the service ready once caught up.

### SignalR backplane

- `AddSignalR().AddStackExchangeRedis(...)` on `Redis:Coordination`, `ChannelPrefix = "{env}:signalr"`. A pod subscribes
  only to the group/user channels of its own connections.
- **`resync`:** when a pod's backplane connection is restored after a failure, it sends `resync` to **its own local
  connections only** (local connection registry maintained in `OnConnectedAsync` / `OnDisconnectedAsync`), not
  `Clients.All` (that would make every client on every pod refetch at once).
- Shutdown: honour `SIGTERM` (Kestrel closes connections, clients reconnect elsewhere with jitter). The pod spec later
  needs `terminationGracePeriodSeconds` ≥ 30 and a `preStop` delay so the endpoint leaves the Service first.

### Readiness

`/health/ready` = permission cache warm + manifest topic caught up. Not Redis (D10), not the realtime topic consumer.

### Routing

- Development: `Web.Bff` YARP route `notification-hubs`: `/hubs/{**catch-all}` → cluster `notification`
  (`http://localhost:5065` in Development, `http://notification-api:8080/` otherwise), `AuthorizationPolicy: anonymous`
  (the hub authenticates itself; the BFF's bearer check cannot see a query-string token). YARP proxies WebSockets.
- Production: ingress rule `/hubs` → Notification Service directly (D11); idle/read timeout ≥ 60 s (more than twice the
  keep-alive). Documented in `backend/README.md` until Helm charts exist.

---

## 7. Frontend realtime client

- Package `@microsoft/signalr` (pin the version).
- `shared/realtime/`: connection factory, `RealtimeProvider` (in `app/providers`, inside the auth and query providers),
  hooks. Place files according to the frontend structure rules (eslint boundaries) and the existing generators.
- Connection: `withUrl('/hubs/notification', { transport: WebSockets, skipNegotiation: true, accessTokenFactory })`
  where `accessTokenFactory` reuses the refresh-aware `accessToken()` from `shared/api/httpClient.ts` (export it; never a
  second refresh path). Start only when signed in; stop on sign-out.
- Reconnect policy: retry forever with exponential backoff (1 s → 30 s cap) **plus random jitter**, so a pod shutdown
  does not cause a reconnect storm.
- `useRealtimeTopic(topic, queryKeys)`: ref-counted subscription per topic (several components share one); on `changed`
  for that topic → `queryClient.invalidateQueries` for the given keys.
- On `onreconnected`: **re-subscribe every active topic** (groups are per connection and were lost) and invalidate all
  active queries. On `resync`: invalidate all active queries.
- First use: the warehouses drop-down in the customer form (Sales) and the Inventory warehouses list update without a
  refresh when another user (or tab) adds, edits or deletes a warehouse.
- `staleTime` policy: queries covered by a realtime topic may use a longer `staleTime` (e.g. 5 min); everything else
  keeps the 30 s default.
- Vite dev server proxy for `/hubs` with `ws: true` (to `Web.Bff`), next to the existing `/api` proxy.
- Tests (Vitest): ref-counting, resubscribe on reconnect, invalidation on `changed` / `resync`, no connection when
  signed out. MSW does not proxy WebSockets: mock the connection factory.

---

## 8. Web.Bff and Identity on shared state

Replaces phase 4 of the Astra review plan's storage choice (Oracle `BFFSESSION`) with the Coordination Redis; its
acceptance cases still apply (§11, C5/C6).

### Data Protection key rings

- `Web.Bff`: `PersistKeysToStackExchangeRedis(coordination, "{env}:dp:web-bff")`, application name unchanged
  (`Company.Web.Bff`), purposes and cookie names unchanged.
- Identity: its own ring `{env}:dp:identity` (never shared with the BFF).
- Outside Development, keys are encrypted at rest (`ProtectKeysWithCertificate`, certificate from a Kubernetes secret);
  configuration is required, startup fails without it.
- Switching to the shared ring invalidates existing development cookies once (sign in again). Note it in the README.

### Refresh single-flight across pods (`RefreshCoordinator`)

Requirements (same behaviour as today, now across pods):

1. Same refresh token presented on two pods at the same time → **exactly one** call to Identity; both callers get the
   same new tokens.
2. Within `RefreshSharingWindow` after a successful refresh, the same old token gets the same result (two tabs, retry).
3. Sign-out revokes the whole chain: an older cookie can neither pick up a shared result nor refresh.
4. The refresh token itself is never stored; keys use the existing SHA-256 fingerprint; shared results are encrypted with
   a dedicated Data Protection purpose.

Design outline (implementer may refine, must keep the requirements and document the result):

- Claim: `SET {env}:bff:refresh:{fp}:lock {ownerId} NX PX {lockTtl}`.
- Owner: check revocation, call Identity, store the encrypted result at `{env}:bff:refresh:{fp}:result` with TTL
  `RefreshSharingWindow`, link `{fp-of-new-token}` → `{fp}` for the chain, notify waiters (pub/sub on
  `{env}:bff:refresh-done` or short polling).
- Waiters: wait for the result up to a bound; if the owner died after Identity consumed the token and no result appeared,
  answer **401 (session over)**, never retry Identity with a consumed token.
- Sign-out: write `{env}:bff:revoked:{fp}` for every fingerprint in the chain (TTL = refresh cookie lifetime), delete
  shared results, then revoke at Identity as today.
- Redis unavailable: refresh answers **503** (retryable). The frontend already treats 503 as retryable; check it.

### Rate limiting

- Fixed windows as today, counters in Redis (`INCR` + `PEXPIRE` in one Lua script) under
  `{env}:ratelimit:{policy}:{partition}:{window}`; the limit applies across all pods.
- Use a maintained library if one fits ASP.NET Core `RateLimiter` on .NET 10 cleanly; otherwise a small
  `RateLimiter`/`PartitionedRateLimiter` implementation in `Web.Bff/RateLimiting/`.
- Redis unavailable: fall back to the current in-memory limiter per pod (log once), never fail open completely.

---

## 9. Many pods: rules and failure behaviour

| Situation | What happens | Bound / mitigation |
|---|---|---|
| Write on pod A, L1 copies on pods B, C | FusionCache backplane evicts them | If the message is lost: L1 duration (60 s) |
| Pod dies after commit, before invalidation | L2 keeps the old value | L2 duration (10 min). Realtime message is in the outbox, so clients still refetch (and may read the stale cache until TTL; acceptable for v1, see §12) |
| Pod B reads old value from Oracle just before A's commit and writes it to the cache after A's invalidation | Stale entry | L2 duration; do not cache data where this matters |
| Cold key requested on 10 pods at once | ≤ 1 factory call per pod | Acceptable; per-key distributed lock only for expensive queries (later) |
| Rolling deploy changes a cached DTO | Old and new pods share L2 | Version in the key (`v2`) |
| Redis (cache role) down | Every read goes to Oracle | Fail-safe serves last values; no pool increase; watch the Oracle connection budget |
| Redis (coordination role) down | Backplanes stop; refresh → 503; rate limits per pod; DP keys already loaded keep working | On restore: FusionCache auto-recovery, Notification `resync`, clients refetch |
| Redis Sentinel failover | Seconds of errors | Same as above; `AbortOnConnectFail = false` |
| Notification pod stops | Its clients reconnect to other pods | Jittered backoff; resubscribe; invalidate on reconnect |
| Scale out Notification | Existing connections stay where they are | Known; autoscaling on connections per pod needs metrics (later) |
| Kafka consumer pods > partitions | Extra pods do not consume | They still serve connections; forwarding is cheap |
| User loses a permission while connected | Stays in the group until the token expires (≤ 15 min) | Messages are thin; data is refetched through permission-checked APIs |
| Two tabs refresh on two BFF pods | One Identity call, shared result | §8 |
| BFF rolling deploy | Cookies still readable | Shared Data Protection ring |

---

## 10. Security requirements

- Redis: password (ACL users per role in production), TLS in production, never exposed outside the cluster.
- Never cache or publish tokens, passwords, or secrets. Cache keys and realtime messages contain ids, never personal data
  (names, emails, phone numbers).
- Shared refresh results are encrypted (Data Protection purpose); refresh tokens appear only as fingerprints.
- Data Protection key rings encrypted at rest outside Development.
- Hub: authenticated only; subscriptions fail closed (unknown topic or missing permission → not added); the query-string
  token is accepted only under `/hubs/`; no business commands over the hub.
- The ingress / YARP route for `/hubs` must not log query strings.

---

## 11. Phases and deliverables

Each phase runs in **its own session**, one at a time, on branch `feature/caching-realtime` (one writer at a time).
Each phase ends with a green build (0 warnings), green tests, a demo, an **"As built"** note under the phase (what was
done, versions pinned, deviations, test counts) and the status line at the top of this document updated. Run .NET
commands from `backend/` (SDK in `global.json`). Follow `SCAFFOLD-REVIEW.md` for folder placement and the existing
reference slices for layering. Commit per phase; do not push unless the user asks.

### Phase C0: This plan

- **Deliverables:** this document. **Done** 2026-12-09.

### Phase C1: Redis and BB.Redis

- **Deliverables:**
  - `backend/docker-compose.redis.yml` (Valkey + RedisInsight, §4 Development); `backend/README.md` section (start,
    stop, password, RedisInsight URL, the two roles).
  - `BuildingBlocks/BB.Redis` (§4): options + validation, two multiplexers, prefix helper, connection event logging,
    `redis` health check (not readiness). Added to `Company.sln` and the relevant `.slnf` files.
  - `Redis` section in `appsettings.Development.json` of the services that will use it in later phases (Inventory,
    Sales, Audit, Web.Bff, Identity) — config only, no use yet.
  - Packages in `Directory.Packages.props` (`StackExchange.Redis`, Testcontainers for Redis if adopted for tests).
- **Tests:** options validation (Development vs other environments), prefix shapes, a pod starts with Redis stopped
  (`AbortOnConnectFail = false`), health check reports down without affecting `/health/ready`.
- **Demo:** `docker compose -f docker-compose.redis.yml up -d`; RedisInsight shows the server; a service with
  `AddPlatformRedis` starts and logs "connected"; stopping Redis logs one failure, restarting logs one restore.

#### As built (phase C1, 2026-12-09)

- **Compose** `backend/docker-compose.redis.yml` (project `company-redis`): `valkey/valkey:9.2.2-alpine` as
  `company-redis` (`127.0.0.1:6379`, `--appendonly yes`, `--maxmemory-policy noeviction`, `--requirepass` from
  `REDIS_PASSWORD`, default `RedisDev123`, volume `company-redis-data`, health check `valkey-cli ping`) and
  `redis/redisinsight:3.10.2` as `company-redisinsight` (`127.0.0.1:5540`, volume `company-redisinsight-data`). No
  `maxmemory` in development. RedisInsight's database is pre-configured with `RI_REDIS_*` variables, but RedisInsight
  only adds it after its terms are accepted in the browser on the first visit (the compose file does not accept them
  for the developer).
- **Packages** (`Directory.Packages.props`): `StackExchange.Redis` **3.5.0** (FusionCache's Redis backplane 2.10.0 needs
  ≥ 3.4.35; the Microsoft Redis packages need ≥ 2.7.27), `Microsoft.Extensions.Diagnostics.HealthChecks` 10.0.15.
- **`BuildingBlocks/BB.Redis`** (no project references; in `Company.sln` and `Inventory`/`Sales`/`Audit`/`Identity.slnf`;
  `Web.Bff` has no `.slnf`):
  - `AddPlatformRedis(configuration)`: idempotent; `RedisOptions` (`Environment`, `Cache.ConnectionString`,
    `Coordination.ConnectionString`) bound with `ValidateOnStart`. Development fills missing values with `dev` and
    `localhost:6379`. Outside Development the prefix, both connection strings and a `password=` in each are required.
    Everywhere: the prefix must match `^[a-z][a-z0-9-]*$`, a connection string must parse and name an endpoint.
    Messages never echo a connection string.
  - `IRedisConnections { Cache, Coordination, Get(role) }`: one lazy `ConnectionMultiplexer` per role (also in
    development, where both point at one server), `AbortOnConnectFail = false` forced, `ClientName` defaults to
    `{process}-{role}` (e.g. `Web.Bff-cache` in `CLIENT LIST`). A hosted service creates both **in the background** at
    startup, so the host never waits for Redis. Disposed by the container.
  - `RedisKeyspace` (singleton, from `Redis:Environment`): `Key(...)`/`Channel(...)` = `{env}:{part}:…` (parts must not
    contain `:` or white space), `CachePrefix(service)`, `CacheKey(service, entity, version, id)`,
    `FusionBackplaneChannel(service)`, `SignalRChannelPrefix`, `DataProtectionKey(app)`, `RateLimitKey(...)`.
  - Connection log (category `BB.Redis`, `[LoggerMessage]` event ids 1–6): `Redis {RedisRole} connected to …`
    (Information), `… not reachable at … on startup` (Warning), `… connection to … failed ({RedisFailureType})`
    (Warning, with the exception), `… restored` (Information), topology change broadcast (Information). One line per
    role and transition: StackExchange.Redis raises a failed event per physical connection (interactive +
    subscription) and per failed retry; they collapse into one. A reconfiguration that finds the role connected again
    (Sentinel failover to a new primary) counts as restored. Endpoints are logged as host:port only.
  - Health check `redis` (tag `redis` only, never `ready`): PING on both roles, `not connected` without waiting for the
    reconnect backlog when a multiplexer is down; data `cache` / `coordination` with the latency. There is no details
    endpoint in the services yet; the first host that uses `BB.Redis` maps one if needed.
- **Config only**: a `Redis` section (`dev`, both roles `localhost:6379,password=RedisDev123`) in
  `appsettings.Development.json` of Inventory, Sales, Audit, Web.Bff and Identity. No service calls `AddPlatformRedis`
  yet.
- **Docs**: `backend/README.md` section "Redis (Valkey) for caching and coordination"; `SCAFFOLD-REVIEW.md` lists
  `BB.Redis`.
- **Tests**: new `Tests/BB.Redis.Tests`, **45 tests** (options validation in Development / Production / Staging,
  invalid prefix and connection string, service does not start outside Development without settings; key and
  channel shapes; transition logging; host with Redis unreachable starts in < 2 s and logs one "not reachable" per
  role across several retries; `/health/ready` (the real `MapPlatformReadiness`) stays 200 while the `redis` check is
  Unhealthy; `abortConnect=false` forced). No Testcontainers: nothing in C1 needed a live server in the tests, so the
  suite stays Docker-free (the live behaviour was checked in the demo). Whole solution: 449 tests in 28 projects, all green. Build 0
  warnings.
- **Demo** (Web.Bff with a temporary `AddPlatformRedis` call, not committed): started → `Redis Cache connected to
  localhost:6379` and the same for Coordination; `docker stop company-redis` → one `failed (SocketClosed)` line per
  role; `docker start` 20 s later → one `restored` line per role within 2 s. Second run with Redis stopped first: the
  host listened at once, one `not reachable … on startup` line per role, then one `restored` per role after
  `docker start`.
- **Deviations**: none in behaviour. Not done here on purpose: a health details endpoint (no host uses Redis yet),
  TLS enforcement outside Development (left to the connection string, "where the cluster provides it").

### Phase C2: BB.Caching and the first cached reads

- **Deliverables:**
  - `BuildingBlocks/BB.Caching` (§5): `AddPlatformCaching`, FusionCache + L2 + backplane + `AsHybridCache()`,
    defaults from `Caching` configuration, `ICacheInvalidator` port in `BB.Application` and its implementation.
  - Inventory: cached warehouse by id + list, invalidation in the command handlers (and republish).
  - Sales: cached warehouse list, invalidation in `WarehouseEventsHandler`.
  - Audit: `/facets` moved from `IMemoryCache` to `HybridCache`.
  - Architecture test: business layers do not reference `BB.Redis` / StackExchange.Redis directly.
- **Tests:** hit/miss, invalidation after commit (not on rollback), tag invalidation, key versioning, fail-safe when the
  factory throws, Redis down → reads still served from Oracle. Integration test with **two hosts** sharing one Redis: a
  write on host A evicts host B's L1.
- **Demo:** two Inventory instances (5071 and a second port); list warehouses on both (second call served from cache:
  visible in logs/RedisInsight), edit on one, the other returns the new value immediately; stop Redis, the list still
  works.

#### As built (phase C2, 2026-12-09)

- **Packages** (`Directory.Packages.props`): `ZiggyCreatures.FusionCache`, `.Backplane.StackExchangeRedis`,
  `.Serialization.SystemTextJson` **2.10.0**; `Microsoft.Extensions.Caching.StackExchangeRedis` 10.0.15 (the L2,
  `RedisCache` on the `Cache` multiplexer); `Testcontainers.Redis` 4.17.0 (tests, `valkey/valkey:9.2.2-alpine`).
- **`BuildingBlocks/BB.Caching`** (refs `BB.Application`, `BB.Redis`; in `Company.sln` and
  `Inventory`/`Sales`/`Audit.slnf`):
  - `AddPlatformCaching(configuration, serviceName)`: calls `AddPlatformRedis`; service name `^[a-z][a-z0-9-]*$`;
    idempotent for the same name, a second name in one host throws. FusionCache with the memory L1, `RedisCache` L2 on
    the `Cache` role (`ConnectionMultiplexerFactory` returns the BB.Redis multiplexer, no second connection), Redis
    backplane on the `Coordination` role, System.Text.Json serializer (`IncludeFields`, for tuples), `.AsHybridCache()`.
    A hosted service resolves the cache at start so the backplane subscribes before the first request.
  - `CachingOptions` (section `Caching`, `ValidateOnStart`): the plan's defaults plus two added settings:
    `DistributedCacheTimeout` 500 ms (soft = hard; a slow Redis never holds a read longer) and
    `CircuitBreakerDuration` 5 s (distributed cache and backplane). Validation: positive durations, memory ≤
    distributed, jitter ≤ memory, fail-safe max ≥ distributed, soft ≤ hard factory timeout.
  - Keys: `CacheKeyPrefix` = `{env}:cache:{service}:`; `CacheKey.For(entity, version, id)` = `{entity}:v{n}:{id}`
    (Guid as `N`). In Redis FusionCache adds its wire-format marker as a **suffix** (`DistributedCacheKeyModifierMode =
    Suffix`), so keys read `dev:cache:inventory:warehouse:v1:<id>:v2` and every key still starts with `{env}:`. Tag
    entries: `dev:cache:inventory:__fc:t:inventory:warehouses:v2`. Backplane channel: FusionCache appends to the prefix,
    the actual channel is `dev:fusion:inventory.Backplane:v2`.
  - `ICacheInvalidator` (`BB.Application/Caching`), implemented with `RemoveByTagAsync` per distinct tag; never throws
    (a failure is one Warning: copies expire on their own) and ignores cancellation (it runs after the commit).
  - Log levels: factory errors/timeouts and fail-safe activations Warning; distributed cache and backplane errors
    Debug (BB.Redis logs the outage once per transition).
  - **Tag entries live as long in memory as in Redis** (`TagsDefaultEntryOptions`: 1 day, or the L2 duration if longer).
    Found in the demo: FusionCache's auto-recovery writes a queued entry back to Redis only if Redis holds nothing newer
    by timestamp *and* by logical expiration. With the default tag lifetimes (1 h memory, 1 day Redis) the older Redis
    copy always won, so an invalidation made while Redis was down was dropped on reconnect and both pods served the
    deleted warehouse again from L2 until it expired (10 min). `RedisRecoversTests` reproduces it (fails without the
    setting).
- **`BB.Redis` change**: the `Cache` role uses `BacklogPolicy.FailFast`. With the default backlog an L2 write waited
  ~5 s in the reconnect backlog while Redis was down (reads honoured the 500 ms timeout, writes did not), which also
  outlived short memory entries. `Coordination` keeps the default backlog.
- **`BB.Messaging` change**: `KafkaInboxConsumer.AfterSaveAsync(eventType, services, ct)` (virtual, no-op), called once
  after the inbox row and the handler's changes are committed, in the handler's scope, only for known events (not for a
  duplicate, an unknown type or a failed handler). Projections invalidate there, so a cache is never cleared before
  the projection is committed.
- **Inventory**: `Infrastructure/Caching/CachedWarehouseReadStore` decorates `IWarehouseReadStore` (Oracle store
  registered as keyed service `"source"`; the factory runs in its own DI scope so a cache fill never uses a disposed
  request `DbContext`). Cached: by id (`warehouse:v1:<id>`, a miss for an unknown id is cached as null, the tag clears
  it) and list pages without a search (`warehouses:v1:page-<p>-size-<s>`); **searches are not cached** (unbounded
  keys). Tag `inventory:warehouses` (`WarehouseCache.Tag`, Application) invalidated after `SaveChangesAsync` in create,
  update, delete and republish; not on a failed save or a rejected command.
- **Sales**: `Infrastructure/Caching/CachedWarehouseReadStore` caches `ListActiveAsync` (`warehouses:v1:active`), tag
  `sales:warehouses`, invalidated by `WarehouseEventsHandler.AfterSaveAsync` through the consumer's `AfterSaveAsync`.
- **Audit**: `Infrastructure/Caching/CachedAuditRecordReadStore` caches only the facet rows (`facets:v1:<sorted
  categories>`, 5 min, tag `audit:facets`, not invalidated); `AuditRecordReadStore` no longer uses `IMemoryCache`,
  `AddMemoryCache` removed.
- **Architecture test** (`Solution.ArchitectureTests/CachingRulesTests`): business projects (all but `BB.Redis`,
  `BB.Caching`, `Web.Bff`, `Identity.*`, `Notification.*` and tests) reference neither `BB.Redis` nor
  `StackExchange.Redis`, by csproj and by compiled assembly references; Domain and Application layers reference no
  `BB.Caching`, `ZiggyCreatures.*` or `Microsoft.Extensions.Caching.*`. Checked to fail on a deliberate leak.
- **Tests**: new `Tests/BB.Caching.Tests` **42 tests** (key shapes; options defaults, overrides, invalid settings stop
  the start, tag lifetimes; hit/miss, tag invalidation, key versioning, fail-safe when the factory throws, invalidator
  never throws on a cache error; Redis unreachable from the start: reads from the source, first one < 2 s (measured ~0.3 s); Redis stopped while running; **two
  hosts on one Redis**: shared L2, a write on A evicts B's L1 within 2 s, prefixes and channel in Redis; **Redis
  recovers**: an invalidation made while Redis was down wins after it returns, on both pods). Plus: BB.Redis backlog
  policy, BB.Messaging after-save hook, Inventory handlers (invalidate after commit, not on failure), Inventory/Sales/
  Audit decorator tests, Sales projection, architecture rules. Testcontainers: **Docker must run** for
  `BB.Caching.Tests`. Whole solution: 520 tests in 29 projects, all green. Build 0 warnings.
- **Demo** (UI, signed in as the seeded admin; Identity, AuthZ, Web.Bff 5016 → Inventory A 5071 with the frontend on
  5173, and a second Web.Bff 5116 → Inventory B 5072 with a second frontend on 5175; neither change committed):
  - List on A ran the SQL; the same list on B came from Redis L2 (no SQL on B).
  - Created `WH-C2-DEMO` on A → B's next list showed it at once (backplane dropped B's L1, B read A's fresh L2 entry,
    3.9 ms, no SQL). Edited it on B → A showed the edit at once. Keys in Redis as described above.
  - `docker stop company-redis`: lists kept answering on both; delete on A answered 204 in 64 ms and A re-read from
    Oracle; B served its memory copy until it expired (≤ 66 s), then read Oracle (10.6 ms). One `[DC] distributed cache
    temporarily de-activated` Warning per 5 s while down (FusionCache's own, from the auto-recovery retries).
  - `docker start`: `restored` per role and `backplane re-connected` on both. First run found the auto-recovery bug
    above (the deleted warehouse came back from L2 on both instances); after the fix the same sequence
    (create `WH-C2-OUTAGE`, stop Redis, delete on A, start Redis) left it gone on both instances, and Redis held the
    tag expiry of the delete made during the outage. Demo warehouses deleted.
- **Deviations / notes**: the two added settings; Cache role FailFast; tag entry lifetimes; `Infrastructure/Caching/`
  folder per service (also in `SCAFFOLD-REVIEW.md`); the inbox after-save hook. FusionCache logs one Error when the
  backplane cannot subscribe at startup with Redis down (its own message, not configurable); reads are unaffected.
  Known limit: a pod that invalidates during an outage and is stopped before Redis returns loses its queued
  invalidation; other pods may then serve the old value from L2 until it expires (≤ 10 min).

### Phase C3: Notification service (realtime backend)

- **Deliverables:**
  - `Platform/Notification` projects (§6), `Notification.slnf`, Dockerfile, README update, port 5065.
  - `Platform.Notification.Client`: `AddPlatformRealtime`, `IRealtimeNotifier` (outbox), manifest publisher.
  - Kafka topics in `docker-compose.kafka.yml`.
  - Hub with auth, `CloseOnAuthenticationExpiration`, `Subscribe`/`Unsubscribe`, permission check against manifests +
    `PermissionCache`, user groups, Redis backplane, local connection registry and `resync`.
  - Kafka → hub consumer (one group), age limit.
  - Inventory adopts the client: warehouse create/update/delete/republish emit `inventory.warehouses` changes. Sales
    emits `sales.warehouses` from the projection handler (so screens reading the Sales copy refresh after it updated).
  - `Web.Bff` YARP route `/hubs/{**catch-all}` (§6 Routing); `backend/README.md`: run steps and the production ingress
    note.
- **Tests:** subscribe allowed / forbidden / unknown topic; token in query string accepted only under `/hubs/`;
  consumer sends to group vs user; old messages skipped; `resync` goes to local connections only; outbox row written in
  the same transaction (rolled back with it). Integration: **two Notification hosts on one Redis**, client on host A
  receives a message consumed by host B.
- **Demo:** a small .NET or browser console client connected through `Web.Bff` to one of two Notification instances
  receives `changed` when a warehouse is edited in Inventory.

#### As built (phase C3, 2026-12-09)

- **Packages** (`Directory.Packages.props`): `Microsoft.AspNetCore.SignalR.StackExchangeRedis` and
  `Microsoft.AspNetCore.SignalR.Client` (tests only) **10.0.15**. SignalR itself comes with the ASP.NET Core shared framework.
- **Projects** (`backend/Platform/Notification`, in `Company.sln` with deploy/docs solution folders, `Notification.slnf`;
  `Inventory.slnf` and `Sales.slnf` gained the contracts and the client):
  - `Notification.Contracts` (no references): `RealtimeTopics` (Kafka topic names), `RealtimeTopicName` (validation:
    service `^[a-z][a-z0-9-]*$`, topic `{service}.{entities}`, at most 100 characters), `Events/RealtimeChange`
    (+ `MessageKey`: `topic` or `topic/entityId`), `Events/RealtimeTopicManifest`, `Hub/NotificationHubContract`
    (path, method and event names, `SubscribeResult`/`SubscribeStatus`, `ChangedEvent`).
  - `Platform.Notification.Client` (refs `Notification.Contracts`, `BB.Messaging`): `AddPlatformRealtime(configuration,
    serviceName, topics => ...)` (throws on a second call or no topics; calls `AddKafkaMessaging`),
    `RealtimeTopicsRegistry`, `RealtimeOutboxNotifier`, `RealtimeTopicManifestPublisher` (BackgroundService, key =
    service, version = first 16 hex characters of the SHA-256 of the sorted content, retries every 10 s).
  - `Notification.Api` (refs Contracts, `Platform.Authorization.Client`, `BB.Security`, `BB.Observability`, `BB.Redis`):
    port 5065, `deploy/Dockerfile`. Folders `Hubs/`, `Messaging/` (+ `Consumers/`), `Topics/`, `Backplane/`.
- **Port**: `IRealtimeNotifier` lives in `BB.Application/Realtime` (with `RealtimeKind`), so Application handlers depend
  on the port only (architecture test). The method is **synchronous** `Changed(topic, entityType, entityId, kind,
  userId?)` instead of the planned `ChangedAsync`: it only calls `IOutbox.Enqueue`, which is synchronous; the row is
  saved by the handler's `SaveChangesAsync`. It throws for an undeclared topic or an unknown kind.
- **Topics now**: `inventory.warehouses` (Inventory create / update / delete with the id, republish once with
  `entityId: null`, kind `Changed`; subscribe with `Inventory.Warehouses.View` or `.Manage`) and `sales.warehouses`
  (Sales `WarehouseEventsHandler`, every applied event; subscribe with `Sales.Customers.View`, the screen that reads the
  Sales copy). Declared in `<Service>.Api/Permissions/<Service>RealtimeTopics.cs`; names in
  `Features/Warehouses/WarehouseRealtime.cs` (Application). The change row is enqueued right after the integration event,
  before `SaveChanges`.
- **Kafka** (kafka-init): `notification.realtime.v1` 3 partitions, `retention.ms=3600000`;
  `notification.realtime-topics.v1` 3 partitions, compacted.
- **Hub**: as §6. `HubAccessTokenFromQuery` post-configures the JWT bearer options and chains `OnMessageReceived`: the
  query token is read only when the path starts with the `/hubs` segment and there is no `Authorization` header.
  `SubjectUserIdProvider` normalises `sub` to the Guid `D` format (same as `RealtimeChange.UserId`). The topic catalog
  rejects a manifest topic that does not belong to its service or has no permission (logged, the rest applies). A topic
  removed from a manifest stops new subscriptions; existing group members stay until they reconnect.
- **Backplane**: `SignalRBackplaneOptionsSetup` sets the `ConnectionFactory` to
  `IRedisConnections.ConnectSeparateAsync(Coordination, "signalr", "dev:signalr:")` (new in BB.Redis): a **separate
  multiplexer** with the Coordination role settings, client name `{process}-signalr` and the channel prefix applied by
  StackExchange.Redis, so channels read `dev:signalr:Notification.Api.Hubs.NotificationHub:...`. A separate connection
  because SignalR's `ChannelPrefix` must be set on the multiplexer it owns. `BackplaneResync` watches that multiplexer's
  subscription connection; after `ConnectionRestored` it waits `Notification:ResyncDelay` (1 s, added setting: lets the
  re-subscription finish) and sends `resync` to each local connection with `Clients.Client(id)` (a multi-connection
  send would go through Redis to every pod).
- **Consumers**: `RealtimeChangesConsumer` (group `Notification:ConsumerGroupId` = `notification-realtime`,
  `AutoOffsetReset.Latest`: a new group does not replay the hour of retention) stores the offset after the send
  (`StoreOffset` + auto-commit), so a crash re-sends rather than drops. `Notification:MaxMessageAge` 2 min (debug log
  when skipped). A send failure (Redis down for a group send) is a Warning and the message is not retried.
  `RealtimeTopicManifestsConsumer` assigns all partitions from the beginning, applies tombstones as removals, and is
  ready at EOF of every partition.
- **Readiness**: `realtime-topics` health check + the permission cache check, both tagged with the AuthZ client's
  readiness tag and served by `MapPlatformReadiness`. Redis is not part of it.
- **Web.Bff**: route `notification-hubs` (`/hubs/{**catch-all}`, `anonymous`, request headers copied, the usual
  `X-Forwarded-*` / `X-Gateway` / `X-Upstream-Service`), cluster `notification` (`http://notification-api:8080/`,
  Development `http://localhost:5065/`). `backend/README.md` section "Realtime: Notification service" has the run steps
  and the production ingress note.
- **Architecture tests**: new `RealtimeRulesTests`: only `Notification.*` (and test) projects reference SignalR (csproj
  and compiled assemblies); Domain and Application layers see only the `IRealtimeNotifier` port, not the client package.
  `CachingRulesTests` now checks `Platform.Notification.Client` as a business project (no Redis).
- **Tests**: `Platform.Notification.Client.Tests` **19** (registry rules and manifest version; the outbox row is
  committed with the entity, rolled back with it, absent before the save; whole-topic key; user id; undeclared topic and
  kind throw). `Notification.IntegrationTests` **31**, real Kestrel hosts on 127.0.0.1 with a test signing key and
  Testcontainers Valkey: catalog and policy; hub ok / forbidden / unknown, unsubscribe, invalid token refused, query token
  accepted on the hub and ignored on another path, connection closed when the token expires, only WebSockets offered;
  dispatcher user vs group, too old, invalid; **two hosts on one Redis** (a client on A gets a change dispatched by B; a
  user connected to both gets it on both; `resync` reaches local connections only; channels start with
  `dev:signalr:`); readiness 503 until both caches are warm, 200 with Redis unreachable; Redis stopped and started:
  `resync` arrives and changes flow again. Plus BB.Redis (separate connection settings), Inventory handlers (realtime
  row queued before the commit, cache invalidated only after it), Sales projection. Whole solution: **578 tests in 31 projects**, all
  green. Build 0 warnings.
- **Demo** (Identity, AuthZ, Inventory, Sales, Web.Bff 5016 → Notification A 5065, a second Notification B on 5066,
  Kafka and Redis in Docker; browser console of the signed-in frontend tab, raw SignalR JSON protocol over a WebSocket to
  `ws://localhost:5016/hubs/notification?access_token=...`):
  - Both instances ready; the `notification-realtime` group split the partitions A `[0, 1]`, B `[2]`; manifests of
    inventory and sales read.
  - `Subscribe` returned `ok` for `inventory.warehouses` and `sales.warehouses`, `unknown` for `nope.things`.
  - `PUT /api/inventory/warehouses/{id}` (location edit) → the client got `changed` for `inventory.warehouses` and, after
    Sales applied the Kafka event, for `sales.warehouses` (kind `Updated`, the warehouse id), within about 1 s of the
    request. Both messages were on partition 2, consumed by **B**, while the client was connected to **A**: delivered
    through the Redis backplane. The edit was reverted (two more `changed`).
- **Deviations / notes**: synchronous `Changed`; separate backplane multiplexer and `ConnectSeparateAsync`; channel
  prefix with a trailing colon; `ResyncDelay`; `AutoOffsetReset.Latest`; `StoreOffset` + auto-commit. Notification has
  no OpenAPI / `BB.Web` (no HTTP API besides health) and therefore no "every endpoint needs a permission" check.
  `AddPlatformRedis` also opens the Cache and Coordination multiplexers, which Notification does not use yet (two idle
  connections). The Development BFF points at A only; with two instances behind a real ingress any pod may get the
  connection.

### Phase C4: Frontend realtime

- **Deliverables:** §7: `@microsoft/signalr`, `shared/realtime`, `RealtimeProvider`, `useRealtimeTopic`, reconnect
  policy with jitter, resubscribe + invalidate on reconnect, `resync`, Vite `/hubs` proxy, warehouses screens wired,
  `staleTime` policy. Frontend README/docs updated.
- **Tests:** §7 Vitest cases; typecheck and lint clean.
- **Demo:** two browsers (two users with the right permissions): adding a warehouse in Inventory appears in the other
  browser's customer-form drop-down without a refresh; a user without `Inventory.Warehouses.View` gets `forbidden` and
  no messages; stopping one Notification instance → the browser reconnects to the other and keeps receiving.

#### As built (phase C4, 2026-12-09)

- **Package**: `@microsoft/signalr` **10.0.11** (exact pin, same major as the server's 10.0.x), its own `realtime` chunk
  in production builds.
- **`frontend/src/shared/realtime/`** (business-agnostic shared code, eslint boundaries unchanged):
  - `contract.ts`: the hub names (`Subscribe`, `Unsubscribe`, `changed`, `resync`) and types, same strings as
    `NotificationHubContract`.
  - `connection.ts`: `RealtimeConnection` (the part of `HubConnection` used, so tests pass a fake) and
    `createHubConnection`: `withUrl(env.realtimeHubUrl, { transport: WebSockets, skipNegotiation: true,
    accessTokenFactory })`, `withAutomaticReconnect(jitteredBackoff())`. The token factory is `accessToken()` from
    `shared/api/httpClient.ts`, now exported (the existing single-flight refresh; no second path); it throws when there
    is no session, so the attempt fails and is retried.
  - `retryPolicy.ts`: `reconnectDelay(n)` = min(30 s, 1 s · 2ⁿ) + random · max(1 s, half of that): 1–2 s, 2–3 s, 4–6 s,
    8–12 s, 16–24 s, then 30–45 s; never `null` (retries forever).
  - `realtimeClient.ts`: `RealtimeClient`, framework-free. Topics ref-counted (first listener sends `Subscribe`, last
    one leaving sends `Unsubscribe`; a sequence number per topic ignores out-of-date answers). On `onreconnected`
    **and** on a restart after `onclose` (SignalR does not reconnect a connection the server closed without allowing
    it, nor a failed first start: both retried here with the same delays) it subscribes every active topic, waits for
    the answers, then calls `onResync`. `resync` calls `onResync`. `forbidden` / `unknown` / a failed call are stored
    as the topic's status, reported to `onSubscribeResult` and never thrown.
  - `useRealtimeTopic(topic, queryKeys, { fallbackStaleTime })` (+ `RealtimeContext`): subscribes while mounted,
    `changed` → `invalidateQueries` for each key (via `useEffectEvent`, so a new keys array does not resubscribe).
    Without a provider (feature tests) it is a no-op.
- **`staleTime` policy** (`shared/api/queryClient.ts`: `DEFAULT_STALE_TIME` 30 s, `REALTIME_STALE_TIME` 5 min): the
  hook returns a `staleTime` *function*: 5 min only for data loaded at or after the moment the server confirmed the
  subscription on the current connection (`RealtimeClient.isCovered`), else the fallback. So a query left in the cache
  while its screen was closed, or loaded while disconnected / forbidden, keeps the old behaviour. Small known window:
  a response read on the server just before the subscription took effect but received after it counts as covered.
- **`RealtimeProvider`** (`app/providers`, inside `AuthProvider`, which is inside `QueryProvider`): starts the client
  when `isAuthenticated`, stops it otherwise (sign-out, session over); `onResync` = `queryClient.invalidateQueries()`
  (marks everything stale, refetches the active queries); `forbidden` / `unknown` → `console.debug` in development only.
- **Screens**: topic names in `modules/<m>/shared/api/realtimeTopics.ts`. `useWarehousesQuery` (Inventory list) uses
  `inventory.warehouses` → `inventoryKeys.warehouses.all()`; `useSalesWarehousesQuery` (customer form drop-down) uses
  `sales.warehouses` → `salesKeys.warehouses.all()` with fallback `staleTime` 0 (its previous value), subscribed while
  the customers page is mounted, so an open drop-down updates.
- **Vite**: `/hubs` proxy with `ws: true` to `BFF_URL` (5016). `env.realtimeHubUrl` (`VITE_REALTIME_HUB_URL`, default
  `/hubs/notification`).
- **Docs**: frontend README section "Realtime" (+ item 9 of the structure differences); backend README realtime section:
  the frontend connects by itself, and how to put both Notification instances behind the dev gateway.
- **Tests** (Vitest, fake connection in `src/test/realtime/fakeConnection.ts`): `realtimeClient.test.ts` **14**
  (ref-counting, topics registered before connecting, dispatch per topic, a throwing listener, `resync`, resubscribe
  then refetch after reconnect, forbidden / unknown / failed call quiet, coverage timing, failed start retried until
  stop, restart after close, old connection ignored after stop, delays and never giving up);
  `RealtimeProvider.test.tsx` **7** (no connection signed out, connect on sign-in / stop on sign-out, `changed`
  refetches only its topic's queries, `resync` refetches all, reconnect resubscribes + refetches, shared subscription
  and unsubscribe on last unmount, covered `staleTime` 5 min and forbidden topic quiet at 30 s). Frontend: **161 tests
  in 20 files** green; `typecheck`, `lint` and `build` clean. Backend untouched except `backend/README.md` (build 0
  warnings).
- **Demo** (Identity, AuthZ, Inventory, Sales, Web.Bff, Notification A 5065 + B 5066, Kafka, Redis, Oracle; Vite 5173;
  the signed-in Administrator in three tabs of the Browser pane):
  - Tab 1: customers page with the new-customer form open; tab 2: Inventory warehouses. Created `WH-RT-01` in tab 3 →
    it appeared in tab 2's list and in tab 1's open drop-down without a refresh (the drop-down via Sales' copy, i.e.
    Kafka → Sales → `sales.warehouses`).
  - Restarted Web.Bff (with both Notification instances in the `notification` cluster): every tab logged
    `reconnecting`, the first attempt after 1.0–1.4 s (jitter), `reconnected`, then refetched its queries (one
    `/bff/auth/me` 503 while the gateway was starting, retried by React Query).
  - Stopped B hard (holding the tabs' connections): tab 1 reconnected to A in 1.6 s; A took over all partitions after
    the Kafka session timeout (~45 s); an edit of `WH-RT-01` reached tab 1's drop-down. Tab 2 kept being routed to dead
    B by the dev gateway (YARP, no health checks, least-requests prefers the destination without open WebSockets) and
    backed off 1.0 → 2.4 → … → 8.1 → 16.9 → 36.6 s; when B was started again it reconnected and its refetch showed the
    edit it had missed. Deleting `WH-RT-01` then removed it from both other tabs.
- **Deviations / notes**: `useRealtimeTopic` returns the `staleTime` function (coverage-aware) instead of a fixed
  5 min. The client restarts closed connections itself (not only SignalR's automatic reconnect). The `forbidden` demo
  with a second user was not repeated in the browser (no second user's password; covered by the hub tests of C3 and the
  client tests). With two destinations, the dev gateway needs YARP health checks to skip a dead Notification instance
  (documented in `backend/README.md`; production relies on the Kubernetes Service / ingress). Seen while demoing,
  not changed: Inventory has a warehouse `NEW--1` that Sales' copy lacks (an event missed earlier; a republish would fix
  it).

### Phase C5: Web.Bff and Identity on shared state

- **Deliverables:** §8: shared Data Protection rings (BFF, Identity) with at-rest protection outside Development;
  distributed `RefreshCoordinator`; Redis-backed rate limiting with local fallback; README notes (one-time re-sign-in).
- **Tests:** two `Web.Bff` hosts on one Redis: cookie issued by A read by B; concurrent refresh with the same cookie on
  A and B → exactly one Identity call (fake Identity counts calls), both get the same tokens; sign-out racing a refresh
  → neither old nor new cookie can refresh on either host; owner dies mid-flight → 401 not a second Identity call; Redis
  down → refresh 503, rate limiting falls back; rate limit counted across both hosts. Frontend tests for 401/503 refresh
  handling still green.
- **Demo:** two BFF instances behind one origin (see C6 setup), sign in on one, refresh and use the app through the
  other, sign out; two tabs refreshing at once stay signed in.

#### As built (phase C5, 2026-12-09)

- **Package**: `Microsoft.AspNetCore.DataProtection.StackExchangeRedis` **10.0.15** (in `BB.Redis`). No rate-limiting
  library: the maintained ones target older frameworks and have no local fallback; a small limiter was written instead.
- **`BB.Redis` additions**:
  - `IRedisConnections.IsConnected(role)`: never blocks (false while the background start is still creating the
    multiplexer or while it reconnects). The refresh path, the rate limiter and the key ring use it to answer
    "unavailable" at once instead of waiting 5 s in the Coordination reconnect backlog.
  - `DataProtection/PlatformDataProtection.AddPlatformDataProtection(configuration, environment, applicationName, ring)`:
    calls `AddPlatformRedis`, `SetApplicationName`, key ring = `CoordinationXmlRepository` (wraps `RedisXmlRepository`
    on `{env}:dp:{ring}`, a list without TTL). The first read waits for the multiplexer's first connect attempt (the
    Data Protection host service reads the ring at start, before the background connect finished: without this every
    pod logged one Error at start); afterwards a read while disconnected fails at once with `RedisConnectionException`.
    Section `DataProtection`: `CertificatePath`, `CertificatePassword` (PFX, RSA private key required,
    `EphemeralKeySet`), `PreviousCertificates` (`path` or `path|password`, decrypt-only after a rotation). Outside
    Development a missing certificate throws at registration (the service does not start); an unreadable one too,
    without echoing path or password. Empty placeholders in `appsettings.json` of Web.Bff and Identity.
- **Web.Bff** (references `BB.Redis`): `AddBffAuth(configuration, environment)` uses the shared ring
  `{env}:dp:web-bff`, app name `Company.Web.Bff`, purposes `Web.Bff.Auth.SignIn` / `Web.Bff.Auth.Refresh` and cookie
  names unchanged. New settings `BffAuth:IdentityRequestTimeout` (15 s, the back-channel HttpClient timeout, was
  hard-coded) and `BffAuth:RefreshLockTimeout` (25 s; startup fails unless it exceeds the timeout by > 2 s).
  - `AuthCookies.ReadRefreshToken` returns `RefreshCookie(Token, KeysUnavailable)`: a Redis failure inside Data
    Protection (wrapped in a `CryptographicException` or not) means "unknown" → `503`, cookie kept, instead of the old
    "invalid" → `401`. `/bff/auth/login` answers `503` for the same reason instead of a 500.
  - `RefreshCoordinator` (rewritten, Redis only, no in-process dictionary). Keys use the hex SHA-256 fingerprint:
    `{env}:bff:refresh:{fp}:claim` (`owner:{id}` → `done`; TTL = refresh cookie lifetime), `…:lock` (owner liveness,
    `RefreshLockTimeout`), `…:result` (`ok:` + tokens protected with purpose `Web.Bff.Auth.RefreshResult` for
    `RefreshSharingWindow`; `ended`; or `unavailable` for 1 s), `…:prev` / `…:next` (chain links, cookie lifetime),
    `{env}:bff:revoked:{fp}` (cookie lifetime). Four Lua scripts (begin, complete, release, revoke chain), so sign-out
    and an owner storing its result never interleave. Outcomes of *begin*: `revoked` → 401; `result` → shared tokens
    (the access token's `expires_in` reduced by the time since it was issued); `owner` → this request calls Identity
    in a task not tied to the caller (a caller that goes away only stops waiting); `wait` → poll every 50 ms (a waiter
    may become the owner once a released claim is gone); `lost` (claim without lock or result: the owner died after
    Identity may have consumed the token) → 401, Identity is never called again with that token; `replay` (claim
    `done`, sharing window over) → the token goes to Identity, whose reuse detection ends the session (same as before).
    Identity unreachable: the owner releases the claim (a later request may retry, as before) and waiters get 503.
    Redis unavailable at *begin* → 503 without an Identity call; Redis failing at *complete* → the owner's caller still
    gets the tokens (waiters see the lock expire → 401).
  - Sign-out (`/bff/auth/logout`): `RevokeChainAsync` marks every fingerprint of the chain (backwards and forwards,
    ≤ 64 steps each) revoked, removes their shared results and returns the newer refresh tokens found in them; Web.Bff
    revokes those and the cookie's token at Identity. If the owner of an in-flight refresh completes after the
    sign-out, *complete* sees the revocation, the successor is withheld (401) and revoked at Identity. When the
    revocation cannot be stored (Redis down) Identity is still asked to revoke, but the answer is `503` and the cookie
    stays (repeatable); otherwise `204` as before.
  - Rate limiting: `RateLimiting/RedisFixedWindowRateLimiter.cs`: `RedisRateLimitStore` (singleton) + one
    `RateLimiter` per partition. One Lua script: window index from the Redis server's `TIME` (all pods agree), `INCRBY`
    + `PEXPIRE` (the window) on `{env}:ratelimit:{policy}:{first 16 hex of SHA-256(partition)}:{window index}`; no IP
    address in a key. `Retry-After` = time to the end of the window. `AttemptAcquire` never decides (the middleware
    then awaits `AcquireAsync`). Redis unavailable → the partition's own in-memory `FixedWindowRateLimiter` (the old
    behaviour), Warning once per outage, Information when shared counting resumes. Same policies, limits and
    partitions as before.
- **Identity** (references `BB.Redis`): `AddPlatformDataProtection(..., "Company.Identity", "identity")` before
  `AddSessionCookie`; the `company.identity` cookie (10 min) uses `{env}:dp:identity`. Identity previously had the
  default application name; existing sign-in cookies (10 minutes) become invalid once.
- **Frontend**: the refresh 503 was *not* retryable: `refreshSession()` turned every failure into "session over", so a
  503 signed the user out. Now `refreshSession()` rejects on a passing failure (503, network) and resolves `false` only
  for 401; `send()` fails the call with that error (React Query retries 5xx and network errors) and fires no
  unauthorized event; `accessToken()` rejects (the realtime connection retries). `AuthProvider`'s session restore
  treats a rejected refresh as "maybe signed in": `/me` then fails the same way and the existing "try again" page is
  shown instead of the sign-in; *retry* continues the session.
- **Docs**: `backend/README.md` section "Web.Bff and Identity on several pods" (keys, one-time re-sign-in, certificate,
  Redis down, owner death, running two gateways).
- **Tests**: `Web.Bff.Tests` +11 (two `Web.Bff` hosts on TestServer with the real `AddBffAuth`/`AddAuthRateLimiting`,
  one Testcontainers Valkey, a shared fake Identity that rotates single-use tokens, detects reuse, ends the session on
  revocation and counts calls): sign-in started on A, code exchanged on B, refresh on A; ring in Redis encrypted with
  the test certificate and without TTL; 4 concurrent refreshes (A, B, A, B) → **1** Identity call, same tokens, a late
  retry in the window gets them too; nothing in Redis holds a token, every `bff` key has a TTL; sign-out on B while A's
  refresh waits for Identity → successor withheld and revoked, old cookie 401 on both, still 1 call; sign-out with the
  older cookie after a refresh → old and new cookie 401 on both hosts without an Identity call; owner death (claim +
  expiring lock written directly) → B waits for the lock, 401, cookie deleted, **0** Identity calls; a caller that goes
  away does not cancel the shared call; Identity unreachable → 503, cookie kept, later refresh works; rate limit 4 →
  A, B, A, B pass, then 429 on both with `Retry-After`, one counter key of the expected shape. `RedisDownTests` (own
  container, stopped mid-test): refresh 503 on both pods with the cookie kept and 0 Identity calls, each pod then
  allows its own 3 sign-in starts (fallback) with exactly one Warning, sign-out 503; a pod started while Redis is down
  answers 503 (not 401) for a valid cookie. `ClientErrorTests` point Redis at an unreachable port (fallback, no
  Docker). `BB.Redis.Tests` +6: certificate required in Production / Staging, unreadable certificate, Development
  without certificate, encryption round trip, a disconnected ring fails in < 1 s. Whole solution: **595 tests in 31
  projects**, all green; build 0 warnings. Frontend: `httpClient.test.ts` +2 (503 after a 401 keeps the session and
  recovers; expired token + 503 → both parallel calls fail with 503, one refresh, no request without a token, no
  sign-out), new `AuthProvider.test.tsx` 2 (restore with 503 → "try again" → retry → signed in; 401 → signed out):
  **165 tests in 21 files** green; `typecheck` and `lint` clean.
- **Deviations / notes**: keys `claim`, `prev`, `next` added to the plan's `lock` / `result`; waiters poll instead of
  pub/sub (rare, bounded by the lock); fingerprints are hex SHA-256 (the Astra review's HMAC with a shared secret was
  not adopted: refresh tokens are 256-bit random, not guessable); the Lua scripts build keys from a prefix (fine on a
  single primary with Sentinel, not on Redis Cluster); when two pods start at the same moment on an **empty** ring, each
  may create its own first key; both end up in the ring, but a pod reads the other's key only after it re-reads the
  ring, so cookies may fail across those two pods for a while (a real rollout starts from an existing ring; the tests
  start pod B after pod A created the key; C6 should start its pods from an empty ring once to see it); Identity's application name is now `Company.Identity`.
- **Demo** (Identity, AuthZ, Inventory, Sales, Notification, Redis, Kafka, Oracle; Web.Bff **A** on 5016 behind Vite
  5173 and Web.Bff **B** on 5116 behind a second Vite on 5175 (`BFF_URL`); Browser pane):
  - After the switch the existing dev cookie was refused (`/bff/auth/refresh` 401) and the app showed the sign-in
    page: the one-time re-sign-in. Both rings appeared in Redis (`dev:dp:web-bff`, `dev:dp:identity`); Web.Bff and
    Identity started without Data Protection errors (the first start logged one "error reading the key ring" per pod,
    which led to the first-read wait in `CoordinationXmlRepository`).
  - The user signed in on 5173 (A: `/bff/auth/token` 200). A tab on 5175 (no access token in that origin) refreshed
    through **B** with A's cookie (200) and listed warehouses and customers through B.
  - Two tabs refreshing at the same moment: both tabs dropped their access token and reloaded at the same instant;
    A answered `/bff/auth/refresh` 200 (124 ms) and B 200 (61 ms) at 14:34:33, Identity logged exactly **one**
    `POST /connect/token` then; both tabs stayed signed in.
  - Sign-out on B: `/bff/auth/logout` 204 and one `POST /connect/revoke` at Identity; `dev:bff:revoked:*` written for
    the three fingerprints of the session's chain. Tab A (5173), forced to refresh, got 401 from A and showed the
    sign-in page.
  - Rate limit across the two live gateways (`/bff/auth/login`, `sign-in-flow` 30 / min): 15 on A + 15 on B passed,
    the 16th pair got 429 on both (`Retry-After: 28`); one counter `dev:ratelimit:sign-in-flow:<hash16>:<window>`.
  - Redis down, owner death and the sign-out race were shown by the tests only (not repeated in the browser).

### Phase C6: Many-pod verification

- **Deliverables:** `backend/docker-compose.multipod.yml` (or a script) running **2–3 instances** each of Inventory,
  Sales, Notification and `Web.Bff` from their Dockerfiles behind an nginx that load-balances round-robin and routes
  `/hubs` straight to Notification (emulating the production ingress, WebSocket upgrade, read timeout); a runbook
  section; results recorded in "As built".
- **Checks:** sign-in and refresh across pods; cache coherence across Inventory pods; realtime to clients on different
  Notification pods; stop one pod of each kind during use; restart Redis (cache and backplane recover, clients
  `resync`); rolling restart of each deployment with the app in use. Record what the user saw and recovery times.
- **Out of this phase:** load testing and the other multi-pod items of the review (outbox ownership, background jobs,
  migrations as a job, Oracle budget, readiness on Oracle) — they resume with the review rounds after this plan.

#### As built (phase C6, 2026-12-09)

- **Setup** (`backend/docker-compose.multipod.yml`, project `company-multipod`; runbook: `backend/README.md` "Many pods
  locally"): `inventory-api` ×3, `sales-api` ×2, `notification-api` ×3, `web-bff` ×3 (`deploy.replicas`), `identity-api`
  and `authz-api` ×1, built from their Dockerfiles (new `BFF/deploy/Dockerfile`; new `backend/.dockerignore` keeps
  `bin/`/`obj/` out of the context), behind `nginx:1.28.0-alpine` on `127.0.0.1:5180` (`backend/multipod/nginx.conf`):
  `/hubs/` → Notification (WebSocket upgrade, read/send timeout 120 s, no buffering), `/api|bff|identity/` → Web.Bff,
  the rest → `frontend/dist` with an `index.html` fallback. Upstreams are the service names re-resolved through Docker
  DNS every 2 s (`resolve`: a stopped pod leaves, a restarted one with a new address joins, like endpoints),
  `max_fails=1 fail_timeout=2s`, a failed connect is retried once on another pod (a sent POST never), access log path
  only (`$uri`) with the answering pod (`$upstream_addr`). Containers run as **Production**: `certs-init` (SDK image,
  `dotnet dev-certs https --export-path`) creates one self-signed test PFX in the volume `company-multipod-certs` for
  Data Protection (Web.Bff, Identity) and Identity's signing/encryption keys; Redis with its password; `Redis:Environment`
  `mp`; Oracle via `host.docker.internal`; the Kafka and Redis compose networks joined as external networks; Identity's
  issuer `http://identity-api:8080/`, login page and redirect URIs on `localhost:5180` (5173 kept registered too).
  Helpers: `multipod/status.sh` (readiness of every pod, asked from the nginx container: the .NET images have no curl),
  `multipod/rolling-restart.sh` (one pod at a time, waits for ready), `multipod/keyring-probe.sh` (every Web.Bff pod
  writes a sign-in cookie, every pod is asked to read it; no Identity call).
- **Forwarded headers (decision).** New `BB.Security/TrustedProxies.cs`: section `ForwardedHeaders` (`KnownNetworks`
  CIDR list, `KnownProxies`, optional `ForwardLimit`), added to `ForwardedHeadersOptions` (loopback stays trusted; an
  invalid entry stops the start). Web.Bff (`Ingress/IngressForwardedHeaders.cs`, right after observability, before
  authentication and the rate limiter) applies `X-Forwarded-For` / `-Proto` / `-Host`; BB.Web's
  `AddServiceApiDocs` (every service, Identity included) now uses the same trusted list (it trusted loopback only; the
  old TODO). Chosen: **trust by network, not by a single address** (ingress pods change address; production lists the
  pod CIDR, compose `172.16.0.0/12`, the Docker bridge range) and **only the right-most `X-Forwarded-For` entry**
  (`ForwardLimit` 1: the one our ingress appended, so a browser cannot pick its own bucket by sending the header).
  Without it every user behind the ingress shares one per-IP sign-in bucket, and Identity (behind Web.Bff in a
  container) built its sign-in `returnUrl` from `http://identity-api:8080/…` instead of the browser's origin.
  `BB.Web` now references `BB.Security`. Empty `ForwardedHeaders` placeholders in Web.Bff's and Identity's
  `appsettings.json`.
- **Bugs found and fixed:**
  1. *nginx header inheritance* (setup): a `proxy_set_header` inside a `location` dropped every server-level one, so
     Web.Bff/Identity got `Host: web_bff` and no `X-Forwarded-*`: sign-in looped (`login → authorize → /login → login`)
     until the sign-in rate limit answered 429. All headers are now set once at server level.
  2. *Access token in the ingress error log*: when a Notification pod stopped, nginx's error log wrote
     `recv() failed … GET /hubs/notification?access_token=eyJ…` (the error log always has the full request line; its
     format cannot be changed). The `/hubs/` location logs errors at `crit` only; the access log (path only) still
     records every hub connection. The README's production ingress note now says so.
  3. *Passive failure timeout longer than a rollout step*: with `fail_timeout=10s`, the first rolling restart of
     Web.Bff gave **3.5 s of 502** on every route (12:01:04.5–12:01:08, 31 requests): web-bff-1 and -2 were already
     back but still marked failed when web-bff-3 stopped ("no live upstreams"). Now 2 s (a step takes 3–4 s); the
     repeated rolling restart had no failure.
  4. *Empty key ring, pods starting together* (the C5 risk, real): three Web.Bff pods started at the same moment on
     a deleted `mp:dp:web-bff` each created a key (3 keys, created within 9 ms). Within Data Protection's reload window
     after start every pod still read every cookie (it reloads the ring for an unknown key id, `InAutoRefreshWindow`),
     but in a second run probed **3 minutes** later the cookie written by web-bff-1 was refused by web-bff-2 and -3 (a
     sign-in or refresh through those pods: "No sign-in in progress" / 401), until their 24-hour ring reload.
     `CoordinationXmlRepository` now serialises the first key: a read that finds the ring empty claims
     `{env}:dp:{ring}:first-key` (SET NX, 10 s); the holder creates and stores the key and releases the claim (Lua
     compare-and-delete), the others re-read every 100 ms until the key is there (a dead holder's claim expires; after
     30 s a waiter returns what it read, the old behaviour). Applies to Identity's ring too. Rotation keys are created
     days before activation, so they need no claim. Live re-run: see Checks.
- **Checks** (2026-12-09, 11:52–12:20 UTC; the signed-in Administrator in three tabs of the Browser pane; a request
  loop in one tab, 1 request / ~110 ms over `/api/inventory/warehouses`, `/api/sales/warehouses`,
  `/api/sales/customers`, `/bff/auth/me`, recording every status):

  | Check | What happened | Recovery / user-visible |
  |---|---|---|
  | Sign-in across pods | `account/login` on web-bff-1, `authorize` on web-bff-3, `token` (code exchange) on web-bff-2, `/me` on web-bff-1 | signed in normally |
  | 4 concurrent refreshes, one cookie | 4 × 200 on web-bff-2, -1, -2, -3 in 167–198 ms, same access token; Identity logged **one** `POST /connect/token` | nothing visible |
  | Two tabs refreshing at once (token removed, both reloaded by a `BroadcastChannel` message) | refresh 200 on web-bff-2 and web-bff-1 in the same second, one Identity call, both `/me` 200 | both tabs stayed signed in |
  | Cache coherence | 15 reads of a warehouse spread over the 3 Inventory pods (12/11/11 requests per pod in total), `PUT` on inventory-api-2, then 15 reads: **all** returned the new value, 590 ms from the PUT to the last read | — |
  | Realtime on different pods | three tabs, one WebSocket on each Notification pod (nginx `netstat`); partitions notification-1 `[1]`, -2 `[2]`, -3 `[0]`; creating a warehouse showed in the customer drop-down (via Kafka → Sales → `sales.warehouses`) **770 ms** after the POST and in both warehouse lists without a reload | — |
  | Stop one pod of each kind (`docker stop` inventory-1, sales-1, notification-1, web-bff-1 together) | stopped in ~1 s; 464 requests in the loop, **0 failures**, slowest 152 ms (nginx retried refused connects on another pod, Web.Bff's DNS no longer listed the stopped pods); the tab on notification-1 reconnected to notification-3; restarted pods came back with new addresses and got traffic again | none |
  | Redis restart (`docker stop` 11:59:37, `docker start` 11:59:52) | reads: 528 requests, **0 failures**, slowest 97 ms (cache bypassed, Oracle); refresh: 503 from 11:59:37 to 11:59:52, 200 again at 11:59:55; every pod logged one failed/restored per role; FusionCache `backplane re-connected` 11:59:53; Notification `sent resync to N local connections` 11:59:54; both list tabs refetched at 11:59:56.47; `mp:dp:web-bff` and `mp:dp:identity` intact (AOF); a PUT afterwards was coherent on all Inventory pods | the session survived; a page needing a refresh during the 15 s would have shown "try again" (C5), not the sign-in page |
  | Rolling restart, all four deployments (11 pods, 3–4 s each, 42 s) | first run: the 3.5 s of 502 (bug 3) and **one 403** on `/api/sales/customers` from sales-api-1 while its permission cache was still loading (reached before it was ready: Docker DNS, not readiness, decides; see §12); realtime tabs reconnected | after the fix (Web.Bff, Notification, Inventory again): 381 requests, **0 failures**, slowest 478 ms (a cold Inventory pod); each tab reconnected 1.0–2.7 s after its connection closed and refetched; a tab reconnecting onto the pod restarted next reconnected twice |
  | Empty Data Protection ring, 3 Web.Bff pods started at once | before the fix: 3 keys (probe at once: all read) and 2 keys (probe after 3 min: web-bff-1's cookie **refused** by web-bff-2 and -3), bug 4 | after the fix (images rebuilt, same steps, 12:14:34): **1 key**, claim released, probe after 3 min: all 3 × 3 read. Deleting the ring signs everyone out once (expected) |
  | Kill a Web.Bff pod hard during a refresh (Identity paused, refresh #1 to web-bff-1, #2 300 ms later to web-bff-3, `docker kill` web-bff-1, Identity resumed 3 s later) | #1: nginx **502** after 1.7 s (its own HTML page; a sent POST is not retried); #2 waited for the lock and answered **401 "Session ended" after 24.7 s**; web-bff-3 logged "claimed by a pod that stopped before storing the outcome"; Identity never received the token (no `/connect/token` after resuming) but the session ends anyway (by design: the BFF cannot know) | ~25 s of waiting, then the sign-in page (the refresh cookie was deleted, so every tab of that browser) |

- **Tests**: `Web.Bff.Tests` +10: `ForwardedHeadersTests` 7 (each browser its own bucket behind a trusted ingress; without
  the network one shared bucket; a client outside the networks cannot choose its address; only the right-most
  `X-Forwarded-For` entry; invalid network stops the start; a service behind Web.Bff sees the browser's origin and
  `/identity` prefix only when the gateway network is trusted, both ways) and `EmptyKeyRingTests` 3 (Testcontainers:
  four pods protecting at the same moment on an empty ring → one key, one key id, all payloads readable everywhere,
  claim released; a dead pod's claim delays the start only until it expires; an existing ring is read without a
  claim). The empty-ring test failed before the fix (2 keys) and passed 6 runs in a row after it. Whole solution:
  **605 tests in 31 projects**, all green; build 0 warnings. Frontend unchanged: 165 tests in 21 files green.
- **Deviations / notes**: two pods (not three) for Sales; Identity and Authorization single; Audit not in the compose
  file (its screens answer 502 there). The containers run as root (the .NET images' default user is not switched here)
  and the services that do not configure Data Protection log ASP.NET Core's "keys in a directory that may not be
  persisted" Warning at start (nothing of theirs is protected with it). `BB.Observability.Tests`'s
  `ElasticsearchUnavailableTests` and `BB.Caching.Tests`'s `RedisDownTests.Memory_still_caches_hits` each failed once
  while the 14 containers were running and passed when re-run (timing).

---

## 12. Still open

- **Production Redis server:** Valkey (BSD) or Redis (RSAL/SSPL/AGPL) — decide with whoever runs the cluster and legal.
  Self-hosted in Kubernetes (operator / chart) or managed.
- **Cache vs coordination instances in production:** recommended separate; confirm sizing.
- **Data Protection key ring storage:** Coordination Redis with AOF (this plan) vs a Kubernetes-mounted volume or Oracle,
  if operations does not want durable data in Redis.
- **Realtime after a crash between commit and invalidation:** the client may refetch a stale cached value; if a screen
  needs stronger freshness, invalidate from the service's own integration event as well (later).
- **Guaranteed notifications (inbox):** persisted per-user notifications in Notification (Oracle schema), unread count,
  fetch missed since last seen.
- **Devices** (cameras, gate barriers): commands with acknowledgement, timeout, idempotency, permission and audit; likely
  an edge agent at the site speaking the vendors' protocols and connecting out to the platform (SignalR .NET client or
  MQTT). Needs its own discussion and plan.
- **Autoscaling Notification** on connections per pod (needs a metrics pipeline).
- **Gateway output cache** for shared lookup routes (D2).
- **Hub subscriptions after a permission is revoked**: re-evaluate groups on permission snapshot changes instead of
  waiting for token expiry.
- From phase C6 (multi-pod verification):
  - **A Web.Bff pod killed during a refresh ends the session** after `RefreshLockTimeout` (~25 s of waiting, then the
    sign-in page), even when Identity never received the token (C6: it had not). Safe by design (a consumed token is
    never replayed); making it gentler needs Identity's help (e.g. an idempotency key on the refresh grant) — decide
    whether worth it.
  - **A request can reach a pod that is not ready yet** in the compose emulation (Docker DNS lists a container when it
    starts): a Sales pod answered 403 while its permission cache loaded. Kubernetes Services list only ready pods, so
    this needs the readiness probes in the Helm charts (and `preStop` + `terminationGracePeriodSeconds`, §6). Optional
    hardening: answer 503 instead of 403 while the permission cache is still loading, so such a request is retryable.
  - **Production ingress settings to carry into the Helm charts / ingress manifest**: `/hubs` straight to Notification,
    WebSocket upgrade, read timeout ≥ 60 s, no query strings in **any** ingress log (nginx's error log included),
    passive failure timeout shorter than a rollout step (or none, relying on endpoints), Web.Bff's
    `ForwardedHeaders:KnownNetworks` = the pod CIDR (also on the services, for Identity's redirects).
  - **Gateway errors are not problem details**: when no Web.Bff pod is reachable the ingress answers its own HTML 502;
    the frontend handles it as a passing failure but cannot show an error id. A JSON error page at the ingress is
    possible.
  - **Notification rolling restarts**: a client may reconnect onto the pod that restarts next and reconnect twice;
    `maxSurge`/`maxUnavailable` in the deployment (new pods first) avoids most of it.
  - **Container user**: the images run as root (the .NET images provide the `app` user; switch with `USER $APP_UID`
    when the Helm charts are written) and services without a configured key ring log Data Protection's
    "not persisted" Warning at start.
  - **Data Protection ring when all keys are expired or revoked**: the first-key claim covers an empty ring only; a ring
    whose keys are all unusable would again let pods create immediate keys at the same time. Not expected with
    automatic rotation (keys are renewed days ahead), noted for completeness.

---

## 13. Out of scope

- Email / SMS / push channels of the Notification service.
- Client-to-client messaging, presence, chat.
- Azure SignalR Service or any hosted realtime service.
- Caching in the browser beyond React Query (service workers, offline).
- The other items of PLATFORM-CHALLENGES.md and the Astra review (they resume after this plan).
