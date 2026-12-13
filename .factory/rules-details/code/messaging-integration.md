# Messaging, service-to-service calls and third parties

How services exchange information: Kafka events (the default), gRPC (when the caller must wait), realtime pushes to
browsers, and third parties through Integration. Binding rules: Article 3 below.
References: Inventory → Kafka → Sales (warehouses), Sales → Integration (tax numbers, CRM), Integration.Gateway → Sales
(partner queries).

---

## Article 3. How services talk

3.1 The default between services is **asynchronous Kafka through the transactional outbox** (`IOutbox`,
`BB.Messaging`). A service that needs another service's data keeps its own Kafka-fed copy (as Sales keeps warehouses).

3.2 **gRPC** (through `BB.Grpc`, service tokens, deadlines) is allowed only when the caller cannot continue without the
answer now. Chains of synchronous calls (A → B → C) MUST NOT be built without a reviewed decision.
*Enforced by:* `GrpcRulesTests` (only `BB.Grpc` creates channels; every gRPC service requires a service caller; no
gateway route reaches a gRPC port).

3.3 The browser calls every REST/JSON API through `Web.Bff` (`/api/*`, `/bff/*`, and Identity's sign-in pages under
`/identity/*`). No service's REST API is exposed to the browser directly. The **one** other browser route is the realtime
WebSocket `/hubs/notification`, served by Notification:

- locally, Vite proxies `/hubs` to Web.Bff, whose YARP route `notification-hubs` forwards it to Notification;
- in Kubernetes, the ingress sends `/hubs` straight to Notification, never through Web.Bff
  (`backend/Platform/Notification/deploy/helm/values.yaml`).

Because a browser cannot set an `Authorization` header on a WebSocket, Notification alone accepts the access token
from the `access_token` query parameter, and only for paths under `/hubs` when no header token is present
(`HubAccessTokenFromQuery`). The hub requires a valid token and checks the permission of every topic subscription. No
other host reads a token from a URL; a new browser route is the lead's decision (`CLAUDE.md` «No enhancement without the lead's approval»).

3.4 Third parties are reached **only through the Integration service** (`Platform.Integration.Client`), and reach us
only through `Integration.Gateway`. A business service MUST NOT call an external HTTP endpoint itself.

3.5 An event is published **if and only if** the change was committed: `outbox.Enqueue(...)` and
`IRealtimeNotifier.Changed(...)` are called **before** `IUnitOfWork.SaveChangesAsync`, never after and never directly
to Kafka. A consumer whose handling changes the service's data derives from `KafkaInboxConsumer<TDbContext>` (exactly-once by
message id, `.dlq` on repeated failure). The only consumers without an inbox are those that change no data and for
which a duplicate is harmless, such as Notification's `RealtimeChangesConsumer` (a duplicate makes clients refetch
twice); each states that reason in its own documentation comment.

3.6 Events are contracts. Topic names end in `.v<n>`; within a version only optional fields are added; a breaking
change gets `.v<n+1>`; every event has a baseline sample. *Enforced by:* `EventContractTests` for the contracts
projects listed in its `ContractAssemblies` (a new producer's project must be added there), `KafkaDeployRulesTests`.
`Integration.Contracts` is not in that list yet and is checked by its own client tests («Events (the contract)»). Full
rules: [docs/reference/EVENT-COMPATIBILITY.md](../../../docs/reference/EVENT-COMPATIBILITY.md).

---
## 1. Choosing the transport

```
Does the caller need the answer to finish its own request?
 ├─ No  → Kafka event or async request through the outbox            (the default)
 └─ Yes → Is the data owned by another of OUR services?
          ├─ Can I keep a Kafka-fed copy instead?  → yes: do that (Sales' WAREHOUSES)
          └─ No → gRPC through BB.Grpc, with a deadline and a service token
   Is it a third party?  → always Integration (Platform.Integration.Client), never a direct HTTP call
```

## 2. Kafka topics

- Name: `<owner-service>.<things>.v<n>`, lower case, plural, versioned: `inventory.warehouses.v1`,
  `identity.security-events.v1`, `integration.results.<caller>.v1`.
- Constants live in the producer's `<Svc>.Contracts/Topics.cs`. Consumers reference the constant, never a string copy.
- Partitions are fixed when the topic is created (12 for user/case/request keyed topics, 6 for entity keyed topics,
  3 for manifests, 1 for `.dlq`). Needing more partitions means a new versioned topic.
- Every topic read by an inbox consumer has a `<topic>.dlq` twin (1 partition, 14 days).
- Compacted topics only for "latest state per key" (manifests, effective permissions).
- Topics are created as code in **both** places, in the same commit:
  - `backend/deploy/kafka/kafka-topics.yaml` (Strimzi `KafkaTopic`, `replicas: 3`, `min.insync.replicas: 2`);
  - `backend/docker-compose.kafka.yml` (`kafka-init`, same partitions and config; the `.dlq` loop).
- Each deployable has its own `KafkaUser` in `backend/deploy/kafka/kafka-users.yaml` (SCRAM-SHA-512) with literal
  topic ACLs (`Write, Describe` for producers, `Read, Describe` for consumers). `Kafka:ClientId` = KafkaUser name =
  Helm `service` name (`sales-api`).
- **Consumer-group ACLs.** A group can be joined only with `Read` on that group. Two grants cover every group in code:
  - the **prefix** grant `<client-id>-` (`patternType: prefix`) covers every group named `{ClientId}-<purpose>`, such as
    `sales-api-permission-cache` or `sales-api-realtime-topics`;
  - the inbox group set in **`Kafka:ConsumerGroupId`** does not start with the client id (`sales-service` for client
    `sales-api`), so the prefix does not cover it: it needs its **own literal grant**.

  ```yaml
  # backend/deploy/kafka/kafka-users.yaml, KafkaUser sales-api
      - resource:
          type: group
          name: sales-service        # Kafka:ConsumerGroupId of Sales.Api: the inbox consumers' group
          patternType: literal
        operations: [Read, Describe]
      - resource:
          type: group
          name: sales-api-           # every "sales-api-<purpose>" group (permission cache, realtime topics)
          patternType: prefix
        operations: [Read, Describe]
  ```

  Local Compose does not enforce the production ACLs, so a missing grant does not show when you run the service
  locally: it shows after deployment, when the inbox consumers cannot join their group and read nothing. The local
  test run still catches it: `KafkaDeployRulesTests.Every_service_user_may_use_its_own_groups` (in
  `Solution.ArchitectureTests`, part of `dotnet test Company.sln`) reads `backend/deploy/kafka/kafka-users.yaml` and
  fails when a service's user has no `<ClientId>-` prefix grant or no grant covering its configured
  `Kafka:ConsumerGroupId`. `Every_consumer_group_in_code_is_a_ClientId_prefix_or_the_configured_group` refuses any
  other group name.
- Auto-creation is off everywhere. *Enforced by:* `KafkaDeployRulesTests`, `KafkaRulesTests`.

## 3. Events (the contract)

```csharp
namespace Inventory.Contracts.IntegrationEvents;

/// <summary>A warehouse was registered. Carries the full state, so a consumer needs no call back to Inventory.</summary>
public sealed record WarehouseCreated(Guid WarehouseId, string Code, string Name, string Location, DateTime OccurredAtUtc);
```

Rules:

1. A `sealed record` in `<Svc>.Contracts/IntegrationEvents/`, named in the past tense (`WarehouseCreated`,
   `UserDeactivated`, `SignInFailed`). The class name is the `event-type` header: never rename it.
2. Carry the **full state** a consumer needs (no "go and ask me" events) and `OccurredAtUtc`.
3. Primitives only (`Guid`, `string`, `DateTime` UTC, numbers, bool, enums as strings). No domain types.
4. The key decides the order: use the aggregate id (or the case/root id). Never change the key of an existing event.
5. Within `.v<n>`: add only **optional** fields (nullable or with a default) and new event types. Everything else is a
   new `.v<n+1>` topic. Never `[JsonRequired]`, never `UnmappedMemberHandling.Disallow`.
6. A baseline sample per event: `<Svc>.Contracts/Samples/<topic>/<EventType>.json`, written once; do not add new fields
   to it.
7. Contracts projects reference nothing of ours.

*Enforced by:* `EventContractTests` (`backend/Tests/Solution.ArchitectureTests`), but only for the contracts projects in
its explicit `ContractAssemblies` list: today `Inventory.Contracts`, `Identity.Contracts`, `AuthZ.Contracts`,
`Audit.Contracts`, `Notification.Contracts`, `Workflow.Contracts`. A sample in a project that is not listed is **not**
read by any test. What the test enforces for a listed project:

- every topic constant ends in `.v<n>`;
- every `Samples/<topic>/<EventType>.json` names a topic and an exported type of its project, and the current record
  reads it, writes every field of it and ignores a field it does not know;
- every event type of a listed project that a `*Consumer.cs` reads (`case nameof(X)`, `Read<X>`, `Deserialize<X>`) has a
  sample.

A **new producer's contracts project** is enrolled in the same pull request as its first event: add
`typeof(<Svc>.Contracts.Topics).Assembly` to `ContractAssemblies` (and a `ProjectReference` to the test project if it
lacks one), then run `dotnet test backend/Tests/Solution.ArchitectureTests --filter "FullyQualifiedName~EventContractTests"
--logger "console;verbosity=normal"` and check that the output lists
`The_contract_reads_the_sample_and_writes_every_field_of_it(key: "<topic>/<EventType>")` for the new sample.

`Integration.Contracts` is not enrolled and has no samples: its messages
(`IntegrationRequestMessage`, `IntegrationResultMessage`, `IntegrationInboundEvent`) are checked only by
`Platform.Integration.Client.Tests` and Integration's live tests, which do not test old payloads against the current
records. Treat a change to them as a breaking change until that gap is closed.

Full rules and the checklist: [docs/reference/EVENT-COMPATIBILITY.md](../../../docs/reference/EVENT-COMPATIBILITY.md).

## 4. Publishing (outbox)

```csharp
warehouses.Add(warehouse);
outbox.Enqueue(Topics.Warehouses, warehouse.Id.Value.ToString(), new WarehouseCreated(...));  // before the save
realtime.Changed(WarehouseRealtime.Topic, WarehouseRealtime.EntityType, id, RealtimeKind.Created);
await unitOfWork.SaveChangesAsync(cancellationToken);                                         // one transaction
await cache.InvalidateAsync(WarehouseCache.Tag);                                              // after the commit
```

- Inject `IOutbox` (`BB.Application.Messaging`) into the handler. A small extension method next to the feature
  (`outbox.EnqueueCreated(warehouse, now)`) keeps the mapping in one place.
- Never produce to Kafka directly from a use case.
- Registration: `services.AddKafkaMessaging(configuration)`, `services.AddKafkaOutbox<TDbContext>()`, the
  `OutboxMessageConfiguration` and `OutboxLockConfiguration` in the `DbContext`, the `OutboxSaveChangesInterceptor` on it.
- The publisher sends right after the commit, retries while Kafka is down, and only one pod publishes at a time
  (`OUTBOX_LOCK`). The trace context travels in the headers.
- When a consumer may have missed history (a new consumer, data created before the topic), give the producer an
  operator endpoint that re-sends full state (`POST /warehouses/republish`).

## 5. Consuming (inbox)

Two classes, two layers:

```csharp
// Infrastructure/Messaging/Consumers: transport only
internal sealed class InventoryWarehouseEventsConsumer(IServiceScopeFactory scopes, IOptions<KafkaOptions> options,
    TimeProvider time, ILogger<InventoryWarehouseEventsConsumer> logger)
    : KafkaInboxConsumer<SalesDbContext>(scopes, options, time, logger)
{
    protected override string Topic => Topics.Warehouses;

    protected override async Task<bool> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken ct)
    {
        var handler = services.GetRequiredService<WarehouseEventsHandler>();
        switch (eventType)
        {
            case nameof(WarehouseCreated): await handler.Handle(Read<WarehouseCreated>(payload), ct); return true;
            // ...
            default: return false;   // unknown event types are logged and skipped
        }
    }

    // Runs only after the change and its inbox row committed (not for duplicates, unknown or unreadable events).
    // The base class's default does nothing: without this override the cached warehouse list stays stale.
    protected override Task AfterSaveAsync(string eventType, IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<WarehouseEventsHandler>().AfterSaveAsync();
}

// Application/IntegrationEventHandlers/<Producer>: the business reaction, NO SaveChanges
public sealed class WarehouseEventsHandler(IWarehouseRepository warehouses, TimeProvider time, ICacheInvalidator cache, IRealtimeNotifier realtime)
{
    public async Task Handle(WarehouseCreated e, CancellationToken ct) { /* upsert the copy */ }
    public Task AfterSaveAsync() => cache.InvalidateAsync(WarehouseCache.Tag);   // after the inbox save committed
}
```

What happens to one message (`BB.Messaging/Inbox/KafkaInboxConsumer.cs`):

1. The base class opens a scope and checks `INBOX_MESSAGES` for the message id; a duplicate is skipped.
2. `HandleAsync` calls the Application handler, which changes the local copy and queues its realtime change; it does
   not save.
3. The base class adds the inbox row and calls `SaveChangesAsync` once: copy, outbox row and inbox row commit together.
4. Only then `AfterSaveAsync` runs, in the same scope: here, `cache.InvalidateAsync(WarehouseCache.Tag)` drops the
   cached list on every pod. An exception there retries the message, which is then skipped as a duplicate, so keep this
   step to work that does not throw.
5. The offset is stored for commit; a crash before that only brings the message back, where step 1 skips it.

Rules:

1. Derive from `KafkaInboxConsumer<TDbContext>`; register with `services.AddKafkaConsumer<T>()`; set
   `Kafka:ConsumerGroupId` (`<svc>-service`) **and** grant that group by name in the service's `KafkaUser` («Kafka topics»); apply
   `InboxMessageConfiguration` in the `DbContext`. Override `AfterSaveAsync` whenever the handler's change affects a
   cache.
2. The base class gives: exactly-once processing by message id (`INBOX_MESSAGES` in the same transaction), retries, then
   a copy to `<topic>.dlq` so the partition is not blocked, trace context continued, consumer-lag metrics. A `.dlq` copy
   keeps the message's headers and adds `dlq-consumer-group`, `dlq-attempts`, `dlq-source`, `dlq-at-utc`, `dlq-error`
   (an exception's **type** only, or `code: message` per refusal error; never an exception's text) and
   `error.code`, `error.id` (the id of its log line), `error.kind` (`transient` / `permanent`)
   ([ERROR-HANDLING-PLAN.md](../../../docs/plans/ERROR-HANDLING-PLAN.md) section 7).

   `HandleAsync` returns an `InboxHandling`: `true` (handled), `false` (an event type it does not handle) or the failed
   `Result` of the use case (`return result;` converts). A refusal saves nothing and writes no inbox row. One whose errors
   are all permanent (any kind but `Unavailable` / `Unexpected`: a business rule, a missing record, a bad value) is
   logged at `Warning` with its code and sent to `.dlq` **at once**, without retries; one with an `Unavailable` /
   `Unexpected` error is retried like an exception. Exceptions keep the retry policy (`Kafka:ConsumerMaxAttempts`,
   `0` = never dead-letter: then a permanent refusal is retried too). Never throw for a business refusal.
3. Handlers are **idempotent** and tolerate out-of-order or old events: apply full state and ignore events older than the
   copy (`LAST_EVENT_AT_UTC`).
4. Deserialize with `MessageHeaders.JsonOptions`.
5. Keep deleted upstream records as inactive copies when local data still points to them (Sales marks a warehouse
   "deleted in Inventory").
6. In a business service, Kafka consumers run in the **API host only**, never in its `<Svc>.Worker`
   ([BACKGROUND-JOBS-PLAN.md](../../../docs/plans/BACKGROUND-JOBS-PLAN.md) D12). A platform worker whose purpose is consuming (for example
   `Integration.Worker` for `integration.requests.v1`) is designed that way in its plan.
7. Every event a consumer reads must have a baseline sample (contract test, section 3).
8. A consumer that changes no data and for which a duplicate is harmless may skip the inbox, as Notification's
   `RealtimeChangesConsumer` does (it only forwards "changed" signals). It says why in its class comment. Any consumer
   that writes to the database uses the inbox.

## 6. Realtime pushes to the browser

- A service declares its topics `<svc>.<things>` with the permission needed to subscribe (the same permission as the
  read they refresh) in `Infrastructure/Realtime/<Svc>RealtimeTopics.cs`, and registers
  `AddPlatformRealtime(configuration, <Svc>RealtimeTopics.Service, <Svc>RealtimeTopics.Declare)`. Only the API host
  publishes the topic manifest; a worker uses `AddPlatformRealtimeNotifier(...)`.
- Topic constants live next to the feature (`<Aggregate>Realtime.Topic`, `.EntityType`).
- Call `IRealtimeNotifier.Changed(topic, entityType, entityId, RealtimeKind.X)` **before** the save, in the same unit of
  work. The message is thin: never business fields.
- Only `Notification` references SignalR (`RealtimeRulesTests`). The frontend side is in
  [frontend.md «Realtime»](frontend.md#6-realtime).

## 7. gRPC between our services

Serving (reference: `Sales.Contracts/Protos/sales/internal/v1/sales_internal.proto`, `Sales.Api/GrpcServices`):

```csharp
builder.AddPlatformGrpcServer();                                   // Grpc:Port, HTTP/2 only (8081 in containers)
app.MapPlatformGrpcService<SalesInternalGrpcService>().RequireServiceCaller("sales.internal");
```

- `.proto` files in `<Svc>.Contracts/Protos/<svc>/internal/v<n>/`, package `<svc>.internal.v<n>`, generated with
  `GrpcServices="Both"`. Linted and checked for breaking changes by Buf (`backend/buf.yaml`, CI job `protos`): add the
  module to `buf.yaml`.
- Mark read methods `option idempotency_level = NO_SIDE_EFFECTS;` (and safe writes `IDEMPOTENT`), so the client may
  retry them on another pod.
- A handler's failed `Result` leaves as `throw result.ToRpcException();` (`BB.Grpc.GrpcErrors`): a `google.rpc.Status`
  with one `ErrorInfo` per error (`reason` = the code, `domain` = its owner, `metadata` = its params plus `error-kind`,
  `error-message`, `error-field`, `error-id`) and a `BadRequest` for field errors; the status follows from the most
  severe kind (Validation `INVALID_ARGUMENT`, NotFound `NOT_FOUND`, Conflict `ABORTED`, Forbidden `PERMISSION_DENIED`,
  Unprocessable / Precondition `FAILED_PRECONDITION`, Unavailable `UNAVAILABLE`, Unexpected `INTERNAL`; the table is
  `GrpcErrors.Statuses`). Never build a `Status` or an `RpcException` by hand.
- Validation through `IGrpcRequestValidator<T>` → `INVALID_ARGUMENT` with field errors (`SYS-PLT-0009` per field).
  Unexpected exceptions → `INTERNAL` with `ErrorInfo(SYS-PLT-0001)` and an `error-id` trailer (automatic).
- Answer only what the caller needs (a partner query gets a status, not the customer).
- Helm: `grpc.enabled: true` (headless `<release>-grpc` Service, NetworkPolicy, preStop drain).

Calling:

```csharp
builder.Services.AddPlatformGrpcClient<SalesInternal.SalesInternalClient>("sales", audience: "sales", scope: "sales.internal");
```

- `Grpc:Clients:<target>:Address` = `dns:///<release>-grpc.<namespace>.svc.cluster.local:8081` in Kubernetes,
  `dns:///<svc>:8081` in compose, `http://localhost:<port>` in Development only.
- Deadline on every call (`Grpc:Clients:<target>:Timeout`, default 5 s); inside a gRPC call the incoming deadline
  applies. Round-robin per call over every pod (a pod that refused a new connection is skipped until it has connected
  again, and a call waits at most `Grpc:Clients:<target>:ConnectTimeout`, 1 s, for a connection), retries only
  `UNAVAILABLE` on idempotent methods, on another pod, a circuit breaker per target.
- The caller wraps the client in an anti-corruption adapter in its Infrastructure and turns an `RpcException` into a
  `Result` with `exception.ToResult()` / `ToError()`: the server's own codes, fields and params (from its `ErrorInfo`),
  or `INT-PLT-0001` (dependency unavailable) for `UNAVAILABLE`, `DEADLINE_EXCEEDED`, an open circuit and an unrequested
  `CANCELLED`, `SYS-PLT-0001` for anything else, both with the error id of the line BB.Grpc's client interceptor logged
  (or the server's `error-id` trailer). Where its user needs a specific message it maps that to its own code
  (`XxxErrorCodes.….ToError() with { ErrorId = error.ErrorId }`). Only `BB.Grpc` makes an `Error` from a received code
  (`Error.Received`, which refuses a malformed one).
- Only `BB.Grpc` creates channels or clients; no Web.Bff route or ingress reaches a gRPC port (`GrpcRulesTests`).

## 8. Third parties: the Integration service

- A business service never calls an external system. It asks Integration for a **capability**
  (`party-verification`, `crm`) through `Platform.Integration.Client`:
  - **sync** (the user waits): `IIntegrationClient.<Capability>.<Operation>Async(...)` → `IntegrationResult<T>`
    (outcome, value, rejection, call id, error id; `ToProblem()` for HTTP);
  - **async** (can finish later): `IIntegrationClient.EnqueueAsync(operationId, request, new EnqueueOptions {
    CorrelationId, OrderingKey })` in the same transaction as the change; results come back on
    `integration.results.<svc>.v1`, handled with `AddIntegrationResults<TDbContext>()` +
    `AddIntegrationResultHandler<THandler>(operationId)`;
  - **inbound** (a partner tells us something): `AddIntegrationInboundHandler<TEvent, THandler, TDbContext>(capability)`.
- The service hides Integration behind its own port (`ITaxNumberVerifier`, `ICrmCustomerSync`) implemented in
  `Infrastructure/AntiCorruptionLayer/Integration/`, with a no-op default when the feature is switched off by
  configuration.
- Which caller may use which capability is configuration (`Integration:Callers`), the vendor's details live in a
  **connector** (`Integration.Connectors.<Vendor>`), which references only the connector SDK and
  `Integration.Contracts` (`IntegrationRulesTests`).
- Partners reach us only through `Integration.Gateway` (signed webhooks and queries); never route a partner to a business
  service.
- Error codes (plan section 8, D15): a failed call outcome is one `ITG` code (`Call.Rejected`, `Call.Invalid`, `Call.Disabled`,
  `Call.NotConfigured`, `Call.Unavailable`, `Call.Timeout`, `Call.Forbidden`; `CallOutcomeErrors.Of`), the vendor's
  own code only as `vendorCode` in the params. A business service maps the outcomes its user must understand to codes of
  its own catalog (Sales: `Customer.TaxNumber.*`); `ToProblem()` of the client package passes the rest on with
  Integration's own code, which travels in the reply's `CallInfo.error_status` (a `google.rpc.Status` written by
  `BB.Grpc`; `IntegrationResult.Error`): `422 INT-ITG-0001` refused (`vendorCode` in the params), `503 INT-ITG-0002`…`0005`
  unavailable, with the call's error id; a reply from an older Integration without it falls back to the platform codes
  (`INT-PLT-0002` refused, `INT-PLT-0001` unavailable). Invalid and Forbidden are the caller's own bug: `500 SYS-PLT-0001`. The gateway answers partners one generic `ITG` code per
  status (`Gateway.*`), never our reason (rule 6.1). `IntegrationResultMessage.RejectionCode` on Kafka stays the
  vendor's code.
- Details: [docs/plans/INTEGRATION-PLAN.md](../../../docs/plans/INTEGRATION-PLAN.md), `backend/README.md` "Platform service: Integration".

## 9. Checklist: a new event

1. Record in `<Svc>.Contracts/IntegrationEvents/`, topic constant in `Topics.cs`, sample JSON in `Samples/<topic>/`;
   if this is the project's first event, add it to `EventContractTests.ContractAssemblies` and check that the sample is
   listed as a test case («Events (the contract)»).
2. `outbox.Enqueue(...)` in the handler before the save; registration of outbox + interceptor if new to the service.
3. Topic (+ `.dlq` if an inbox reads it) in `kafka-topics.yaml` and `docker-compose.kafka.yml`; ACLs in
   `kafka-users.yaml` for the producer and every consumer.
4. Consumer + Application handler (+ `AfterSaveAsync` for cache invalidation) + `AddKafkaConsumer<T>()` +
   `Kafka:ConsumerGroupId` in the consuming service, and the literal `Read, Describe` grant on that group in its
   `KafkaUser` if it is the service's first inbox consumer («Kafka topics»; `sales-service` for `sales-api`).
5. Tests: handler test (idempotent, old event ignored); `dotnet test` runs the contract and deploy-rule tests.
6. Table row in the root README "Messaging between services".
