# Round-3 readiness review: next fixes

These are the fixes for the ten items of the round-3 list (`NEXT-FIXES.en.md`). Every item was checked against commit
32098ba before work started, and all ten were real. Branch: `fix/round3-next-fixes`. The "Production infrastructure"
table of that list covers deployment decisions, not code, and is not part of this change.

| # | Id | Finding | Status | Commit |
|---|---|---|---|---|
| 1 | D-01 | notification-api cannot read its own consumer group | Fixed (no fresh Strimzi install run) | d12a658 |
| 8 | B-04 | Topics only in docker compose; partitions undecided | Fixed (not applied to a cluster) | d12a658 |
| 2 | A-02 | Seeders and background jobs run in every pod | Fixed | fa09dfc |
| 3 | — | Identity, authz and audit ran as one pod | Fixed in the chart rules (pod-kill test not run) | fa09dfc |
| 10 | C-01 | Sales and Inventory have no architecture tests | Fixed | 7d78529 |
| 4 | — | Customer list reads Oracle every time, pages with OFFSET | Fixed | fbab427 |
| 7 | C-02 | Access token in localStorage | Fixed | 80eafcc |
| 6 | B-03 | No idempotency for POST | Fixed | bd3402e, 89936e3 |
| 5 | A-08 | No metrics | Fixed | 6f444b3 |
| 9 | B-05 | No compatibility policy for events | Fixed | 8e53b6b |

Also on the branch: 002f11f moves every Microsoft package from 10.0.15 to 10.0.16 and pins
`Microsoft.Bcl.Cryptography` 10.0.16. NuGet audit had started failing the build (warnings are errors) on
GHSA-47j5-f64q-w7xc (`Microsoft.Extensions.Identity.Core` 10.0.15) and GHSA-jhxf-6qff-p2jg (a transitive
`Microsoft.Bcl.Cryptography` 10.0.2). Both are fixed by upgrading. No advisory is suppressed.
`CentralPackageTransitivePinningEnabled` is now on, so a central version also pins transitive copies.

## 1 and 8: Kafka ACLs and topics as code

- Every `KafkaUser` may use the consumer groups that start with its own name plus `-` (prefix ACL). A new
  `{ClientId}-…` group, such as notification-api's `-realtime-topics`, works on a fresh install without a manual
  patch.
- `backend/deploy/kafka/kafka-topics.yaml` declares every topic and its `.dlq` twin:
  - 3 replicas and `min.insync.replicas` 2;
  - partitions fixed now (12 for user-keyed topics, 6 for entity-keyed topics, 3 for manifests, 1 for each `.dlq`),
    matching `docker-compose.kafka.yml`.
- `KafkaDeployRulesTests` checks that every group id in the code is granted, and that every topic is declared.
- Not done here: a fresh Strimzi install that confirms notification-api becomes ready.

## 2 and 3: one seeder run per release, one job runner per cycle

- Identity and Authorization seed in the `--migrate` run mode, which the chart runs once per release as a pre-upgrade
  Job. On start they seed only in `Development`.
- A shared `IJobLock` keeps each job to one runner. It locks the `JOB_LOCK` row with `SELECT … FOR UPDATE NOWAIT` and
  records the last run on success. Migrations `AddJobLock` for AUDITLOG and AUTHZ.
  - `AuditRetentionJob` runs once per cycle.
  - The AuthZ `SnapshotReconciler` runs on one pod per rollout.
- `DeployRulesTests` keeps every service at two pods or more, with the PodDisruptionBudget on.
- Not done here: a run with three replicas in a cluster, and killing pods under traffic.

## 10: architecture tests for Sales and Inventory

The empty `Test1` files are gone. Each project now has the AuthZ and Identity rules for:

- layer boundaries;
- other services, reached only through their contracts;
- handlers in the application layer;
- the DbContext in infrastructure.

There are 12 tests in each project.

## 4: customer list on indexes, customers cached by id

- **List order and paging:** the list is ordered by `UPPER(NAME), EMAIL` and pages with an opaque cursor, so there is
  no `OFFSET`.
- **Search:** a prefix match on name, email or phone. Each is a top-N branch on an index that carries the list order
  (migration `CustomerListIndexes`).
- **Total count:** counted only when `includeTotal=true`. The SPA asks for it on the first page only.
- **Caching:** a customer by id is cached under its own tag and the warehouse tag, and invalidated after update and
  delete.
- **Shared types:** one `PagedResult` and the new `CursorPage` in BB.Application replace four copies.
- **Measured** on local Oracle Free with 20,000 customers (database-side request mix):

  | | Before | After |
  |---|---|---|
  | Requests/s | 158 | 679 |
  | p95 | 825 ms | 58 ms |

## 7: access token in memory only

- `shared/auth/tokenStorage.ts` keeps the token in a module variable, and a reload signs in again through the BFF's
  cookie.
- On load it removes the old `localStorage` key and the IndexedDB key database.
- `crypto.ts` is deleted.
- docs/plans/AUTH-PLAN.md is updated.

## 6: Idempotency-Key on create endpoints

- `.WithIdempotency()` (BB.Web) is on every create and assign endpoint: customers, warehouses, users, roles, and role
  assignment. `IdempotencyRulesTests` fails if a new `Create*`/`Assign*` POST lacks it.
- **What is stored:** each service keeps the key in its own schema, in the `IDEMPOTENCY_KEYS` table (migration
  `AddIdempotencyKeys` in Sales, Inventory, Identity and AuthZ), for 24 hours. The key is hashed together with the
  user, method and path. The request fingerprint is salted with the key.
- **How a request is answered:**

  | Situation | Answer |
  |---|---|
  | The same key and body again | The stored response, with `Idempotent-Replayed: true` |
  | The same key with a different body | 422 |
  | The same key while the first request still runs | 409 |
  | The first request failed with a 5xx | The key is released |

- **SPA:** a create form keeps the same key while its body is unchanged, so a retry after a timeout replays instead of
  creating twice. It takes a new key after a success.
- **Tests:** 14 in BB.Web.Tests (SQLite) and 2 against Oracle. 89936e3 fixes a 1-in-50 flake in the SQLite tests,
  which came from the test sharing one connection.

## 5: metrics

docs/reference/METRICS.md has the details.

- **Endpoint:** `/metrics` (Prometheus format) on every .NET service and Web.Bff. It answers direct requests only, so
  it is not reachable through the ingress or the BFF proxy.
- **What it reports:**
  - requests per route;
  - runtime;
  - the Oracle pool against its max;
  - outbox backlog and age;
  - Kafka consumer lag (from an admin client);
  - permission cache age;
  - FusionCache hits and misses.
- **Chart:** a ServiceMonitor per service, or annotations.
- **Alerts and dashboard:** `deploy/observability` holds the PrometheusRule and the generated Grafana dashboard.
  - Alerts: outbox backlog or consumer lag growing for 5 minutes, outbox stuck, permission cache stale, 5xx rate, and
    the Oracle pool nearly full.
  - The alerts have promtool unit tests, which CI runs.
- **Locally:** Prometheus and Grafana in `docker-compose.metrics.yml`.
- **Checked against running services:** Sales and Inventory, scraped by local Prometheus. Every dashboard query
  returned data except the 5xx and cache-hit panels, which had no traffic of that kind.
- Not done here: the Helm chart was not rendered (no helm on this machine).

## 9: event compatibility

The policy is in docs/reference/EVENT-COMPATIBILITY.md:

- topic names end in their version;
- only additive changes within a version;
- a new `.v<n+1>` topic for a breaking change;
- consumers ignore unknown fields.

Every event has a baseline sample in its producer's contracts project. `EventContractTests` (in CI) check that the
current contract:

- reads each sample;
- writes every field of it back;
- reads it with unknown fields added.

They also check that every event a consumer reads has a sample. A removed field, a new required field, and null in a
non-nullable field were each confirmed to fail.

## Checks

- Backend: `dotnet build` and `dotnet test Company.sln`, including the Oracle-backed tests on local Oracle. The last
  full run had two failures in code this branch does not touch: `RateLimitPartitionTests.A_post_without_a_user_name_counts_per_address`
  (Web.Bff.Tests) and `RedisDownTests.Memory_still_caches_hits` (BB.Caching.Tests). Both pass on their own, both passed
  in the full run before, and both depend on timing under load. They are left for a separate fix.
- Frontend: `npm run lint`, `typecheck`, `test` (175) and `build`, all green.
