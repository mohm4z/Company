# Data and persistence (Oracle, EF Core, caching, audit)

How a service stores, reads, migrates, caches and audits its data. Binding rules: Article 7 below and rule 2.2 in
[architecture.md](architecture.md).
Reference: `Sales.Infrastructure/Persistence` and `Sales.Infrastructure/Caching`.

---

## Article 7. Data changes are safe and traceable

7.1 One use case = one `SaveChangesAsync` = one transaction. The change, its outbox rows, its audit entries and its
realtime messages commit together.

7.2 Every aggregate a person edits in a form implements `IVersioned`; update handlers run `Concurrency.Check(...)` first,
and the row version is the EF concurrency token. A stale edit is refused, never silently overwritten. Two wire
contracts exist ([backend.md «Concurrency, idempotency, consistency»](backend.md#8-concurrency-idempotency-consistency)): the reference (Sales, Inventory) sends
`Version` in the request body and answers `409 SYS-PLT-0002` (`Concurrency.Conflict`; a missing version is `400 SYS-PLT-0003`); Integration's management API sends the loaded
version in `If-Match` and answers `412` when it is stale and `428` when a route that requires it gets none. A new
business service follows the reference. The screen shows the conflict, reloads the record and lets the person make the
change again on its current version.

7.3 Every `Create*` / `Assign*` POST takes an `Idempotency-Key` (`.WithIdempotency()`), and the frontend sends one with
`useIdempotencyKeys()`, **except** an endpoint that issues a one-time secret (only `CreatePartnerKey` today): it has
no filter and its frontend mutation sends no key, because a replayed answer would disclose the secret a second time
(see the second decision below). Three things are decided for each create endpoint
([backend.md «Concurrency, idempotency, consistency»](backend.md#8-concurrency-idempotency-consistency)):

- **Is the header required?** Optional by default; `.WithIdempotency(required: true)` (Integration:
  `WithRequiredIdempotencyKey()`) for operator actions that must never run twice by accident.
- **May the response be stored?** The filter keeps the first response, body included, for 24 h to replay it. An
  endpoint whose response carries a secret shown only once MUST NOT take the filter. Today that is only
  `CreatePartnerKey` (`PartnerEndpoints.CreateKey`), exempted in `IdempotencyRulesTests` and described as not idempotent
  (a retry makes a second key, which the operator revokes). Its `Cache-Control: no-store` stops browsers and proxies from
  keeping the secret; it does **not** stop the server-side filter from storing the response, which is why the filter is
  left off. A new exemption needs all three: a one-time secret in the response, an entry with its reason in
  `IdempotencyRulesTests.Exempt`, and an endpoint description that says it is not idempotent.
- **Must the business write and the replay record commit together?** By default they do not, so a retry can run the
  work again in a narrow failure window. Use `.WithIdempotency(required, atomic: true)` or a business uniqueness rule
  when a duplicate would do harm.

*Enforced by:* `IdempotencyRulesTests` (every create has the filter unless exempt); the third decision by review.

7.4 Business entities are audited (`builder.IsAuditable(...)` in their EF configuration); secret or noisy columns are
marked `.IsNotAudited()`.

7.5 Schema changes are EF migrations of the owning service only. Migrations run in Development on start and, in every
other environment, only through `--migrate` in the Helm pre-upgrade Job. A pod in production never migrates.

7.6 Time comes from `TimeProvider`, stored as UTC. Code MUST NOT call `DateTime.Now` or `DateTime.UtcNow` in
Domain or Application.

---
## 1. One schema per service

| Service | Schema / Oracle user | Connection string name |
|---|---|---|
| Sales | `SALES` | `SalesDb` |
| Inventory | `INVENTORY` | `InventoryDb` |
| Identity | `IDENTITY` | `IdentityDb` |
| Authorization | `AUTHZ` | `AuthZDb` |
| Audit | `AUDITLOG` | `AuditDb` |
| Workflow | `WORKFLOW` | `WorkflowDb` |
| Integration | `INTEGRATION` | `IntegrationDb` |

Check the exact connection string name in the service's `appsettings.json` before you use it. Notification keeps no
data and has no schema ([architecture.md «Which template applies where»](architecture.md#21-which-template-applies-where)).

- Each service connects as its own Oracle user and can see **only** its own schema.
- A new service gets a new Oracle user (`docker exec company-oracle createAppUser <SCHEMA> <Password> FREEPDB1` locally)
  and a new connection string; it never reuses another service's user.
- The service's API host and its `Worker` host share the service's schema (same `DbContext`, same migrations).
- Data another service needs is **sent** as events; the other service keeps its own copy (rule 3.1).

## 2. DbContext

```csharp
public sealed class SalesDbContext(DbContextOptions<SalesDbContext> options) : DbContext(options)
{
    public const string Schema = "SALES";
    public DbSet<Customer> Customers => Set<Customer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SalesDbContext).Assembly);
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());        // if it consumes Kafka
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());       // if it publishes (audit does!)
        modelBuilder.ApplyConfiguration(new OutboxLockConfiguration());
        modelBuilder.ApplyConfiguration(new IdempotencyRecordConfiguration());   // if it has create endpoints
        modelBuilder.ApplyJobHistory();                                          // if it has a Worker
        modelBuilder.ApplyConfiguration(new JobLockConfiguration(SalesJobs.LockNames));
    }
}
```

Registration (in `Add<Svc>Persistence`):

```csharp
var connectionString = configuration.GetPlatformConnectionString(ConnectionStringName);
var database = configuration.GetDatabaseOptions();
services.AddPlatformDatabaseReadiness<SalesDbContext>(configuration);      // /health/ready fails without Oracle
services.AddDbContext<SalesDbContext>((sp, options) => options
    .UseOracle(connectionString, oracle =>
    {
        oracle.MigrationsHistoryTable("__EFMigrationsHistory", SalesDbContext.Schema);
        oracle.CommandTimeout(database.CommandTimeoutSeconds());
        oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23);
    })
    .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(),     // audit first
                     sp.GetRequiredService<OutboxSaveChangesInterceptor>()));  // then the outbox
```

The order of the interceptors matters: audit entries are written into the outbox of the same save.

## 3. Mapping conventions (EF configurations)

One `internal sealed class <Aggregate>Configuration : IEntityTypeConfiguration<T>` per aggregate in
`Persistence/Configurations/`.

| Rule | Example |
|---|---|
| Tables and columns UPPER_SNAKE_CASE, always named explicitly | `ToTable("CUSTOMERS")`, `HasColumnName("DEFAULT_WAREHOUSE_ID")` |
| Primary key named `PK_<TABLE>`, id converted from the typed id, never generated by the database | `.HasConversion(id => id.Value, v => new CustomerId(v)).ValueGeneratedNever()` |
| Foreign keys named `FK_<TABLE>_<WHAT>`, `DeleteBehavior.Restrict` unless the child is part of the aggregate | `FK_CUSTOMERS_DEFAULT_WAREHOUSE` |
| Indexes named `IX_<TABLE>_<COLUMNS>`; every list order, search and lookup column has one | `IX_CUSTOMERS_TAX_NUMBER` |
| Lengths from the domain constants | `.HasMaxLength(CustomerErrors.NameMaxLength)` |
| Value objects as complex properties | `builder.ComplexProperty(c => c.Email, e => e.Property(x => x.Value).HasColumnName("EMAIL"))` |
| Enums stored as strings | `.HasConversion<string>().HasMaxLength(20)` |
| Times: `_AT_UTC` columns, read back as UTC | `.HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc))` |
| Optimistic concurrency | `builder.Property(c => c.Version).HasColumnName("ROW_VERSION").IsConcurrencyToken()` |
| Domain events not mapped | `builder.Ignore(c => c.DomainEvents)` |
| Audited (business data) | `builder.IsAuditable(label: c => c.Name)`; `.IsNotAudited()` on secrets, hashes, timestamps, row versions |

## 4. Reads

- Read stores (`Persistence/ReadModels/<Aggregate>ReadStore.cs`) use `AsNoTracking()` and **project straight to the
  DTO** with `Select(...)`. They never return entities.
- Every list query must be served by an index: order by indexed columns, keyset (cursor) paging with a stable unique
  tie-breaker, **prefix** search (`StartsWith`), and `pageSize + 1` rows to know if there is a next page.
- Count only when asked (`includeTotal`).
- When an `OR` across columns would make Oracle scan the table, query each branch on its own index and merge (see the
  comment on `CustomerReadStore`).
- Repositories (write side) load tracked aggregates and expose only the methods the domain port declares.

## 5. Migrations

```bash
# from backend/ (run `dotnet tool restore` once)
dotnet ef migrations add <PascalCaseName> \
  --project Services/<Svc>/src/<Svc>.Infrastructure \
  --startup-project Services/<Svc>/src/<Svc>.Api \
  --output-dir Persistence/Migrations
```

- Name migrations by what they do: `AddWarehousesAndInbox`, `AddOutboxTraceParent`, `AddCustomerTaxNumber`.
- Every model change (including new BB tables: outbox, inbox, idempotency, job history, job locks) gets its migration
  in the **same commit**. Commit the generated `.Designer.cs` and the snapshot.
- Never edit a migration that was merged; add a new one (Project values: Protected paths). A merged migration that
  fails to apply (a lock race, a timeout) is a Bug put to the lead, who decides its repair.
- Migrations must be safe on a database with data and with old pods still running during a rolling upgrade:
  1. add columns as nullable or with a default; backfill; then make them required in a later release;
  2. never rename or drop a column that the previous release still reads; stop using it first, drop it later;
  3. large backfills run in batches, not in the migration.
- How they run:
  - Development: on start (`if (app.Environment.IsDevelopment()) await app.Services.Migrate<Svc>DatabaseAsync();`).
  - Every other environment: only `dotnet <Svc>.Api.dll --migrate` (and `<Svc>.Worker.dll --migrate` for job storage),
    run by the Helm pre-install/pre-upgrade Job before new pods start. Seeding (first administrator, catalogs) also runs
    there, never at pod start.
- Each service has its own `__EFMigrationsHistory` in its own schema.

## 6. Transactions and consistency

- One use case → one `IUnitOfWork.SaveChangesAsync` → one transaction, carrying the change, its outbox rows (events,
  audit entries, realtime messages) and, for a consumer, its inbox row.
- Never call `SaveChangesAsync` in an integration-event handler: the Kafka consumer base saves it with the inbox row.
- Never span a transaction across services. Cross-service consistency is eventual, through events, with idempotent
  handlers that apply full state or keep the newest version (`LAST_EVENT_AT_UTC`).
- Rows that queue work for many pods are taken with `FOR UPDATE SKIP LOCKED` leases (see Integration's pumps).

## 7. Caching (`BB.Caching`)

Registration: `services.AddPlatformCaching(configuration, serviceName: "<svc>")`. Code receives
`Microsoft.Extensions.Caching.Hybrid.HybridCache` (FusionCache: memory L1 → `Redis:Cache` L2 → source, backplane on
`Redis:Coordination`).

Rules (from [CACHING-REALTIME-PLAN.md section 5](../../../docs/plans/CACHING-REALTIME-PLAN.md)):

1. **Where:** a decorator around the read store in `Infrastructure/Caching/Cached<X>ReadStore.cs`; the real store is
   registered as a keyed service (`SourceKey = "source"`).
2. **Invalidate after commit:** command handlers call `ICacheInvalidator.InvalidateAsync(tag)` **after**
   `SaveChangesAsync`, never before. Consumers invalidate in `AfterSaveAsync`.
3. **Keys carry a version:** `CacheKey.For("customers", Version, id)`; bump `Version` whenever the cached DTO changes
   shape.
4. **Tags** are `<svc>:<things>[:<id>]` and defined next to the feature (`CustomerCache.TagFor(id)`).
5. **What to cache:** by-id reads and small bounded lists. Not paged/searched lists of large tables, not data that
   depends on the caller's permissions, never per-user data without the user id in the key, never tokens or secrets.
6. Redis is never the source of truth. Data that must be fresh (a partner asking right after a change) is read from the
   source.
7. Only `BB.Redis`, `BB.Caching` and the allowed hosts reference Redis packages; Domain and Application see only
   `ICacheInvalidator` (`CachingRulesTests`).

## 8. Audit trail

- Business entities are audited by marking them in EF: `builder.IsAuditable(label: c => c.Name)`. The
  `AuditSaveChangesInterceptor` (`Platform.Audit.Client`) writes old/new values into the outbox of the same save; Audit
  stores them (`audit.entries.v1`).
- Register: `services.AddPlatformAudit(configuration, serviceName: "<Svc>")` and `AddKafkaOutbox<TDbContext>()`.
- Mark with `.IsNotAudited()`: secrets, password hashes, technical timestamps, row versions, large blobs.
- Security events (sign-in, lockout, password change, sessions) are Identity's; services do not invent their own.
- The audit trail holds who/what/when with names; technical logs hold `user.id` only.

## 9. Housekeeping

Tables that only grow (outbox, inbox, history, calls logs) have a purge job in the service's worker
(`<svc>.messaging.purge`, `<svc>.jobs.history-purge`), deleting in batches. A new growing table ships with its purge.
See [background-jobs.md](background-jobs.md).
