# Audit Plan

| | |
|---|---|
| Status | **Done** (2026-12-08). Phases A to D built on branch `feature/audit`; differences from this plan are listed in [As built](#as-built-differences-from-the-plan) |
| Date | 2026-12-08 |
| Scope | The existing `Platform/Audit` scaffold (`Audit.Api` and `Platform.Audit.Client`), its adoption in Sales, Inventory, Identity and Authorization, `Web.Bff` routes, and a new `audit` module in the frontend |
| Replaces | Phase 5 of [AUTH-PLAN.md](AUTH-PLAN.md) (this plan covers it and goes further) |

The plan in one paragraph: every service records **who changed what, when, and from which value to which value**,
automatically, inside the same database transaction as the change. The records travel through the service's outbox and
Kafka to the **Audit** service, which stores them append-only in its own schema. Sign-in and other security events from
Identity go to the same store. Administrators search all of it from an **Audit** section in the dashboard: across every
service, for one user, or for the history of one record.

---

## Contents

1. [Decisions](#1-decisions)
2. [Where we start from](#2-where-we-start-from)
3. [Architecture](#3-architecture)
4. [What is recorded](#4-what-is-recorded)
5. [Capture in the services: Platform.Audit.Client](#5-capture-in-the-services-platformauditclient)
6. [Messaging (Kafka)](#6-messaging-kafka)
7. [Data model (AUDITLOG schema)](#7-data-model-auditlog-schema)
8. [Audit API](#8-audit-api)
9. [Permissions](#9-permissions)
10. [Frontend](#10-frontend)
11. [Retention](#11-retention)
12. [Security requirements](#12-security-requirements)
13. [Phases and deliverables](#13-phases-and-deliverables)
    - [As built: differences from the plan](#as-built-differences-from-the-plan)
14. [Still open](#14-still-open)
15. [Out of scope](#15-out-of-scope)

---

## 1. Decisions

| # | Topic | Decision |
|---|---|---|
| A1 | Service | Build on the existing scaffold `Platform/Audit`: `Audit.Api`, own Oracle schema **`AUDITLOG`** (`AUDIT` is a reserved word in Oracle, so no user can have that name), dev port **5097** (already in its `launchSettings.json`). |
| A2 | Two kinds of record | **Data changes** (create / update / delete of business entities in any service) and **security events** (sign-in, failed sign-in, lockout, password change, session ended). Both in one store, told apart by `Category`. |
| A3 | How changes are captured | **Automatically**, by an EF Core interceptor in `Platform.Audit.Client`. An entity is audited only if it is marked auditable (opt-in), in the service's EF Core configuration (`IsAuditable(label: …)`, Infrastructure layer, so the Domain does not depend on audit). A property or owned type marked `IsNotAudited()` is never recorded. The attributes `[Auditable]` / `[NotAudited]` do the same and stay available. No hand-written audit calls in use cases. |
| A4 | Transport | The interceptor writes the audit entry into the **service's own outbox, in the same transaction** as the change. A change that rolls back leaves no audit record; a committed change always reaches Audit (outbox → Kafka → inbox). |
| A5 | Who did it | The actor is read from `ICurrentUser` when the change is saved. Its display name is **copied into the record** (the name at that moment). Work with no user (Kafka consumers, background jobs) is recorded as a **system** actor with the component name. |
| A6 | Append-only | Audit records are never changed. The API has no update or delete; only the retention job deletes (A8). |
| A7 | Reads | **Not audited** (who viewed what). Too much volume for its value now. |
| A8 | Retention | **2 years**, configurable. A daily job deletes older records. Oracle partitioning is deferred (§11). |
| A9 | Access changes | Role, role permissions and user role changes in Authorization are captured by the **same client** (their entities are `[Auditable]`). No dedicated access-change events. |
| A10 | Permissions | `Audit.Records.View` (data changes) and `Audit.SecurityEvents.View` (security events, more sensitive). Declared in a manifest like every other service. |

---

## 2. Where we start from

- **Backend: scaffold only.** `backend/Platform/Audit` has the right shape and no code. Every class is a TODO and
  `Audit.Api/Program.cs` only builds and runs an empty app.
  - `Audit.Domain`: `AuditRecord` (aggregate, append-only), `AuditRecordId`, `AuditOperation`, value objects `Actor`,
    `EntityReference`, `PropertyChange`, and `RetentionPolicy`.
  - `Audit.Application`: queries `SearchAuditTrail` and `GetEntityHistory`, handler `AuditEntryReceivedHandler`.
  - `Audit.Contracts`: event `AuditEntryRecorded`, `Topics`.
  - `Audit.Infrastructure`: empty `Persistence`, `Inbox`, `Messaging/Consumers`, and `PartitionMaintenanceJob`.
  - `Platform.Audit.Client`: `AuditSaveChangesInterceptor`, `ChangeExtractor`, `AuditableAttribute`,
    `NotAuditedAttribute`, `AuditOutboxWriter`, `DependencyInjection`.
  - Test projects exist with placeholder tests.
- **Already in place and reused:**
  - Identity publishes `identity.security-events.v1` (`SignInSucceeded`, `SignInFailed`, `UserLockedOut`,
    `PasswordChanged`, `SessionRevoked`) and `identity.users.v1`. Nobody consumes the security events yet.
  - `BB.Messaging`: outbox (`IOutbox`, `EfOutbox`, `OutboxPublisher`, `OutboxSaveChangesInterceptor`) and inbox
    (`KafkaInboxConsumer`), as used by Inventory, Sales, Identity and Authorization.
  - `BB.Security` / `ICurrentUser` (user id, name, email from the token).
  - `Platform.Authorization.Client`: permission manifest and `RequirePermission`.
  - `Web.Bff` YARP routes per service (`/api/<service>/*`, plus OpenAPI and Swagger routes).
- **Frontend:** `src/modules/audit/features/audit-log` is an empty folder; the module is not registered in
  `src/app/modules.ts`; `src/shared/api/generated/audit` is empty.

---

## 3. Architecture

```mermaid
flowchart LR
    subgraph Services
      SAL[Sales.Api]
      INV[Inventory.Api]
      AZ[AuthZ.Api]
      ID[Identity.Api]
    end
    SAL & INV & AZ & ID -->|"Platform.Audit.Client → outbox"| K[(Kafka)]
    ID -->|identity.security-events.v1| K
    ID -->|identity.users.v1| K
    K -->|audit.entries.v1, security events, users| AUD[Audit.Api]
    AUD --> DB[(Oracle AUDITLOG schema)]
    SPA[React SPA: Audit section] -->|/api/audit/*| BFF[Web.Bff] --> AUD
```

| Component | Responsibility |
|---|---|
| `Platform.Audit.Client` (in each service) | Detect changes of `[Auditable]` entities on `SaveChanges`, build one entry per changed entity, put it in the outbox of the same transaction. |
| `Audit.Api` | Consume entries, security events and user events through the inbox (exactly-once storage); serve search, details, entity history and filter lists; run retention. |
| `Web.Bff` | Route `/api/audit/*` (plus OpenAPI and Swagger) to `Audit.Api`, like the other services. |
| Frontend `audit` module | Audit log, record details, security events, history of one record. |

---

## 4. What is recorded

Every record answers: **who, when, which service, which record, what happened, what changed, in which request.**

| Field | Data change | Security event |
|---|---|---|
| Category | `DataChange` | `Security` |
| Service | `Sales`, `Inventory`, `Authorization`, `Identity`, ... | `Identity` |
| Action | `Created`, `Updated`, `Deleted` | `SignInSucceeded`, `SignInFailed`, `UserLockedOut`, `PasswordChanged`, `SessionRevoked` |
| Entity | type + id + label (for example `Customer` / `3f2a…` / "Al Noor Trading") | the user concerned |
| Actor | user id + name copied at that moment, or `System` + component | the user, or the attempted user name for an unknown user |
| Changes | list of property: old → new | — |
| Details | — | reason (`InvalidCredentials`, `LockedOut`, `Disabled`), session id, locked until |
| Correlation id | trace id of the request (all changes of one request share it) | trace id when available |
| Time | when the change was saved (UTC) | when the event happened (UTC) |

**First entities to audit**

| Service | `[Auditable]` | Not audited |
|---|---|---|
| Sales | `Customer` (`Order` with its lines once orders are stored; today Sales stores only customers) | warehouse copies (they are copies of Inventory data) |
| Inventory | `Warehouse` | |
| Authorization | `Role` (with its permissions), `UserAccess` (with its roles) | user copy, permission catalog (written by manifests, not by people), snapshots |
| Identity | `User` (profile, status) | `LocalCredential` (`[NotAudited]`: password hash, failed-attempt counter, lockout; these show up as security events instead), sessions, OpenIddict tables |

The outbox and inbox tables are never audited.

---

## 5. Capture in the services: Platform.Audit.Client

**Use in a service** (registration once, one line per audited entity in its EF Core configuration):

```csharp
services.AddPlatformAudit(configuration, serviceName: "Sales");     // registers the interceptor and writer
options.AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>());   // on the DbContext

// CustomerConfiguration (Sales.Infrastructure)
builder.IsAuditable(label: c => c.Name);              // label: shown as the record's name in the audit log
builder.Property(c => c.UpdatedAtUtc).IsNotAudited();  // the audit record has its own time
```

**How it works**

1. `SavingChanges`: the interceptor looks at the change tracker for `[Auditable]` entities that are added, modified or
   deleted.
2. `ChangeExtractor` builds one entry per **aggregate**:
   - Created: every audited property with its new value. Deleted: every audited property with its old value.
     Updated: only the properties whose value really changed.
   - **Owned types** are flattened into the owner (`ShippingAddress.City`).
   - **Child entities** of an audited aggregate (order lines, a role's permissions, a user's roles) are reported in the
     aggregate's entry, as added / removed / changed items (`Roles: + 7b1c…`), not as separate records.
   - Strongly-typed ids and value objects are written as their stored value (the value converter's provider value),
     so a `CustomerId` is the GUID and an `Email` is the string.
   - Values are written as invariant strings; long values are cut at 2,000 characters.
3. `AuditOutboxWriter` adds an `AuditEntryRecorded` message to the service's outbox (`IOutbox`), in the same
   `SaveChanges`, so the business change and its audit entry commit or roll back together.
4. The existing `OutboxPublisher` sends it to Kafka.

**Ids generated by the database:** our aggregates use GUID ids generated in code, so the id is known before the save.
An entity whose key is still temporary at `SavingChanges` is reported with its key read after the save (in
`SavedChanges`, still inside the transaction); if that is not possible for a given entity, the client throws at
startup rather than recording a wrong id.

---

## 6. Messaging (Kafka)

| Topic | Producer | Events | Key | Consumer |
|---|---|---|---|---|
| `audit.entries.v1` (**new**) | every service, through `Platform.Audit.Client` | `AuditEntryRecorded` | `{Service}/{EntityType}/{EntityId}`, so one record's changes stay in order | Audit |
| `identity.security-events.v1` (existing) | Identity | the five security events | userId | Audit (**new consumer**) |
| `identity.users.v1` (existing) | Identity | user lifecycle | userId | Audit (**new consumer**, for the user picker and current names) |

```csharp
public sealed record AuditEntryRecorded(
    Guid EntryId, string Service, string EntityType, string EntityId, string? EntityLabel,
    string Operation,                                    // Created | Updated | Deleted
    IReadOnlyList<AuditPropertyChange> Changes,          // Property, OldValue, NewValue
    AuditActor Actor,                                    // Type (User | System), UserId, Name
    string? CorrelationId, DateTime OccurredAtUtc);
```

- The topic is created in `backend/docker-compose.kafka.yml` like the others (3 partitions, not compacted).
- Same reliability rules as the existing topics: outbox on the producer, inbox (de-duplication by `message-id`) on the
  consumer.

---

## 7. Data model (AUDITLOG schema)

| Table | Main columns |
|---|---|
| `AUDIT_RECORDS` | Id, Seq (growing number from the database, the paging tie-breaker), Category, Service, Action, EntityType, EntityId, EntityLabel, ActorType, ActorId, ActorName, CorrelationId, Changes (JSON), Details (JSON), OccurredAtUtc, ReceivedAtUtc |
| `USERS` | copy fed by `identity.users.v1` (id, user name, display name, active) for the user filter |
| `INBOX_MESSAGES` | from `BB.Messaging` |

**Indexes** (the table will be the largest in the system; every search is by time plus one filter):

- `(OCCURRED_AT_UTC DESC, SEQ DESC)`: the default list and keyset paging.
- `(ACTOR_ID, OCCURRED_AT_UTC, SEQ)`: what one user did.
- `(SERVICE, ENTITY_TYPE, ENTITY_ID, OCCURRED_AT_UTC, SEQ)`: history of one record.
- `(CATEGORY, ACTION, OCCURRED_AT_UTC, SEQ)`: for example every failed sign-in.
- `(CORRELATION_ID)`: everything done in one request.

Each filter index ends with the whole paging order (`OCCURRED_AT_UTC`, `SEQ`), so one page is read in order from the
index and the scan stops there; without `SEQ` Oracle sorted every match first (phase D, "Measured").

`Changes` and `Details` are JSON text in `CLOB` columns with an `IS JSON` check constraint (the native `JSON` type was left out to keep EF Core mapping simple). They are shown, not searched; text search covers
`EntityLabel`, `EntityId` and `ActorName` only.

---

## 8. Audit API

Routed by `Web.Bff` as `/api/audit/*`, with Swagger like the other services.

| Endpoint | Purpose |
|---|---|
| `GET /records?category&service&entityType&entityId&action&actorId&from&to&text&cursor&pageSize` | Search. Newest first, **keyset paging** (`nextCursor`), `pageSize` at most 100, default range the last 7 days. |
| `GET /records/{id}` | One record with all its changes or details. |
| `GET /records?correlationId=…` | Everything done in the same request (same search endpoint). |
| `GET /entities/{service}/{entityType}/{entityId}/history` | Every change of one record, oldest first. |
| `GET /facets` | Values for the filter drop-downs: services, entity types per service, actions. Cached in memory for 5 minutes (it needs a full scan). |
| `GET /users?search=` | User picker for the "who" filter (from the `USERS` copy). |

A user with only `Audit.Records.View` never receives security records, and a user with only
`Audit.SecurityEvents.View` never receives data changes; the filter is applied on the server.

---

## 9. Permissions

| Code | English | Arabic |
|---|---|---|
| `Audit.Records.View` | View the audit log | عرض سجل التدقيق |
| `Audit.SecurityEvents.View` | View security events | عرض الأحداث الأمنية |

- Declared by `Audit.Api` with `AddPlatformAuthorization(…, AuditPermissions.Declare)`; `Audit` is added to
  `AuthZ:Catalog:ExpectedServices`.
- The seeded administrator role gets both.

---

## 10. Frontend

A new module `audit` (`npm run generate:module -- audit`; the empty folder is replaced), shown in the sidebar's
**Administration** section, only to users with one of the two permissions.

| Feature | Screen | Permission |
|---|---|---|
| `audit/audit-log` | Table: time, user, service, action, record (type + label), short summary of the change. Filters: date range, service, entity type, action, user, text. "Load more" paging. A row opens a **details panel**: the changes as Property / Old / New, the actor, the correlation id with a link to "everything in this request", and a link to the record's history. | `Audit.Records.View` |
| `audit/security-events` | Sign-ins, failed sign-ins (with reason), lockouts, password changes, ended sessions. Filters: date range, event, user. | `Audit.SecurityEvents.View` |
| `audit/entity-history` | Timeline of one record (`/audit/history/:service/:entityType/:entityId`), each step with its changes. | `Audit.Records.View` |

- **History from business screens:** Customers and Warehouses get a "History" action that **links** to the
  `entity-history` route (shown with `<Can>`). It is a link, not an import, because a module never imports another
  module.
- Property names are shown as recorded (`Name`, `Phone`, `ShippingAddress.City`); translated labels per entity are a
  later improvement (§14).
- Dates in the user's locale; Arabic default, RTL; every feature with its test; API through the generated client.

---

## 11. Retention

- `Audit:Retention:Days` = **730** by default. A daily background job deletes records older than that, in batches.
- **As built:** `AuditRetentionJob` (`Audit.Infrastructure/BackgroundJobs`) runs at startup and then every
  `Audit:Retention:Interval` (default one day; Development: one minute). It sends `PurgeExpiredRecordsCommand`
  (`RetentionPolicy` in the Domain fixes the cutoff once per run), which deletes `Audit:Retention:BatchSize` records
  (default 5,000) per statement, oldest first through the time index, until a batch comes back smaller. Each batch
  commits on its own, so no long lock. `Audit:Retention:Enabled = false` turns it off; values out of range
  (`Days` < 1, `Interval` < 1 minute, `BatchSize` outside 1..100,000) stop the service at startup. A record exactly at
  the cutoff is kept.
- **Partitioning deferred.** Monthly interval partitions would make deletion instant, but we develop on Oracle Free
  (`gvenzl/oracle-free:23`), which also limits user data to 12 GB. We first confirm the production edition, then
  decide; the scaffold's `PartitionMaintenanceJob` becomes the retention job until then.

---

## 12. Security requirements

- No secret is ever recorded: credentials are `[NotAudited]`, and the client's tests check that no property named like
  a password, hash, secret or token is recorded on the audited entities.
- No update or delete endpoint; the `AUDITLOG` database user is the only writer.
- Every endpoint requires a permission (fail closed, as in the other services).
- Security records are visible only with `Audit.SecurityEvents.View`.

---

## 13. Phases and deliverables

Each phase ends with a working demo, a green build (0 warnings) and green tests.

### Phase A: Audit service and security events

**Done** (`71fa11c`).

- **Delivered:**
  - `Audit.Domain`, `Audit.Application`, `Audit.Infrastructure` filled in: `AuditRecord`, EF Core on the `AUDITLOG`
    schema with migrations, inbox.
  - Consumers for `identity.security-events.v1` and `identity.users.v1`.
  - API: search, details, facets, users (§8). Permissions manifest (§9). Gateway routes and Swagger.
  - Setup in `backend/README.md` (`createAppUser AUDITLOG …`) and the `Audit` entry in `ExpectedServices`.
- **Demo:** a failed sign-in and a lockout appear in `GET /api/audit/records` with the user and the reason.

### Phase B: Change capture in every service

**Done** (`c7619a4`).

- **Delivered:**
  - `Platform.Audit.Client` (§5), `AuditEntryRecorded`, topic `audit.entries.v1`, consumer in `Audit.Api`.
  - Adopted in Sales, Inventory, Authorization and Identity, with the entities in §4.
  - Unit tests of `ChangeExtractor` (create, update of only changed properties, delete, owned types, child items,
    `[NotAudited]`) and an integration test: a rolled-back save produces no entry.
- **Demo:** editing a customer's phone shows old → new with the editor's name; assigning a role to a user and deleting a
  warehouse appear with who and when.

### Phase C: Audit screens

**Done** (`9a02346`).

- **Delivered:** the `audit` module with the three features in §10; "History" links in Customers and Warehouses;
  Arabic and English.
- **Demo:** the AUTH-PLAN phase 5 demo through the UI: a failed sign-in, a lockout and a role assignment appear in the
  audit section with who did it and when; then a customer's history from the Customers screen.

### Phase D: Retention and hardening

**Done.**

- **Delivered:** retention job (§11); a volume check (for example 1 million records: search and history stay fast on
  the indexes in §7); `AUTH-PLAN.md` updated to point here for phase 5.
  - `AuditRetentionJob` and `PurgeExpiredRecordsCommand` (§11), with unit tests (policy, batches, the record exactly at
    the cutoff is kept) and integration tests of the real `DELETE` and of the job on SQLite.
  - Migration `AuditIndexesEndWithSeq` (§7), the "load more" query fix and the facets cache, all found by the volume
    check below.
  - Duplicate user in the picker: `AUDITLOG.USERS` had two `admin` rows. Cause: the Identity schema was recreated, so
    `admin` came back with a new id, and the copy never drops a user Identity no longer has (Identity sends no event
    for it). Fix: the copy keeps one row per user name; when a user is registered or updated, any other copy with the
    same user name and an older last event is dropped (an older event arriving late does not bring the stale row back).
    The stale dev row was deleted by hand. `AUTHZ.USERS` has the same stale `admin` row (with its two roles); it is not
    changed here, because a user copy in Authorization carries roles and a permission snapshot, so dropping it is not
    the same small fix (§14 item 7).
- **Demo (2026-12-08, dev):** four records were stored 760, 790, 820 and 729 days in the past; within a minute the job
  logged "deleted 3 records older than 2024-12-08T13:38Z in 1 batches"; the 729-day record and the million synthetic
  records were untouched. The batch `DELETE` starts its index range scan at the cutoff (about 20 buffer gets per run
  when nothing is due).
- **Measured** (2026-12-08). 1,000,000 synthetic records (spread over the last 729 days: 85% data changes in four
  services, 15% security events, 200 users plus `admin` with 10%, about 20 records per entity, three per correlation
  id) next to the 66 real ones, loaded with a SQL script kept outside the repository and deleted afterwards. Oracle
  Free 23 in Docker on a developer laptop. Times are medians of 5 calls through Web.Bff with an admin token, so they
  include the gateway, JSON and reading the CLOB columns; 25 records per page unless stated.

  | Query | Before the fixes | After |
  |---|---|---|
  | Default list (last 7 days) / whole 2 years | 38 ms / 37 ms | 39 ms / 35 ms |
  | One user, last 7 days | 49 ms | 38 ms |
  | One user with 100,000 records, 2 years | **470 ms** (sorts every match) | 33 ms |
  | One user with 5,000 records, 2 years | 53 ms | 32 ms |
  | History of one record (20 records) | 32 ms | 30 ms |
  | Category + action (`SignInFailed`), 7 days / 2 years | 38 ms / **143 ms** | 42 ms / 33 ms |
  | Correlation id | 14 ms | 14 ms |
  | "Load more" 150 pages deep (rows 14,901–15,000, 100 per page) | index walked from the newest record, grows with depth | 109 ms per page, 106 buffer gets, flat |
  | Same, for the user with 100,000 records | 1,298 buffer gets per page at 10,000 deep, growing | 98 ms per page, flat |
  | Text search (7 days) | 54 ms | 71 ms |
  | Filter values (`/facets`) | **460 ms** (full scan, on every audit log visit) | 10 ms cached; a full scan at most every 5 minutes |
  | User picker | 8 ms | 12 ms |

  Every plan uses the §7 indexes. Three fixes came out of it: `SEQ` at the end of the filter indexes (no sort of all
  matches); a redundant `OCCURRED_AT_UTC <= cursor time` next to the cursor's `OR`, so the range scan starts at the
  cursor instead of filtering from the newest record; and the facets cache. Two notes for operations: a plan compiled
  while the table was nearly empty stays in use after a bulk load (history took 3 s until the statistics were
  gathered and the cached plans flushed), so gather statistics with `no_invalidate => false` after any bulk load; and
  the load itself took 15 minutes on Oracle Free because of its 10 MB redo logs, which production will not have.

---

## As built: differences from the plan

- **Actor types:** besides `User` and `System`, `Anonymous` (a sign-in attempt with an unknown user name) and
  `Unknown` (a person did it but the event does not say who, for example an administrator's password reset).
- **USERS copy:** also keeps the email and the time of the last event applied (so a late, older event does not undo a
  newer one), and one row per user name (phase D).
- **Entity history** returns at most 500 records.
- **Indexes:** the filter indexes end with `SEQ` (§7); `IX_AUDIT_RECORDS_ACTOR` and `IX_AUDIT_RECORDS_ENTITY` are
  created by the migrations by hand, because EF Core cannot declare indexes on complex-property columns.
- **Facets** are cached in memory for 5 minutes (§8).
- **Retention:** the scaffold's `PartitionMaintenanceJob` became `AuditRetentionJob`; besides `Days` it has `Interval`,
  `BatchSize` and `Enabled` (§11).
- **AUTH-PLAN phase 5** expected the actor from a `user-id` Kafka header; the actor is read from the signed-in user when
  the change is saved instead, and work done by Kafka consumers is recorded as `System` (§14 item 2).
- **Client IP and browser** in security events (§14 item 1) were not added.

---

## 14. Still open

1. **Client IP and browser** in security events: Identity's events do not carry them. Adding them changes
   `Identity.Contracts`. Proposed: yes, in phase A, as optional fields.
2. **Actor for changes made by Kafka consumers:** recorded as `System`. The `user-id` Kafka header from AUTH-PLAN §9
   would let us record "system, on behalf of <user>". Proposed: later, not needed for the first phases.
3. **Friendly names for referenced ids** (a user's roles are recorded as role ids): the UI can resolve user ids from the
   `USERS` copy; other ids (roles, warehouses) show the id with a link to that record's history, whose label names it.
   A lookup of the latest label per record can come later.
4. **Translated property names** per entity in the UI (Arabic and English).
5. **Export** of a search result to CSV / Excel.
6. **Production retention of the topic and the outbox:** confirm Kafka replication and retention before the first
   deployment, so no committed entry can be lost before Audit stores it.
7. **Stale users in `AUTHZ.USERS`:** Authorization's user copy can keep a user Identity no longer has (in dev: the old
   `admin` after the Identity schema was recreated, with its roles). Harmless for access (no token can be issued for
   it), but it shows in the Administration screens. A fix needs a way to remove a user from Authorization (roles,
   snapshot tombstone), or Identity publishing a "user removed" event.
8. **Partitioning** once the production Oracle edition is known (§11): monthly partitions would make retention a
   partition drop.

---

## 15. Out of scope

- Auditing reads (A7).
- Changes made directly in the database, outside the services (would need database-level auditing).
- Restoring a record to an earlier version from the audit log.
- Alerts on suspicious activity (for example many failed sign-ins): a possible later use of the security events.
