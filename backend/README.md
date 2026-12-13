# Company

Backend solution organised by Domain-Driven Design: one isolated service per bounded context.

| Folder | Content |
|---|---|
| `BuildingBlocks/` | Shared technical building blocks (`BB.*`). Must never reference a service. |
| `Services/` | Business services (Sales, Inventory, Payments). Each has `docs/`, `src/`, `tests/`, `deploy/`. |
| `Platform/` | Platform services (Identity, Authorization, Audit, ...) + the `Platform.*.Client` packages used by services. |
| `BFF/` | `Web.Bff`: Backend for Frontend built on YARP. |
| `Tests/` | `Solution.ArchitectureTests`: enforces isolation between services; building-block tests; `Grpc.LoadBalancing.Probe` (a test gRPC caller). |
| `Tools/` | Development and CI tools that play outside parties: `MockPartner` (a fake third party for the Integration service). |

Per service: `Domain` → `BB.Domain` only; `Contracts` → nothing; `Application` → `Domain` + `Contracts` + `BB.Application`;
`Infrastructure` → `Application` + `BB.Infrastructure` + `BB.Messaging`; `Api` (host) → `Application` + `Infrastructure` + `BB.Web/Security/Observability`.
Cross-service references are allowed **only** to another service's `*.Contracts` or a `Platform.*.Client` package.

Solution filters: `Sales.slnf`, `Inventory.slnf`, `Payments.slnf`, `Identity.slnf`, `Authorization.slnf`, `Audit.slnf`, `Notification.slnf`, `Workflow.slnf`, `Integration.slnf`.

```
dotnet build Company.sln
dotnet test Company.sln
```

## Error codes

Every failure is a numbered code `<CAT>-<SVC>-<NNNN>` (`BUS-SAL-0001`) from its owner's catalog
(`<Owner>/Errors/error-catalog.json`, listed in `backend/error-catalogs.json`), with English and Arabic messages. The
tool allocates numbers and regenerates the C# definitions, the frontend's constants and messages, and
`docs/reference/ERROR-CATALOG.md`; never type a code (Code rules Article 5, `ErrorRulesTests`):

```bash
# from the repository root
dotnet run --project backend/Tools/ErrorCatalog -- add --owner SAL --category VAL --name Customer.Note.TooLong \
  --kind Validation --field Note --en "Note can be at most {max} characters." --ar "يمكن أن تكون الملاحظة {max} حرفًا على الأكثر."
dotnet run --project backend/Tools/ErrorCatalog -- check     # also: generate, retire --code …, init (a new owner)
```

Step by step: [Recipe M](../.factory/rules-details/code/recipes/m-error-code.md). Every non-2xx answer of every
host is RFC 9457 Problem Details with `codes`, `details`, `traceId` (and `errors` for fields, `errorId` for a `500` /
logged `503`); the kind decides the status (Code rule 5.5).

## Reference example: Sales → Customers (full CRUD down to Oracle)

`React (Vite :5173) → /api/sales/* → Web.Bff (YARP :5016) → Sales.Api (:5087) → EF Core → Oracle (SALES schema)`

| Layer | Where |
|---|---|
| Domain | `Sales.Domain/Customers` (aggregate, id, errors, repository port), `Shared/ValueObjects/Email.cs`; error catalog `Sales.Domain/Errors/error-catalog.json` and its generated `SalesErrorCodes.g.cs` |
| Application | `Sales.Application/Features/Customers` (one folder per command/query + handler) |
| Infrastructure | `Sales.Infrastructure/Persistence` (`Configurations/`, `Repositories/`, `ReadModels/`, `Migrations/`, DbContext) |
| API | `Sales.Api/Endpoints/Customers/CustomerEndpoints.cs`, body in `Sales.Api/Requests/CustomerRequest.cs`; errors → RFC 9457 Problem Details with their codes via `result.ToProblem()` (`BB.Web/ResultHttpExtensions.cs` over `BB.Observability/Errors/ErrorProblems.cs`) |
| Gateway | `BFF/Web.Bff/appsettings*.json` → `ReverseProxy` |
| Frontend | `frontend/src/modules/sales/features/customers` |

Run it locally (dev only; the passwords below are throwaway local values):

```
docker run -d --name company-oracle -p 1521:1521 -e ORACLE_PASSWORD=OracleDev123 -e APP_USER=SALES -e APP_USER_PASSWORD=SalesDev123 gvenzl/oracle-free:23-slim-faststart
dotnet run --project Services/Sales/src/Sales.Api --launch-profile http   # applies EF migrations on start (Development)
dotnet run --project BFF/Web.Bff --launch-profile http
cd ../frontend && npm run dev                                             # open http://localhost:5173/sales/customers
```

- New migration: `dotnet ef migrations add <Name> --project Services/Sales/src/Sales.Infrastructure --startup-project Services/Sales/src/Sales.Api --output-dir Persistence/Migrations` (`dotnet tool restore` first).
- Regenerate the TS client after an API change (Web.Bff + Sales.Api running): `cd frontend && npm run generate:api`.
### Second example: Inventory → Warehouses (separate service, separate schema)

Same layering, in `Services/Inventory`: `Inventory.Domain/Warehouses`, `Inventory.Application/Features/Warehouses`,
`Inventory.Infrastructure/Persistence`, `Inventory.Api/Endpoints/Warehouses` + `Requests/WarehouseRequest.cs`.
Own Oracle user/schema `INVENTORY` (cannot see `SALES`), own API on :5071, routed by Web.Bff as `/api/inventory/*`.
Frontend: module `frontend/src/modules/inventory`, screen `/inventory/warehouses`.

```
docker exec company-oracle createAppUser INVENTORY InventoryDev123 FREEPDB1   # once, after the container is created
dotnet run --project Services/Inventory/src/Inventory.Api --launch-profile http
```

### Platform service: Identity (users, sign-in, our own tokens)

`Platform/Identity`, phase 1 of [docs/plans/AUTH-PLAN.md](../docs/plans/AUTH-PLAN.md). Same layering:
`Identity.Domain/Users` (aggregate, local credential, external login, password and lockout policies),
`Identity.Application/Features/Account` (sign-in, change password) and `Features/Users` (admin commands and queries),
`Identity.Infrastructure` (Oracle `IDENTITY` schema with the OpenIddict tables `OIDC_*`, password hasher, sessions),
`Identity.Api` (`OpenIdConnect/` server setup, `Endpoints/Account`, `Endpoints/Connect`, `Endpoints/Users`).
Own API on :5061, admin API routed by Web.Bff as `/api/identity/*`. Publishes `identity.users.v1` and
`identity.security-events.v1` through the outbox.

```
docker exec company-oracle createAppUser IDENTITY IdentityDev123 FREEPDB1   # once
dotnet run --project Platform/Identity/src/Identity.Api --launch-profile http   # migrations + seeded admin and web-bff client
```

- Web.Bff, Sales and Inventory need it running to validate tokens (signing keys from its JWKS).

- OpenIddict settings, and why: AUTH-PLAN §13 (spike report). The token endpoint re-reads the user on every refresh
  (disabled → refused) and enforces the 7-day session limit.
- Signing/encryption keys: development certificates in Development; `Identity:Keys:*` (PKCS#12 files) elsewhere.

### Platform service: Authorization (permissions, roles, user roles)

`Platform/Authorization`, phase 3 of [docs/plans/AUTH-PLAN.md](../docs/plans/AUTH-PLAN.md). Same layering:
`AuthZ.Domain` (`PermissionCatalog` per service with deprecation, `Roles` with the read-only system role, `UserAccess`
= copy of the Identity user + role assignments, `Services/EffectivePermissionsCalculator`),
`AuthZ.Application` (`Features/PermissionCatalog`, `Features/Roles`, `Features/UserAccess`, the snapshot publisher,
handlers for Identity's user events and the services' manifests, `Seeding/SystemRoles.cs`),
`AuthZ.Infrastructure` (Oracle `AUTHZ` schema, outbox, inbox consumers of `identity.users.v1` and
`authz.permission-manifests.v1`), `AuthZ.Api` (`Endpoints/Catalog`, `Endpoints/Roles`, `Endpoints/UserAccess`, seeding,
`Snapshots/SnapshotReconciler.cs`). Own API on :5063, routed by Web.Bff as `/api/authz/*`. Publishes
`authz.effective-permissions.v1` (compacted, key = user id) through the outbox.

```
docker exec company-oracle createAppUser AUTHZ AuthzDev123 FREEPDB1   # once
dotnet run --project Platform/Authorization/src/AuthZ.Api            # migrations + Platform Administrator role
```

- Bootstrapping: `AuthZ:Seed:AdministratorUserName` (`admin`) gets the system role "Platform Administrator" when
  Identity registers that local user; `AuthZ:Seed:Roles` lists extra ordinary roles for them (Development: the
  four Sales/Inventory permissions and the Workflow permissions, spelled out).
- Start Identity's events flowing first: AuthZ learns users only from `identity.users.v1`.

### Platform service: Audit (who did what, when)

`Platform/Audit`, built as [docs/plans/AUDIT-PLAN.md](../docs/plans/AUDIT-PLAN.md) (phases A to D). Same layering: `Audit.Domain`
(`AuditRecords`: append-only `AuditRecord` with entity, actor, changes and details; `AuditUsers`: copy of Identity's
users), `Audit.Application` (`Features/AuditRecords` search with keyset paging, record, entity history, facets;
`Features/AuditUsers` user picker; handlers of Identity's security and user events), `Audit.Infrastructure` (Oracle
`AUDITLOG` schema, inbox consumers of `identity.security-events.v1` and `identity.users.v1`), `Audit.Api`
(`Endpoints/AuditRecords`, `Endpoints/AuditUsers`, `Permissions/AuditPermissions.cs`). Own API on :5097, routed by
Web.Bff as `/api/audit/*`. Read only: no endpoint changes or deletes a record.

```
docker exec company-oracle createAppUser AUDITLOG AuditDev123 FREEPDB1   # once (AUDIT is reserved in Oracle)
dotnet run --project Platform/Audit/src/Audit.Api            # migrations, then consumes Identity's events
```

- Permissions: `Audit.Records.View` (data changes) and `Audit.SecurityEvents.View` (security events). Each endpoint
  needs one of them; results are filtered to the categories the caller holds. The system role "Platform
  Administrator" has both (restart Authorization once to sync an existing database).
- A new consumer group starts from the oldest message still in the topics, so security events published before the
  first start are stored too.
- Retention: `Audit:Retention` (`Days` 730, `Interval` one day, `BatchSize` 5000, `Enabled`). A background job deletes
  records older than `Days`, in batches, at startup and then every `Interval`; Development runs it every minute.
- The user picker's copy (`AUDITLOG.USERS`) keeps one row per user name: when Identity registers a user whose name an
  older copy has (for example after the Identity schema was recreated and `admin` came back with a new id), the older
  copy is dropped. A stale copy left by an older version stays until that user's next event; remove it by hand
  (`delete from AUDITLOG.USERS where ID = <old id>`). `AUTHZ.USERS` can hold the same stale row (see docs/plans/AUDIT-PLAN.md).
- The filter values (`GET /facets`) are cached in memory for 5 minutes: a new service or action appears in the filter
  lists within that time.

### Platform service: Workflow (generic workflow engine)

`Platform/Workflow` implements the generic workflow engine described in [docs/plans/WORKFLOW-PLAN.md](../docs/plans/WORKFLOW-PLAN.md). Same
layering, plus the client package a host references: `Workflow.Domain`, `Workflow.Contracts` (`WorkflowTopics`),
`Workflow.Application`, `Workflow.Infrastructure` (Oracle `WORKFLOW` schema, outbox, job lock; no Redis),
`Workflow.Api` (`Permissions/WorkflowPermissions.cs`, `Permissions/WorkflowRealtimeTopics.cs`) and
`Platform.Workflow.Client`. Web.Bff routes `/api/workflow/*` to the API on port 5067.
The [Workflow guide](Platform/Workflow/README.md) covers the API, background processing and Oracle migrations.

```
docker exec company-oracle createAppUser WORKFLOW WorkflowDev123 FREEPDB1   # once
dotnet run --project Platform/Workflow/src/Workflow.Api      # publishes its permission manifest
```

- Kafka: Workflow publishes `workflow.cases.v1`, `workflow.tasks.v1`, `workflow.jobs.v1` and `workflow.definitions.v1`
  through its outbox and reads `workflow.commands.v1` (group `workflow-service`, dead-letter twin
  `workflow.commands.v1.dlq`). The topics and the user `workflow-api` are declared in `deploy/kafka` and
  `docker-compose.kafka.yml`; a client system gets its own ACLs when it is registered (plan §7).
- Permissions: the `Workflow.*` codes of the plan. In Development the seed role "Sales and Inventory (local demo)"
  lists them for `admin`; a seed role is created once, so on an existing `AUTHZ` schema add them to that role by hand.
- Build and test it alone with `Workflow.slnf`.

### Platform service: Integration (third parties)

`Platform/Integration`, built as [docs/plans/INTEGRATION-PLAN.md](../docs/plans/INTEGRATION-PLAN.md) (phases I0-I9, done: skeleton,
storage, connector SDK, management API, the outbound sync path with Sales' tax-number verification, the outbound
async path with Sales' CRM upsert, partner webhooks that revoke tax numbers in Sales, partner queries, the
Integrations screen, and the purge jobs, metrics, alerts and many-pod checks of I9). `Integration.Domain` (connections with settings and per-operation policies,
encrypted secrets, capability bindings, partners, the calls log, async requests, inbound messages),
`Integration.Application` (`Features/Connectors`, `Connections`, `Bindings`, `Secrets`), `Integration.Infrastructure`
(Oracle `INTEGRATION` schema, AES-256-GCM secret protector, connector registry, config cache, seeding),
`Integration.Connectors.Abstractions` (the connector SDK: a connector references only it and `Integration.Contracts`),
`Integration.Connectors.MockPartner`, and three hosts: `Integration.Api` (management REST :5081, capability gRPC :5084),
`Integration.Worker` (:5082) and `Integration.Gateway` (:5083, partners only: webhooks from I5).
`Tools/MockPartner` (:5099) is the fake vendor the mockpartner connector talks to.

```
docker exec company-oracle createAppUser INTEGRATION IntegrationDev123 FREEPDB1   # once
dotnet run --project Tools/MockPartner --launch-profile http                       # :5099, Development only
dotnet run --project Platform/Integration/src/Integration.Api --launch-profile http # :5081/:5084, migrates and seeds
```

- Permissions: `Integration.Connections.View`, `Integration.Connections.Manage`, `Integration.Secrets.Manage`,
  `Integration.Payloads.View`, `Integration.Messages.Replay`.
- Master keys: `Integration:Secrets:Keys` (id, base64 of 32 bytes, exactly one `Active`). Development has a throwaway
  key; real environments get theirs from a Secret. Rotate: add a new active key, deploy,
  `POST /integration/secrets/re-encrypt`, then remove the old key. The app refuses to start while a stored secret uses
  a key id that is not configured.
- Development seed (`Integration:Seed`): the `mockpartner` connection (base URL http://localhost:5099, API key
  `mock-partner-dev-key`) and the bindings `party-verification` and `crm`. Only missing items are created.
- No API returns a secret value: connections list secret names and dates only.
- Live tests (two API instances on Oracle and Redis, the mock partner in memory):
  `$env:COMPANY_INTEGRATION_LIVE_TESTS=1; dotnet test Platform/Integration/tests/Integration.IntegrationTests`.
- **Sync capabilities (phase I3).** `integration.v1.PartyVerification/Verify` on the gRPC port (`Integration.Contracts/Protos`,
  service tokens with scope `integration.invoke`). Who may call what: `Integration:Callers:<client_id>:Capabilities`
  (Development: `sales-api` → `party-verification`, `crm`). Every call goes through one pipeline
  (`Integration.Infrastructure/Invocation/SyncInvoker.cs`): caller check, binding and connection from the cache,
  validation, budget = min(connection timeout, caller deadline − 250 ms), per-pod circuit breaker / one retry (reads
  only) / concurrency and rate limits from the connection's policy, idempotency keys for writes, one `INT_CALLS` row,
  metrics `integration_calls_total` and `integration_call_duration_seconds`. Business outcomes come back in `CallInfo`
  with status OK; a forbidden caller gets `PERMISSION_DENIED`.
- Callers use `Platform.Integration.Client`: `services.AddPlatformIntegrationClient(configuration)` (with `ServiceClient`
  and `Grpc:Clients:integration:Address = dns:///…:8081`), then `IIntegrationClient.PartyVerification.VerifyAsync`, which
  returns an `IntegrationResult<T>` (outcome, value, rejection, call id, error id; `ToProblem()` for HTTP).
- Calls log: `GET /integration/calls` (filters `connectionId`, `operation`, `direction`, `outcome`, `caller`, `correlationId`, `from`, `to`; cursor
  paging) and `GET /integration/calls/{callId}`; bodies only at the connection's `Masked` log level and with
  `Integration.Payloads.View`.
- Sales: a customer's tax number is verified on create/update when it is new or changed, and the save waits for the
  answer (`Sales:Customers:TaxNumberVerification` = `Required` (default) or `Off`). Mock partner numbers: ending `000` →
  not valid (422), `503` → registry down (503), `999` → slow (timeout); `PUT /admin/mode {"mode":"all503"}` on the mock.
- **Async requests (phase I4).** A caller enqueues with `IIntegrationClient.EnqueueAsync(operationId, request,
  new EnqueueOptions { CorrelationId, OrderingKey })`: one `IntegrationRequestMessage` into its own outbox, in the same
  transaction as its change (topic `integration.requests.v1`, key = ordering key). `Integration.Worker` (run it like the
  API: `dotnet run --project Platform/Integration/src/Integration.Worker --launch-profile http`, :5082) stores each request
  once in `INT_ASYNC_REQUESTS` (inbox dedupe; states Pending / WaitingRetry / Paused / Failed / Succeeded / Cancelled),
  and its pump leases due requests with `FOR UPDATE SKIP LOCKED` (`Integration:Async:Lease`, default 2 min; a crashed
  pod's requests are taken over when it runs out), one at a time per ordering key, with exponential back-off and jitter
  from the connection's policy (`RetryInitialDelayMs`, `RetryMaxDelayMs`, `MaxAttempts`). A disabled connection or
  binding pauses requests without counting attempts; they resume by themselves. Each attempt is an `INT_CALLS` row
  (`direction = AsyncAttempt`) and sends the request id as the vendor's idempotency key. Final states go through
  Integration's outbox to `integration.results.<service>.v1` (service = the caller's client id without `-api` /
  `-worker`); the caller handles them with `services.AddIntegrationResults<TDbContext>()` and
  `AddIntegrationResultHandler<THandler>(operationId)` (inbox dedupe, `IntegrationAsyncResult<T>`).
  Operators: `GET /integration/async-requests` (filters `state`, `operation`, `caller`, `correlationId`, cursor),
  `GET /integration/async-requests/{id}` (payload and result with `Integration.Payloads.View`, the attempt calls),
  `POST …/{id}/replay` (Failed only) and `POST …/{id}/cancel` (before the end): `Integration.Messages.Replay` and an
  `Idempotency-Key`, 409 in a wrong state, audited (`INT_ASYNC_REQUEST_ACTIONS`).
- Sales: a customer whose tax number is Verified is sent to the CRM (`crm.upsert-customer`) on create, and on update
  when its name, e-mail, tax number, status or legal name changed; the result stores `CrmCustomerId` (in the DTO).
  `Sales:Customers:CrmSync` = `Enabled` (default) or `Off`. Mock partner CRM: `PUT /crm/customers/{ref}` keeps one effect
  per `Idempotency-Key`; modes `all503`, `reject` (422), `slow` (applies, then answers after `SlowDelay`); a tax number
  ending `503` → 503; `GET /admin/crm/{ref}` (record with the names in order) and `GET /admin/crm-keys`.
- **Partner webhooks (phase I5).** Partners send `POST /partners/v1/events/{eventType}` to `Integration.Gateway` (run it
  like the API: `dotnet run --project Platform/Integration/src/Integration.Gateway --launch-profile http`, :5083) with
  `X-Partner-Key`, `X-Partner-Timestamp` (Unix seconds, ±5 min), `X-Partner-Event-Id` and
  `X-Partner-Signature: sha256=<hex HMAC-SHA256(secret, timestamp + "." + body)>`: the partner guide is
  [Platform/Integration/docs/PARTNER-GUIDE.md](Platform/Integration/docs/PARTNER-GUIDE.md). Body ≤ 256 KB (413), per-partner
  rate limit per pod (429 + `Retry-After`), optional IP allow-list; every other refusal is a bare 401 (the reason is only
  logged). Stored once per partner + event id in `INT_INBOUND_MESSAGES` → 202 `{receiptId}`; a resend → 200 with the same
  receipt; no connector code runs in the request. The worker's inbound pump (`FOR UPDATE SKIP LOCKED`) maps each with the
  connector's `IInboundEventHandler` and publishes an `IntegrationInboundEvent` on `integration.inbound.<capability>.v1`
  through the outbox (Processed), or marks it Failed with an error id. Partners and keys:
  `GET /integration/partners`, `GET|PUT /integration/partners/{id}`, `POST …/{id}/enable|disable`;
  `POST …/{id}/keys` (`Integration.Secrets.Manage`; the secret is in this answer only, `Cache-Control: no-store`, at most
  two active keys) and `POST …/{id}/keys/{keyId}/revoke`. Inbound messages: `GET /integration/inbound` (filters
  `partner`, `eventType`, `state`, `eventId`, cursor), `GET /integration/inbound/{receiptId}` (masked body with
  `Integration.Payloads.View`), `POST …/{receiptId}/replay` (Failed only, `Integration.Messages.Replay`,
  `Idempotency-Key`, audited). Development seed: partner `mockpartner` with key `pk-mockpartner-dev` (secret
  `mock-partner-webhook-dev-secret`). Try it: `POST http://localhost:5099/admin/send-webhook {"taxNumber":"300123456700003"}`
  on the mock partner (it signs and sends; options `reason`, `eventId`, `eventType`, `keyId`, `secret`,
  `timestampOffsetSeconds`, `tamperBody`).
- **Partner queries** (phase I6, D15): `GET /partners/v1/queries/{queryName}?…` on the Gateway, the same headers and
  checks, the signature over `timestamp + "." + method + path + query` (no body, no event id). A signed query the partner
  may not ask → 403 (checked after the signature, so unsigned callers learn nothing); bad parameters → 400 with the
  connector's reason; path + query over 2 KB → 414. The connector's `IInboundQueryHandler` answers within
  `Integration:Gateway:QueryTimeout` (5 s); it reaches a business service only through an SDK port
  (`ICustomerDirectory`), which the Gateway implements over the service's internal gRPC API with its own service token
  (`ServiceClient` = `integration-gateway`, scope `sales.internal`, `Grpc:Clients:sales` = `dns:///` round-robin over every
  Sales pod, the partner's deadline passed on). Sales down or too slow → 503 with an `errorId`. One `INT_CALLS` row per
  query (direction `InboundQuery`). mockpartner's `customer-status` →
  `sales.internal.v1.SalesInternal/GetCustomerStatusByTaxNumber` → `{ "exists": true, "status": "verified" }` (no other
  customer data). Try it: `GET http://localhost:5099/admin/query-customer?taxNumber=300123456700003` on the mock partner
  (options `queryName`, `keyId`, `secret`, `timestampOffsetSeconds`, `tamper`).
- Sales: `services.AddIntegrationInboundHandler<PartyVerificationRevoked, …>(…)` consumes
  `integration.inbound.party-verification.v1`; every customer with the revoked tax number becomes `Revoked` (audited,
  one realtime change each on `sales.customers`, the customer list refreshes by itself).
- **Jobs, metrics and alerts (phase I9).** `Integration.Worker` is a `BB.Jobs` job server on the `INTEGRATION` schema
  (`HF_*`, `JOB_*`; `dotnet Integration.Worker.dll --migrate` creates both, as the Helm migration Job does):
  `integration.calls.purge` (`INT_CALLS` older than 30 days, 02:45 UTC), `integration.history.purge` (finished async
  requests and handled inbound messages older than 90 days, with their actions, 03:00), `integration.messaging.purge`
  (sent outbox and handled inbox rows older than 7 days, 03:15) and `integration.jobs.history-purge`. Each takes
  `olderThanDays` / `batchSize` when run by hand. Permissions `Integration.Jobs.View` / `Integration.Jobs.Manage`
  (declared by Integration.Api); Web.Bff routes `jobs-integration*` to cluster `integration-worker`
  (`http://localhost:5082/` locally), and Administration → Background jobs shows Integration. Metrics:
  `integration_async_pending{operation,state}` and `integration_inbound_failed_current` (counted by the worker every
  30 s), the dashboard's Integration row (incl. gRPC calls per answering pod) and five alerts ([METRICS.md](../docs/reference/METRICS.md)).
- **Management API through Web.Bff (phase I7).** The React app calls `/api/integration/...`; Web.Bff (routes
  `integration`, `integration-openapi`, `integration-swagger`, cluster `integration` = `http://integration-api:8080/`,
  local `http://localhost:5081/`) strips only `/api`, so the service's routes stay `/integration/...`. Never the gRPC port
  (an architecture test checks the route table). OpenAPI: one public document,
  `http://localhost:5016/api/integration/openapi/v1.json` (server URL `…/api`; strict numbers, string enums, every answer
  typed, an `operationId` per route), and "Integration" in the gateway's Swagger UI (http://localhost:5016/swagger).
  `GET /integration/overview` (View): per connection enabled, `health` (`Healthy` / `Degraded` / `Failing` / `Unknown` /
  `Disabled`, from the newest call or test and the circuit state found in the calls log), last test, calls and failures
  (Unavailable / Timeout) in 24 h, async `WaitingRetry` / `Paused` / `Failed`, failed inbound messages of its connector's
  partners, `badges` (`disabled`, `circuitOpen`, `notBound`), plus `totals` of the queues. `GET /integration/callers`
  (View, read-only): `Integration:Callers` with each caller's capabilities, `unknownCapabilities` (typos) and its results
  topic. Every DTO the UI acts on carries `actions` from the caller's permissions and the row's state: connections
  (`enable`/`disable`, `editSettings`, `editPolicies`, `test`, `setSecrets`), overview cards (`enable`/`disable`, `test`),
  bindings (`edit`), partners (`enable`/`disable`, `edit`, `createKey` while fewer than two keys are active), keys
  (`revoke`), async requests (`replay` when Failed, `cancel` before the end, `viewPayloads`), inbound messages (`replay`
  when Failed, `viewPayloads`). The Gateway gets its Sales service token right after start (`ServiceTokenWarmUp`), so
  the first partner query does not wait for Identity.

### Enforcing permissions in a service (`Platform.Authorization.Client`)

```csharp
// Program.cs, after AddPlatformAuthentication(...)
builder.Services.AddPlatformAuthorization(builder.Configuration, SalesPermissions.Declare);
...
app.MapPlatformReadiness();                     // /health/ready: 200 once every user's permissions were read
app.MapCustomerEndpoints();
app.VerifyEveryEndpointRequiresAPermission();   // startup fails if an endpoint has no permission and is not AllowAnonymous

// an endpoint (several codes = any of them)
group.MapGet("/", ListCustomers).RequirePermission(SalesPermissions.CustomersView, SalesPermissions.CustomersManage);
```

- `XxxPermissions.Declare(PermissionsRegistry)` lists the codes (`<Service>.<Resource>.<Action>`) with English and
  Arabic names; the manifest is published to `authz.permission-manifests.v1` at every start.
- The snapshot topic is read whole by every instance (no committed consumer group), so the cache is complete on each
  instance. Fail closed: unknown user, missing permission or cache still loading → `403`.
- Needs the `Kafka` section (`BootstrapServers`, `ClientId`). Web.Bff uses it without declarations, for `/bff/auth/me`.

### API documentation (Swagger UI, Development only)

| URL | What |
|---|---|
| http://localhost:5016/swagger | All services on one page (gateway), pick one in "Select a definition" |
| http://localhost:5016/api/sales/swagger, http://localhost:5016/api/inventory/swagger, http://localhost:5016/api/identity/swagger, http://localhost:5016/api/authz/swagger, http://localhost:5016/api/audit/swagger, http://localhost:5016/api/workflow/swagger | One service, through the gateway |
| http://localhost:5087/swagger, http://localhost:5071/swagger, http://localhost:5061/swagger, http://localhost:5063/swagger, http://localhost:5097/swagger, http://localhost:5067/swagger | One service, direct |
| `<service>/openapi/v1.json` | The OpenAPI document (also what orval reads) |

- Set up once in `BB.Web/ApiDocumentationExtensions.cs` (`AddServiceApiDocs`, `UseGatewayForwardedHeaders`, `MapServiceApiDocs`); a new service calls these three in `Program.cs`.
- The gateway sends `X-Forwarded-Prefix: /api/<service>`, so the document's server URL and "Try it out" go through Web.Bff.
- Describe endpoints with `WithSummary`/`WithDescription`/`Produces*` and `[Description]` on request records (see `CustomerEndpoints.cs`).

- The API calls need a bearer access token (see Sign-in below); the documents and Swagger UI are public.

### Sign-in: Web.Bff + BB.Security (auth plan phase 2)

| Piece | Where |
|---|---|
| Token validation in every service and the gateway (JwtBearer, Authority = Identity issuer, audience `company-api`, fallback policy = authenticated) | `BuildingBlocks/BB.Security` (`AddPlatformAuthentication`, `UsePlatformAuthentication`); settings section `Authentication` |
| Current user port / implementation | `BB.Application/Security/ICurrentUser.cs` / `BB.Security/HttpCurrentUser.cs` |
| `/bff/auth/login`, `/token`, `/refresh`, `/me`, `/logout` (client `web-bff`, code + PKCE, refresh cookie, single-flight refresh) | `BFF/Web.Bff/Auth/`; settings section `BffAuth` |
| Rate limits (sign-in, sign-in flow, refresh per IP; browser error reports per user) | `BFF/Web.Bff/RateLimiting/AuthRateLimiting.cs`; settings section `RateLimiting` |
| Gateway routes: `/api/*` need a token; `/api/<svc>/openapi`, `/api/<svc>/swagger`, `/identity/connect/authorize`, `/identity/account/*` are public | `BFF/Web.Bff/appsettings.json` → `ReverseProxy` |
| Sign-out ends the whole session in Identity | `Identity.Api/OpenIdConnect/EndSessionOnRevocation.cs` |

- Issuer: `Identity:Issuer` (`http://localhost:5061/`) is also `Authentication:Authority` of Web.Bff, Sales and Inventory.
  Browsers reach Identity only through the gateway paths above; details and reasons in AUTH-PLAN §10 and the phase 2 report.
- A new endpoint needs a token by default, and a permission (`.RequirePermission(...)`, see above) or the service does
  not start. Mark a public one with `.AllowAnonymous()` (as `/health`).
- Several Web.Bff pods share their state in the Coordination Redis (no sticky sessions; see "Web.Bff and Identity on
  several pods" below).

## Service-to-service calls: the communication standard and gRPC (`BB.Grpc`)

Who talks to whom, and how ([docs/plans/INTEGRATION-PLAN.md](../docs/plans/INTEGRATION-PLAN.md) D22). It applies to every service.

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

**Serving gRPC** (Sales is the first: `sales.internal.v1.SalesInternal`, proto in `Sales.Contracts/Protos`):

```csharp
builder.AddPlatformGrpcServer();       // Grpc:Port (8081 in containers, 5086 for Sales locally), HTTP/2 only
...
app.MapPlatformGrpcService<SalesInternalGrpcService>().RequireServiceCaller("sales.internal");
```

- Its own port, HTTP/2 only (h2c). REST, health and `/metrics` stay on 8080; each port answers 404 to the other kind of
  request. No ingress and no Web.Bff route ever reaches it (architecture test).
- Service tokens only: `Authentication:ServiceAudience` (`sales`) and the scope; a user token is refused
  (`UNAUTHENTICATED` / `PERMISSION_DENIED`). `VerifyEveryEndpointRequiresAPermission()` accepts `RequireServiceCaller`.
- Interceptors: per-pod metrics `grpc_server_calls_total{service,method,status,pod}` and log labels
  `labels.grpc_service` / `labels.grpc_method`; an unexpected exception → `INTERNAL` with an `error-id` trailer,
  `ErrorInfo(SYS-PLT-0001)` and one error log; `IGrpcRequestValidator<T>` → `INVALID_ARGUMENT` with one `SYS-PLT-0009`
  per field; a failed `Result` → `throw result.ToRpcException()` (a `google.rpc.Status` with one `ErrorInfo` per code),
  read back on the client with `exception.ToResult()` (.factory/rules-details/code/messaging-integration.md §7).
- Development only: reflection and `grpc.health.v1` for `grpcurl` (HOW-TO-RUN §2.5).

**Calling gRPC** (`AddPlatformGrpcClient`, the only way; an architecture test forbids `GrpcChannel` and
`AddGrpcClient` elsewhere):

```csharp
builder.Services.AddPlatformGrpcClient<SalesInternal.SalesInternalClient>("sales", audience: "sales", scope: "sales.internal");
```

| Setting | Value |
|---|---|
| `Grpc:Clients:<target>:Address` | `dns:///<release>-grpc.<namespace>.svc.cluster.local:8081` (the **headless** Service: every ready pod); compose `dns:///sales-api:8081`; `http://localhost:<port>` in Development only, anything else stops the start |
| Balancing | round-robin **per call** over every resolved pod, DNS refreshed every 15 s and at once on a failed connection |
| `Grpc:Clients:<target>:Timeout` | deadline of a call that sets none (5 s); inside a gRPC call the incoming deadline and cancellation apply |
| `Grpc:Clients:<target>:ConnectTimeout` | opening a connection to one pod (default 1 s, or half of `Timeout` when shorter; at most half of `Timeout`): a pod that went away fails the attempt fast with `UNAVAILABLE`, which is retried on another pod, instead of using up the deadline (phase I9) |
| Retries | `UNAVAILABLE` only, only methods marked `option idempotency_level = NO_SIDE_EFFECTS` / `IDEMPOTENT`, up to `MaxAttempts` (3), on another pod |
| Circuit breaker | per target: 50 % failures of ≥ 20 calls in 30 s → `UNAVAILABLE` at once for 15 s |
| `ServiceClient:ClientId` / `ClientSecret` | the deployable's machine client at Identity; tokens (5 min) are cached and renewed at 80 % |

Identity seeds the machine clients and their scopes from `Identity:MachineClients` / `Identity:ServiceScopes`
(development values in its appsettings.Development.json, two secrets per client while one is rotated). Contracts are
linted and checked for breaking changes by Buf (`backend/buf.yaml`, CI job `protos`).

**Proof that calls spread over every pod** (phase I1): `sh multipod/grpc-lb-check.sh` from `backend/` starts Identity
and three Sales replicas of `docker-compose.multipod.yml`, then runs two callers (`Tests/Grpc.LoadBalancing.Probe`,
profile `grpc-probe`) through the checks of the plan's §5.3: the spread of 3,000 calls, a scale-out from 2 to 3 under
load, one pod stopped under load and a rolling restart under load (no failed call), and the service-token checks
against the real Identity. Results of the last run are in the plan's "As built (phase I1)".

The same for Sales → Integration (phase I3): with `integration-api` ×2 and `mockpartner` up, the probe's `integration`
mode calls `PartyVerification/Verify` through `Platform.Integration.Client` with Sales' machine client and prints the
calls each Integration pod answered (from every pod's `/metrics`):

```
docker compose -f docker-compose.multipod.yml --profile grpc-probe run --rm -e Probe__Mode=integration -e Probe__Calls=2000 \
  -e ServiceClient__ClientId=sales-api -e ServiceClient__ClientSecret=sales-api-dev-secret \
  -e Grpc__Clients__integration__Address=dns:///integration-api:8081 grpc-probe
```

The mockpartner connection must point to `http://mockpartner:8080` for the containers (Production allows only the
connector's hosts); the development run of Integration.Api seeds http://localhost:5099.

## Kafka example: Inventory → Sales (warehouse events)

When a warehouse is created, changed or deleted in **Inventory**, **Sales** learns about it through Kafka and keeps its
own copy (`SALES.WAREHOUSES`). The customer form in Sales offers that copy as the **Default warehouse** drop-down, so a
warehouse added in `/inventory/warehouses` appears in `/sales/customers` within about a second, and Sales never calls Inventory.

```
Inventory.Api ── one transaction ──► INVENTORY.WAREHOUSES + INVENTORY.OUTBOX_MESSAGES
                                            │ OutboxPublisher (background, woken on commit)
                                            ▼
                  Kafka topic inventory.warehouses.v1  (3 partitions, key = warehouse id)
                                            │ consumer group sales-service
                                            ▼
Sales.Api  InventoryWarehouseEventsConsumer ── one transaction ──► SALES.WAREHOUSES + SALES.INBOX_MESSAGES
                                            ▼
                  GET /api/sales/warehouses  →  drop-down in the customer form
```

| Piece | Where |
|---|---|
| Kafka + Kafka UI (Docker, KRaft, no ZooKeeper) | `docker-compose.kafka.yml` |
| Shared mechanics: outbox, publisher, producer, inbox consumer base, options | `BuildingBlocks/BB.Messaging` (`IOutbox` port in `BB.Application/Messaging`) |
| Published contract (topic + events) | `Inventory.Contracts/Topics.cs`, `Inventory.Contracts/IntegrationEvents/` |
| Producer side | handlers in `Inventory.Application/Features/Warehouses/Commands/*` call `outbox.Enqueue…` before `SaveChanges` |
| Consumer side | `Sales.Infrastructure/Messaging/Consumers/InventoryWarehouseEventsConsumer.cs` → `Sales.Application/IntegrationEventHandlers/Inventory/WarehouseEventsHandler.cs` |
| Sales' copy | `Sales.Domain/Warehouses`, read API `Sales.Api/Endpoints/Warehouses` |
| Frontend | `frontend/src/modules/sales/features/customers` (drop-down + "Default warehouse" column) |

Guarantees: an event is sent **if and only if** the change was committed (outbox); delivery is at-least-once and the
consumer drops redeliveries by message id (inbox); one warehouse's events stay in order (same key → same partition);
late, older events are ignored (`LAST_EVENT_AT_UTC`). If Kafka is down, Inventory still works and the outbox catches up later;
if Sales is down, it reads what it missed when it starts.

Run it (on top of the steps above):

```
docker compose -f docker-compose.kafka.yml up -d     # broker on localhost:9092, Kafka UI on http://localhost:8080
dotnet run --project Services/Inventory/src/Inventory.Api --launch-profile http   # migration adds OUTBOX_MESSAGES
dotnet run --project Services/Sales/src/Sales.Api --launch-profile http           # migration adds WAREHOUSES, INBOX_MESSAGES
```

- Warehouses created before Kafka was set up (or after `docker compose down`) are not in Sales yet: call
  `POST /api/inventory/warehouses/republish` once (Swagger) to resend every warehouse.
- Watch it: the logs show `Published WarehouseCreated … [partition p @ offset o]` (Inventory) and `Consumed …` (Sales);
  Kafka UI shows the topic's messages and the `sales-service` group's lag.
- Settings: section `Kafka` in each service's appsettings (`BootstrapServers`, `ClientId`, `ConsumerGroupId` for consumers).

## Redis (Valkey) for caching and coordination

A Redis-compatible server joins the platform in **two roles** (design: [docs/plans/CACHING-REALTIME-PLAN.md](../docs/plans/CACHING-REALTIME-PLAN.md) §4):

| Role | Setting | Holds | Server behaviour (production) |
|---|---|---|---|
| **Cache** | `Redis:Cache` | `BB.Caching` L2 entries (phase C2) | evictable (`allkeys-lru`), no persistence: losing it only makes reads slower |
| **Coordination** | `Redis:Coordination` | FusionCache and SignalR backplanes, Data Protection key rings, BFF refresh locks, rate-limit counters (phases C2–C5) | `noeviction` + AOF: Data Protection keys must never be lost |

In development **one container serves both roles** with the Coordination settings (`noeviction`, `appendonly yes`);
cache entries still expire by their TTL. Production splits the roles by configuration only.

```
docker compose -f docker-compose.redis.yml up -d     # start Valkey (localhost:6379) and RedisInsight (http://localhost:5540)
docker compose -f docker-compose.redis.yml stop      # stop, keep the data
docker compose -f docker-compose.redis.yml down      # remove the containers, keep the data (volume company-redis-data)
docker compose -f docker-compose.redis.yml down -v   # remove the containers AND delete the data
```

| | Where | Dev password |
|---|---|---|
| Valkey `9.2.2-alpine` (`company-redis`) | `localhost:6379` (bound to `127.0.0.1` only) | `RedisDev123` (compose variable `REDIS_PASSWORD`) |
| RedisInsight `3.10.2` (`company-redisinsight`) | http://localhost:5540 | — |

- RedisInsight asks you to accept its terms on the first visit; after that the database **company-redis (dev)** appears
  on its own (pre-configured in the compose file).
- Services: section `Redis` in `appsettings.Development.json` of Inventory, Sales, Audit, Web.Bff and Identity
  (`Environment` = the key prefix `dev`, and one connection string per role). Inventory, Sales and Audit use it through
  `BB.Caching` (phase C2); Web.Bff and Identity keep their Data Protection key rings there, and Web.Bff its refresh
  coordination and rate-limit counters (C5, below).
- Code: `BuildingBlocks/BB.Redis`. `services.AddPlatformRedis(configuration)` validates the section (outside Development
  the prefix, both connection strings and a password are required, or the service does not start), opens one
  multiplexer per role at startup **in the background** (`abortConnect=false`: a service starts while Redis is down),
  exposes `IRedisConnections` and `RedisKeyspace` (every key and channel starts with `{env}:`), logs
  `Redis Cache connected / … failed / … restored` once per change, never per retry, and adds the health check `redis`,
  which is **never part of `/health/ready`**. Only `BB.Caching`, Notification, `Web.Bff` and Identity may reference it.
- Try it: with a service that calls `AddPlatformRedis`, `docker stop company-redis` logs one `failed` line per role and
  `docker start company-redis` one `restored` line per role, while the service keeps answering.

### Web.Bff and Identity on several pods (shared state in `Redis:Coordination`)

Phase C5 of [docs/plans/CACHING-REALTIME-PLAN.md §8](../docs/plans/CACHING-REALTIME-PLAN.md#8-webbff-and-identity-on-shared-state):
every Web.Bff pod and every Identity pod can serve any request, no sticky sessions.

| State | Key(s) | What it gives |
|---|---|---|
| Data Protection key ring of Web.Bff (app name `Company.Web.Bff`, cookies `company.signin` / `company.refresh` unchanged) | `{env}:dp:web-bff` (a list, **no TTL**) | a cookie issued by one pod is read by every other pod; a rolling deploy keeps cookies readable |
| Data Protection key ring of Identity (`company.identity` sign-in cookie, app name `Company.Identity`) | `{env}:dp:identity` | its own ring, never shared with Web.Bff |
| Refresh single-flight | `{env}:bff:refresh:{sha256}:claim` / `:lock` / `:result` / `:prev` / `:next`, `{env}:bff:revoked:{sha256}` (all with a TTL) | one call to Identity per refresh token across all pods; both tabs get the same tokens; sign-out revokes the whole chain on every pod |
| Rate-limit counters | `{env}:ratelimit:{policy}:{hashed partition}:{window}` (TTL = the window) | a limit counts across all pods |

- **One-time re-sign-in after the switch.** The cookies made before C5 were encrypted with each process's own key ring
  (on disk, per machine user). The shared ring in Redis does not have those keys, so after updating, everyone signs in
  once more (in development: open the app, you land on the sign-in page). Wiping the dev Redis volume
  (`down -v`) has the same effect, every time: the key ring is gone.
- **First key of an empty ring**: when pods start together on an empty ring (new environment, deleted ring), one pod
  claims `{env}:dp:{ring}:first-key` and creates the key, the others wait for it (C6: without this each pod made its own
  key and, a few minutes later, refused the others' cookies).
- **At-rest encryption outside Development** (`DataProtection` section): `CertificatePath` (a PFX with an RSA key, in
  Kubernetes a mounted secret) and `CertificatePassword`; without them Web.Bff and Identity **do not start** outside
  Development. After rotating the certificate, list the old one in `DataProtection:PreviousCertificates`
  (`path` or `path|password`) until the keys it protected have expired (90 days). In Development no certificate is
  needed (keys are stored unencrypted in the local Redis).
- **Redis down**: refresh answers `503` and keeps the cookie (the frontend shows "try again", it does not sign out);
  Identity is not called. Sign-out still asks Identity to revoke but answers `503` (cookie kept) because the revocation
  could not be stored for the other pods. Rate limits fall back to each pod's own windows (one Warning per outage).
  Key rings already loaded keep working; a pod that starts while Redis is down answers `503` on `/bff/auth/*` until it
  can read its ring.
- **A pod dies while refreshing** (after Identity may have used the token): the other requests for that token wait for
  its lock (`BffAuth:RefreshLockTimeout`, 25 s, must be longer than `BffAuth:IdentityRequestTimeout`, 15 s) and then
  answer `401`. The token is never sent to Identity a second time; the user signs in again.
- Run two gateways locally: `dotnet run --project BFF/Web.Bff --launch-profile http` (5016) and
  `dotnet run --project BFF/Web.Bff --launch-profile http -- --urls http://localhost:5116`, plus a second frontend
  `BFF_URL=http://localhost:5116 npx vite --port 5175 --bypass-lock` in `frontend/`. Cookies are per host, not per
  port, so a sign-in on http://localhost:5173 (gateway A) is continued by http://localhost:5175 (gateway B).
- `Tests/Web.Bff.Tests` (two gateways on one Testcontainers Valkey, a fake Identity that counts calls): **Docker must be
  running**.

### Service caching (BB.Caching)

Each service caches its own reads ([docs/plans/CACHING-REALTIME-PLAN.md §5](../docs/plans/CACHING-REALTIME-PLAN.md#5-caching-bbcaching)):
`services.AddPlatformCaching(configuration, "inventory")` (called in the service's `Add<Service>Infrastructure`) gives
code Microsoft's `HybridCache`, implemented by FusionCache: memory (L1, 60 s) → `Redis:Cache` (L2, 10 min) → the
source, plus a backplane on `Redis:Coordination` that drops the other pods' memory copies when one pod invalidates.

| Service | Cached | Tag | Invalidated |
|---|---|---|---|
| Inventory | warehouse by id, warehouse list pages without a search | `inventory:warehouses` | after the commit of create / update / delete / republish |
| Sales | active warehouses (customer form drop-down) | `sales:warehouses` | after the inbox save of each Inventory warehouse event |
| Audit | `/facets` (5 min) | `audit:facets` | not invalidated (TTL only) |

- Where: a decorator of the read store in `<Service>.Infrastructure/Caching/` (`CachedWarehouseReadStore`), Oracle read
  store registered as its keyed `source`. Keys with `CacheKey.For("warehouse", 1, id)`; in Redis they read
  `dev:cache:inventory:warehouse:v1:<id>` (plus FusionCache's `:v2` wire-format suffix). Bump the version when a cached
  DTO changes shape.
- Invalidation: command handlers call `ICacheInvalidator.InvalidateAsync("<service>:<entities>")` (BB.Application) **after**
  `SaveChangesAsync`; a projection does it in `AfterSaveAsync` (called by `KafkaInboxConsumer` after the inbox save).
- Defaults in the optional `Caching` section (`MemoryDuration`, `DistributedDuration`, fail-safe, timeouts; see
  `CachingOptions`), validated at startup.
- Redis down: reads go straight to Oracle (the cache role fails fast, then a 5 s circuit breaker), memory keeps caching,
  fail-safe answers with the last value if Oracle fails too. Nothing fails because of Redis. Writes during the outage
  still invalidate the pod's own memory; other pods may serve their memory copy until it expires (≤ 60 s). When Redis
  returns, FusionCache's auto-recovery replays the queued invalidations to Redis and the other pods.
- See it: with EF command logging on (Development), a cached read logs no SQL; RedisInsight shows the `dev:cache:*`
  keys; `docker stop company-redis` and the lists still answer.
- `Tests/BB.Caching.Tests` start a throw-away Valkey with Testcontainers: **Docker must be running** for `dotnet test`.

### Realtime: Notification service (SignalR)

`Platform/Notification`, built as [docs/plans/CACHING-REALTIME-PLAN.md §6](../docs/plans/CACHING-REALTIME-PLAN.md) (phase C3). A
service tells the browser "this changed, refetch it"; the browser never gets data from the hub, only which entity changed.

```
Inventory.Api ── one transaction ──► INVENTORY.WAREHOUSES + OUTBOX row (RealtimeChange)
                                            │ OutboxPublisher
                                            ▼
                  Kafka topic notification.realtime.v1  (3 partitions, 1 h retention, key = topic[/entity id])
                                            │ consumer group notification-realtime (each pod gets some partitions)
                                            ▼
Notification.Api (any pod) ── Clients.Group(topic) / Clients.User(id) ──► Redis backplane (dev:signalr:*)
                                            ▼
                  every pod sends `changed` to its own subscribed WebSocket connections
```

| Piece | Where |
|---|---|
| Port used by command handlers and projections | `BB.Application/Realtime/IRealtimeNotifier.cs` (`Changed(topic, entityType, entityId, kind, userId?)`), `RealtimeKind` |
| Client package (outbox writer, topic manifest publisher) | `Platform/Notification/src/Platform.Notification.Client`: `AddPlatformRealtime(configuration, "inventory", topics => topics.Topic("inventory.warehouses", <permissions>))` |
| A service's topics and the permissions that may subscribe (any one is enough) | `<Service>.Api/Permissions/<Service>RealtimeTopics.cs` |
| Wire contract (topics, events, hub method names, results) | `Platform/Notification/src/Notification.Contracts` |
| Hub, consumers, topic catalog, backplane | `Platform/Notification/src/Notification.Api` (`Hubs/`, `Messaging/Consumers/`, `Topics/`, `Backplane/`) |
| Gateway route `/hubs/{**catch-all}` (anonymous at the gateway, WebSockets) | `BFF/Web.Bff/appsettings*.json` → `ReverseProxy` (cluster `notification`) |

- Hub `/hubs/notification`, WebSockets only. The client sends the access token as `?access_token=` (browsers cannot set a
  header on a WebSocket); it is read only on `/hubs/*` and only when there is no `Authorization` header. The connection
  closes when the token expires; the client reconnects with a fresh token.
- `Subscribe(topic)` / `Unsubscribe(topic)` return `{ status: "ok" | "forbidden" | "unknown" }`: unknown = no service
  declared the topic; forbidden = the user holds none of the topic's permissions (from `PermissionCache`). Server
  events: `changed { topic, entityType, entityId, kind, occurredAt }` and `resync` (refetch everything: sent to the
  pod's own connections when its Redis backplane comes back, since messages may have been lost meanwhile).
- Topics now: `inventory.warehouses` (Inventory, on create / update / delete / republish) and `sales.warehouses` (Sales,
  from its warehouse projection). Changes older than `Notification:MaxMessageAge` (2 min) are dropped.
- Readiness (`/health/ready`): permission cache warm and topic manifests (`notification.realtime-topics.v1`, compacted)
  read to the end. Redis is not part of readiness: without Redis a pod still serves its own connections.

Run it (Kafka, Redis, Identity, Authorization and the gateway running as above):

```
docker compose -f docker-compose.kafka.yml up kafka-init                         # creates the notification.* topics
dotnet run --project Platform/Notification/src/Notification.Api --launch-profile http                          # :5065
dotnet run --project Platform/Notification/src/Notification.Api --launch-profile http -- --urls http://localhost:5066   # optional second pod
```

- Try it from a signed-in browser tab (console): get a token with `fetch('/bff/auth/refresh', {method: 'POST'})`,
  open `ws://localhost:5016/hubs/notification?access_token=<token>`, send `{"protocol":"json","version":1}` + `\x1e`,
  invoke `Subscribe` with `"inventory.warehouses"`, then edit a warehouse: a `changed` message arrives within about a second,
  also when the other pod consumed the Kafka message (the gateway in Development points at :5065 only).
- The frontend connects by itself once signed in (`frontend/src/shared/realtime`, Vite proxies `/hubs` to the gateway
  with WebSockets): open Inventory → Warehouses in two tabs and edit a warehouse in one, the other follows.
- Two pods behind the dev gateway: add `-- --ReverseProxy:Clusters:notification:Destinations:b:Address=http://localhost:5066/`
  to the Web.Bff command. YARP has no health checks there, so after one pod stops a reconnecting client may keep picking
  the dead one (least requests) until it comes back; a Kubernetes Service drops the stopped pod's endpoint instead.
- **Production ingress**: route `/hubs` straight to the Notification service (not through Web.Bff), with WebSocket
  upgrade enabled and a read / idle timeout of **at least 60 s** (the hub pings every 15 s, the client gives up after
  30 s). Do not log query strings on that route: they carry the access token. That includes nginx's **error** log, which
  always writes the whole request line (see `multipod/nginx.conf`). No sticky sessions are needed (WebSockets only, no
  negotiate round trip to keep on one pod). Web.Bff must trust the ingress for `X-Forwarded-*` (next section).
- Tests: `Platform/Notification/tests` (`Notification.IntegrationTests` run two hosts on one throw-away Valkey with
  Testcontainers: **Docker must be running**).

### Many pods locally: `docker-compose.multipod.yml` (phase C6)

Several pods of every scaled service on one machine, behind an nginx that plays the production ingress
([docs/plans/CACHING-REALTIME-PLAN.md](../docs/plans/CACHING-REALTIME-PLAN.md), phase C6, results in its "As built (phase C6)").

```
browser ──► http://localhost:5180  nginx (multipod/nginx.conf)
              ├─ /hubs/*                 ──► notification-api ×3   (WebSockets, read timeout 120 s)
              ├─ /api, /bff, /identity   ──► web-bff ×3 ──YARP──► inventory-api ×3, sales-api ×3, workflow-api ×2, identity-api, authz-api
              └─ everything else         ──► frontend/dist (the SPA)
```

| Piece | Value |
|---|---|
| Images | each service's `deploy/Dockerfile` (Web.Bff: `BFF/deploy/Dockerfile`), build context `backend/` (`.dockerignore` keeps `bin/`, `obj/` out) |
| Job servers | `sales-worker` ×2 and `inventory-worker` ×2 (`Services/<Service>/deploy/Dockerfile.worker`, background jobs phases J4 and J8), not behind nginx. It does not migrate in Production: start it once with `dotnet run` (Development) or run it with `--migrate` first |
| Environment | **Production** (as in Kubernetes): Data Protection certificate, Redis password, Identity signing / encryption certificates. `certs-init` creates one self-signed **test** PFX in the volume `company-multipod-certs` |
| Redis prefix | `mp` (`Redis:Environment`): keys and channels never mix with the development processes (`dev`) |
| Shared with development | Oracle (`host.docker.internal:1521`), Kafka topics and consumer groups, the `web-bff` client in Identity (both redirect URIs are registered) |
| Ingress rules | round robin, no sticky sessions; upstreams re-resolved through Docker DNS every 2 s (`resolve`, a stopped pod leaves like an endpoint); `max_fails=1 fail_timeout=2s` (passive); a failed connect is retried on another pod (POSTs that were sent are never retried); access log path only (`$uri`), hub errors not logged (token in the query string) |
| Forwarded headers | `ForwardedHeaders:KnownNetworks=172.16.0.0/12` in every container (the Docker bridge range; in Kubernetes: the pod CIDR) |

**Forwarded headers (`ForwardedHeaders` section).** Web.Bff applies `X-Forwarded-For` / `-Proto` / `-Host`, and the
services behind it (BB.Web) `X-Forwarded-For` / `-Proto` / `-Host` / `-Prefix`, **only** from loopback and the listed
`KnownNetworks` (CIDR) / `KnownProxies` (addresses); `ForwardLimit` (default 1) = how many hops of `X-Forwarded-For`
to apply (only the entry our ingress appended). Without it, behind an ingress every user shares one per-IP sign-in
bucket (all requests come from the ingress pod) and Identity sends the browser back to its own container address after
signing in. Production: set `ForwardedHeaders__KnownNetworks__0` to the pod CIDR on Web.Bff and every service.

Start (Oracle, `docker-compose.kafka.yml` and `docker-compose.redis.yml` running; **stop the `dotnet run` processes of
the services, Notification and Web.Bff first**: they share the Kafka consumer groups and the outboxes):

```
cd ../frontend && npm run build && cd ../backend          # nginx serves frontend/dist
docker compose -f docker-compose.multipod.yml up -d --build
sh multipod/status.sh                                     # every pod: running, IP, ready / NOT-READY
```

Open http://localhost:5180 and sign in (a new origin, so a new sign-in). Logs: `docker logs -f company-multipod-web-bff-2`;
`docker logs company-multipod-nginx-1` shows which pod (`upstream=`) answered each request. Stop: `docker compose -f
docker-compose.multipod.yml down` (`down -v` also deletes the test certificate: then delete `mp:dp:*` in Redis too, the
rings were encrypted with it).

Checks (how C6 ran them; the browser console snippets need a signed-in tab on :5180):

| Check | How |
|---|---|
| Sign-in and refresh across pods | sign in, then in the console `await Promise.all([1,2,3,4].map(() => fetch('/bff/auth/refresh', {method: 'POST'}).then(r => r.status)))`: four 200s on different pods (nginx log), **one** `POST /connect/token` in `docker logs company-multipod-identity-api-1` |
| Two tabs refreshing at once | two tabs; in one `localStorage.removeItem('company.session')`, then reload both at the same moment (C6 used a `BroadcastChannel` message that makes the other tab reload): both stay signed in, one Identity call |
| Cache coherence | read a warehouse by id ~10 times (spreads over the Inventory pods), `PUT` a change, read it again ~10 times: every read returns the new value (`docker logs` of each Inventory pod shows its share of the reads) |
| Realtime on different pods | three tabs (customers form open, two warehouse lists); `docker exec company-multipod-nginx-1 netstat -tn` shows one WebSocket per Notification pod; create a warehouse: all three tabs show it without a reload |
| Stop one pod of each kind | keep the app busy, `docker stop company-multipod-{inventory-api,sales-api,notification-api,web-bff}-1`, then `docker start` them |
| Redis restart | `docker stop company-redis`, wait, `docker start company-redis`: reads keep working, refresh answers 503 meanwhile, every pod logs one failed / restored per role, Notification logs `sent resync to N local connections`, tabs refetch; `mp:dp:*` survive (AOF) |
| Rolling restart | `sh multipod/rolling-restart.sh web-bff notification-api inventory-api sales-api workflow-api` (one pod at a time, waits for ready) |
| Empty key ring, pods starting together | stop the three `web-bff` pods, `DEL mp:dp:web-bff`, start the three at once (everyone signs in again); `sh multipod/keyring-probe.sh` makes each pod write a sign-in cookie and asks every pod to read it |
| Kill a BFF pod during a refresh | `docker pause company-multipod-identity-api-1`, send two refreshes (nginx gives them to consecutive pods), `docker kill` the first one's pod, `docker unpause`: the other waits for the lock (25 s) and answers 401 |

Known differences from Kubernetes: Docker DNS lists a container as soon as it starts, **before** it is ready, so Web.Bff
(YARP → service name) can reach a pod whose permission cache is still loading (it answers 403 for a moment); a
Kubernetes Service lists only ready pods. No `preStop` delay either: a stopping pod leaves DNS when it stops.

## Metrics: Prometheus + Grafana

Every service and Web.Bff serve OpenTelemetry metrics on `GET /metrics` (Prometheus format), to direct requests only:
a request that came through the ingress or Web.Bff (forwarding headers) is not served. Full details:
[docs/reference/METRICS.md](../docs/reference/METRICS.md).

```
docker compose -f docker-compose.metrics.yml up -d   # Prometheus :9090, Grafana :3000 (read-only without signing in)
```

| Piece | Where |
|---|---|
| Wiring | `BB.Observability/Metrics/PlatformMetrics.cs` (every meter named `Company.*` plus ASP.NET Core, runtime, HTTP client, ODP.NET, FusionCache) |
| Platform metrics | `BB.Messaging/MessagingMetrics.cs` (outbox backlog, consumer lag), `BB.Infrastructure/Persistence/DatabaseMetrics.cs`, `Platform.Authorization.Client/Cache/PermissionCacheMetrics.cs` |
| Alert rules + promtool tests | `observability/metrics/alerts.yaml`, `alerts.test.yaml` (CI runs them) |
| Local scrape config, Grafana provisioning | `observability/metrics/prometheus.local.yml`, `observability/metrics/grafana/` |
| Kubernetes | ServiceMonitor in the Helm chart (`metrics.serviceMonitor`); `deploy/observability` (PrometheusRule + dashboard, `kubectl apply -k`) |
| Dashboard | `deploy/observability/dashboards/company-services.json`, generated by `make_dashboard.py` |

## Technical logs: Elasticsearch + Kibana

Technical logs go to **Elasticsearch** and are read in **Kibana** (there is no logs screen in our dashboard). Design and
decisions: [docs/plans/LOGGING-PLAN.md](../docs/plans/LOGGING-PLAN.md). Code logs with `ILogger<T>` only; `BB.Observability`
(`AddPlatformObservability("<service>")` + `UsePlatformObservability()` in every `Program.cs`) turns the lines into ECS
JSON documents, one data stream per service and environment: `logs-company.sales-development`,
`logs-company.web_bff-development` (`web-bff` is written `web_bff`: no hyphen inside a data set), …, and
`logs-company.<service>-production` in production.

```
docker compose -f docker-compose.observability.yml up -d     # start (or apply changes in observability/)
docker compose -f docker-compose.observability.yml stop      # stop, keep everything
docker compose -f docker-compose.observability.yml down      # remove the containers, keep the logs (volume company-es-data)
docker compose -f docker-compose.observability.yml down -v   # remove the containers AND delete all logs
```

| | URL | Account (dev password) |
|---|---|---|
| Kibana (Discover → data view **Company logs**) | http://localhost:5601 | `elastic` / `ElasticDev123` |
| Elasticsearch | http://localhost:9200 | `elastic` / `ElasticDev123` (superuser: setup and administration only) |
| Services write logs with | | `company-logs-writer` / `LogsWriterDev123` (create documents in `logs-company.*` only) |
| Kibana's own connection | | `kibana_system` / `KibanaDev123` (set by the setup job) |

- Official Elastic images `9.6.0`, single node, security on, **HTTP without TLS (development only)**, Basic license.
  Ports are bound to `127.0.0.1` only. Passwords are compose variables with the dev defaults above
  (`ELASTIC_PASSWORD`, `KIBANA_SYSTEM_PASSWORD`, `LOGS_WRITER_PASSWORD`; also `LOGS_RETENTION_DAYS`, default 14).
- `company-elastic-setup` runs on every `up` (`observability/setup.sh`) and is idempotent: it prints `unchanged` or
  `updated` for each object. It sets the `kibana_system` password; creates the ILM policy `company-logs` (rollover every
  day or 10 GB, delete after 14 days), the templates `company-logs@custom` and `company-logs` (data streams
  `logs-company.<service>-<environment>`, `error.id` searchable in any case), the roles `company_logs_writer` and
  `company_logs_reader`, the user `company-logs-writer`; then imports `observability/kibana/saved-objects.ndjson`
  (data view **Company logs** and the saved searches **Errors**, **Error by id**, **Request story**, **Slow requests**,
  **Kafka consumer failures**, **Browser errors**). Edit the files in `observability/` and run `up` again to apply a change.
  Logs: `docker logs company-elastic-setup`.
- **Memory:** Elasticsearch has a 1 GB heap and a 2 GB container limit, Kibana a 1 GB limit (it uses about 0.9 GB), so
  about 3 GB more next to Oracle and Kafka. Stop the stack when you do not need it.
- Cluster health is **yellow**, which is normal on one node: a few Kibana system indices ask for a replica that has no
  second node to live on. Our `logs-company.*` streams have 0 replicas and are green.
- If Elasticsearch stops with `max virtual memory areas vm.max_map_count [65530] is too low`, raise it in Docker
  Desktop's WSL VM (needs 262144; this machine already has it). Until the next reboot:
  `wsl -d docker-desktop sysctl -w vm.max_map_count=262144`; to keep it, add `kernelCommandLine = "sysctl.vm.max_map_count=262144"`
  under `[wsl2]` in `%USERPROFILE%\.wslconfig` and run `wsl --shutdown`.

### Runbook: find an error by its reference (logging plan §12)

A user sees **"رقم المرجع / Reference number 7K3Q-9XMA"** under a failed page or save (any 5xx answer), or on the
error page after a JavaScript error in the browser (signed-in users only), and sends it, usually as a screenshot. Both
kinds of reference are found the same way. No code knowledge is needed for these steps.

1. **Open Kibana** (http://localhost:5601 in development; the production Kibana URL with a support account that has the
   role `company_logs_reader`) → menu → **Discover**.
2. **Open the saved search "Error by id"** (Discover → *Open* → `Error by id`). Its query is `error.id: "<paste>"`:
   replace `<paste>` with the reference, e.g. `error.id: "7K3Q-9XMA"`, and press Enter. Upper or lower case both work
   (`7k3q-9xma` finds it too); keep the hyphen. The time range is the last 30 days (the retention in
   production); widen it if the user reports an old error.
3. **Read the one `Error` document** (expand it with the arrow on the left). Each error id has exactly one:
   - `service.name` (where it failed: `sales`, `inventory`, `payments`, `identity`, `authorization`, `audit`,
     `workflow`, `web-bff`, or **`web-frontend`**: the browser, see below),
     `@timestamp`, `host.name` (which instance), `user.id` (the user's id, never a name or email);
   - `message`: `Unhandled exception for GET /customers/{id}` (a service), `Proxy error Request for GET
     /api/sales/{**catch-all}: cluster sales, destination http://…` (`web-bff` could not reach a service: the
     service was down, refused or too slow), `Handling WarehouseUpdated … failed (attempt 2)` (a Kafka consumer), or
     `Run of audit-retention failed; …` (a background job);
   - `error.type`, `error.message`, `error.stack_trace`: the cause (for example `OracleException` … `ORA-…`).
   The same search also shows the request line of that request (`Warning`, `HTTP GET … answered 500 in … ms`) with the
   same `error.id`, which gives the route and the duration.

   **A `web-frontend` document** is a JavaScript error in the user's browser (the id was made in the browser):
   `message` `Browser error Q4MZ-81RD (render) on /sales/customers/:id: Cannot read properties of undefined …`;
   `labels.error_kind` (`render`: the error page; `uncaught` / `promise`: an event handler or async code, with no
   message to the user; `chunk-load`: a code file could not be loaded, usually right after a deployment, and the user
   was offered a reload); `labels.route` and `url.path` (the page); `error.type`, `error.message`, `error.stack_trace`
   (minified in production: read it against the source maps kept with the build of `labels.app_version` /
   `service.version`); `event.created` (the browser's time) and `user_agent.original`. Its `trace.id` is only the
   report's own request: for what the user did just before, open **Request story** with **`labels.last_trace_id`**
   (the last API call before the error).
4. **See the whole story of the action:** copy the document's **`trace.id`** (32 characters), open the saved search
   **"Request story"** and replace `<paste>` in `trace.id: "<paste>"`. Lines are sorted oldest first: the `web-bff`
   line, the service's lines, the `Published …` line of the outbox publisher, and every Kafka consumer the action reached
   (`Consumed …`, with `labels.kafka_topic`, `labels.kafka_partition`, `labels.kafka_offset`). (In a document's
   details, the "Filter for value" button next to `trace.id` does the same in the current search.)
5. **What did it change, and who?** The trace id is also the audit trail's **correlation id**. In our dashboard open
   **Audit → Audit log** with `?correlationId=<trace id>`, e.g.
   `http://localhost:5173/audit/log?correlationId=4bf92f3577b34da6a3ce929d0e0e4736` ("Everything done in one request";
   needs the permission `Audit.Records.View`). An audit record's details link back the same way ("Request id").

Other saved searches: **Errors** (every `Error` of the last 24 h, one per error id), **Slow requests** (request lines
over 1 s, with `http.route` and `event.duration` in nanoseconds), **Kafka consumer failures** (consumer errors with
topic and event type), **Browser errors** (`service.name: "web-frontend"`, last 7 days: id, message, route, user and
app version). The data view **Company logs** (`logs-company.*`) holds every service and environment; filter on
`service.environment` (`development`, `production`) when one cluster receives both.

Useful fields: `log.level`, `log.logger` (the class that logged), `message`, `service.name`, `service.version`,
`trace.id`, `span.id`, `user.id`, `error.id`, `error.type`, `error.message`, `error.stack_trace`, `http.request.method`,
`http.route`, `url.path` (never a query string), `http.response.status_code`, `event.duration` (ns), `labels.job`
(`audit-retention`, `outbox-publisher`, `snapshot-reconciler`, `permissions-manifest`), `labels.kafka_topic`,
`labels.event_type`, `labels.message_id`; browser errors: `labels.error_kind`, `labels.route`, `labels.app_version`,
`labels.last_trace_id`, `user_agent.original`, `event.created`.

Not in the logs: 4xx answers (validation, not found, conflict, 401, 403) have no error id and are `Information` request
lines; network errors in the browser (the request never arrived) have no reference; JavaScript errors **before sign-in
or after the session ended** are not sent, so their error page shows no reference; errors of browser extensions and
`ResizeObserver loop …` messages are ignored. A browser sends the same error once per page load and at most 10 reports
per page load; `Web.Bff` takes at most 30 a minute per user (`RateLimiting:ClientErrors`, `429` above).

### Production: ECS JSON on stdout, shipped by Filebeat (logging plan §9)

In production no service talks to Elasticsearch: each writes one ECS JSON document per line to **stdout**, and
**Filebeat** on the container host ships it. A slow or stopped Elasticsearch never touches a service.

Production values (already the values of every `appsettings.json`; `appsettings.Development.json` overrides them):

| Setting | Production | Development |
|---|---|---|
| `Observability:Console:Format` | `Ecs` (one JSON document per line on stdout) | `Text` (readable lines) |
| `Observability:Elasticsearch:Enabled` | `false` (Filebeat ships stdout) | `true` (direct sink, `http://localhost:9200`, `company-logs-writer`) |
| `Observability:RequestLogging:ExcludePaths` | `/health`, `/openapi`, `/swagger` | same |
| `Logging:LogLevel` | `Default: Information`, `Microsoft.AspNetCore: Warning`; EF Core, `HttpClient`, `Yarp` default to `Warning` | adds EF Core's SQL lines (`Information`) in Sales and Inventory, and `OpenIddict: Information` in Identity |

As environment variables: `Observability__Console__Format=Ecs`, `Observability__Elasticsearch__Enabled=false`. Serilog's
own problems go to **stderr**, so stdout holds nothing but documents. (A host without Filebeat can use the direct sink
instead: `Observability__Elasticsearch__Enabled=true`, `__Endpoints__0`, `__ApiKey` or `__Username`/`__Password` of the
writer role; a configuration change only.)

Shipping, with [observability/filebeat/filebeat.yml](observability/filebeat/filebeat.yml) (Filebeat 9.6.0, the same
version as the cluster):

- Run each service container with the labels **`company.logs=ecs`** and **`company.service=<service name>`**, and the
  **`json-file`** log driver (Docker Engine's default; Docker Desktop's default `local` driver writes files Filebeat
  cannot read) with rotation sized for an Elasticsearch outage: `--log-opt max-size=50m --log-opt max-file=5` keeps
  about 2 days of `web-bff` lines at the load of plan §13 "As built (phase L4)".
- Filebeat runs once per host, reads `/var/lib/docker/containers` and the Docker socket (read only), keeps its place
  in a volume, and writes to `logs-company.<service>-<environment>` with an **API key** limited to
  [observability/filebeat/role-logs-shipper.json](observability/filebeat/role-logs-shipper.json) (cluster `monitor`;
  `create_doc`, `auto_configure` on `logs-company.*`). Create the key once with the `elastic` account:
  `POST /_security/api_key` with `{"name": "filebeat-<host>", "role_descriptors": {"company_logs_shipper": <the role
  file without "description">}}`, and give Filebeat `"<id>:<api_key>"` as `ELASTICSEARCH_API_KEY`.
- The index template, ILM policy, roles and Kibana objects come from the same setup job as in development
  (`observability/setup.sh` against the production cluster, with production passwords and `LOGS_RETENTION_DAYS=30`);
  Filebeat installs nothing.
- stderr is shipped too: a block written outside the logger (for example a crash before the logger exists) becomes one
  `Error` document of that service with `log.logger: stderr`.

```
docker run -d --name filebeat --user root --restart unless-stopped \
  -e ELASTICSEARCH_HOSTS=https://<elasticsearch>:9200 -e ELASTICSEARCH_API_KEY=<id>:<api_key> \
  -v /opt/company/filebeat.yml:/usr/share/filebeat/filebeat.yml:ro -v /opt/company/ca.crt:/usr/share/filebeat/certs/ca.crt:ro \
  -v filebeat-data:/usr/share/filebeat/data \
  -v /var/lib/docker/containers:/var/lib/docker/containers:ro -v /var/run/docker.sock:/var/run/docker.sock:ro \
  docker.elastic.co/beats/filebeat:9.6.0 -e
docker run --rm -e ELASTICSEARCH_HOSTS=… -e ELASTICSEARCH_API_KEY=… -v …filebeat.yml…:ro -v …ca.crt…:ro \
  docker.elastic.co/beats/filebeat:9.6.0 test config            # check the file ("Config OK"); "test output" checks the connection
```

Volume and outage behaviour (measured in phase L4, details in the plan): one document per request answered by
`Web.Bff` alone, two per signed-in API call (gateway + service), about six for a change that goes through Kafka and the
audit trail; about 1.3 KB per line on stdout and 0.2 to 0.35 KB per document stored. With the development direct sink and
Elasticsearch unreachable, requests are as fast as without the sink; undelivered lines are counted and written to
stderr once a minute (`Elasticsearch log sink: … log events dropped (buffer full), … log events in … batches not
delivered …`).
