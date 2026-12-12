# Round-2 readiness review: critical and high fixes

Fixes for the critical and high findings of the round-2 register (`FINDINGS-REGISTER.ar.md`), all verified against
commit 861060b before work started. Branch: `fix/round2-critical-high`. Medium and low findings (A-02, A-08, B-02 to
B-06, C-*) are not part of this change.

| Id | Severity | Finding | Status |
|---|---|---|---|
| A-04 | Critical | Kafka with no TLS or authentication; any client can write the permissions topic | Fixed |
| A-01 | High | Every pod publishes the outbox; duplicates and races | Fixed |
| A-05 | High | Oracle pool and timeouts left at driver defaults | Fixed |
| A-06 | High | Readiness ignores Oracle and stale permissions | Fixed |
| A-07 | High | Sign-in and refresh limits are per IP only | Fixed |
| A-09 | High | No Kubernetes deployment; images run as root; migrations only in Development | Fixed (chart not rendered here) |
| B-01 | High | No optimistic concurrency; last save silently wins | Fixed |
| A-03 | High | A poison message blocks its partition forever | Fixed |

## A-04: Kafka security

- `KafkaOptions` gains these settings:
  - `SecurityProtocol` and `SaslMechanism` (default `ScramSha512`)
  - `SaslUsername` and `SaslPassword`
  - `SslCaLocation`, `SslCertificateLocation`, `SslKeyLocation` and `SslKeyPassword`
  - `AllowPlaintext`
- Every producer, consumer and admin client gets them through `KafkaClientSettings.WithPlatformSettings(...)`. An
  architecture test (`KafkaRulesTests`) fails if a new client config skips it.
- `KafkaOptionsValidator` runs at start. Outside `Development` it refuses `Plaintext` and `SaslPlaintext` unless
  `Kafka:AllowPlaintext` is `true`, which only the local many-pod compose stack sets. It also checks that SASL has a
  user and password, and that a client certificate comes with its key.
- `backend/deploy/kafka/kafka-users.yaml` defines one Strimzi user per service, with ACLs. Only `authz-api` can write
  `authz.effective-permissions.v1`. See `backend/deploy/kafka/README.md`.

## A-01: one outbox publisher at a time

- Each schema with an outbox (Inventory, Sales, Identity, AuthZ) gets an `OUTBOX_LOCK` table with one row (migration
  `AddOutboxLock`).
- A publishing round opens a transaction and takes `SELECT … FOR UPDATE NOWAIT` on that row. It then sends the batch,
  marks the messages as sent, and commits.
- A pod that finds the row locked (ORA-00054) skips the round and retries one second later. Only one pod publishes at
  a time, and a pod that dies releases the lock with its session.
- An Oracle row lock was chosen over a Redis lease because AuthZ has no Redis, and Redis is never required.
- Tests: SQLite, plus two tests against a real Oracle that run when `COMPANY_ORACLE_TEST_CONNECTION` is set. One
  checks that a second transaction is refused. The other runs two concurrent publishers and checks that every row is
  sent exactly once. Both pass against the local database.

## A-05 and A-06: Oracle pool, timeouts and readiness

- The `Database` section sets these defaults:

  | Setting | Default |
  |---|---|
  | `MaxPoolSize` | 20 |
  | `ConnectionTimeout` | 15 s |
  | `CommandTimeout` | 30 s |
  | `ReadinessTimeout` | 3 s |

- `GetPlatformConnectionString` adds `Max Pool Size` and `Connection Timeout` unless the connection string already
  sets them. A value in the connection string wins.
- Every service with a schema registers a `database` readiness check (`CanConnectAsync` with a timeout). Readiness is
  not liveness, so an Oracle outage takes pods out of the Service but restarts none. The probe's `failureThreshold`
  (30 s in the chart) rides out a short blip.
- Stale permissions (`PermissionCache` section):
  - `StaleAfter` defaults to 2 minutes; 0 turns the check off. `CheckInterval` defaults to 15 s.
  - The snapshot consumer compares its position with the topic's high watermark.
  - A pod whose permission cache has not caught up within `StaleAfter` fails `/health/ready`.
  - This trades some availability for not deciding access on old permissions. If Kafka is down for longer than
    `StaleAfter`, every pod goes unready, so pick the value with that in mind.

## A-07: rate limits that one client cannot dodge or abuse

Web.Bff now uses several limiters:

| Limiter | Partition | Default |
|---|---|---|
| Password sign-in | Account (`userName`, read by `SignInAccountReader` from JSON bodies up to 16 KB), else IP | Existing `SignIn` |
| Password sign-in, global | Client IP (`SignInPerIp`) | 300/min |
| Sign-in flow | `company.signin` cookie, else IP (`SignInFlowPerIp`) | 600/min |
| Refresh | Session (hash of the refresh token), else IP | Existing `Refresh` |

The real client IP is needed for these limits. Outside `Development`, Web.Bff therefore refuses to start without
`ForwardedHeaders:KnownNetworks` or `KnownProxies`.

## A-09: deployment

- All eight .NET images run as the unprivileged `app` user (`USER $APP_UID`).
- The new frontend image (`frontend/deploy/Dockerfile`) is nginx-unprivileged, running as UID 101.
- `dotnet <Api>.dll --migrate` brings the schema up to date and exits. Pods still migrate only in `Development`.
- Shared Helm chart: `backend/deploy/helm/platform-service`, with one values file per service.
  - Deployment hardening: non-root, read-only root filesystem, no capabilities, no service-account token.
  - Probes: readiness, liveness and startup, as described for A-05 and A-06.
  - Scaling and disruptions: HPA (2 to 6 replicas), a PodDisruptionBudget, and ingress routing.
  - Kafka SASL settings come from the Strimzi user Secret.
  - The migration Job runs as a `pre-install,pre-upgrade` hook. See the chart's README.
- `.github/workflows/ci.yml` builds and tests the backend and the frontend, builds every image, and fails if an image
  runs as root.
- **Not checked:** the Helm templates have not been rendered (Helm is not installed on the development machine), and
  the CI workflow has not run (nothing is pushed). Run `helm lint` / `helm template` with each values file before the
  first install.
- The many-pod compose stack runs as `Production`, so it does not migrate on start. Run the APIs once in Development,
  or with `--migrate`, against its database first.

## B-01: optimistic concurrency

- `Warehouse`, `Customer`, `Role` and `User` implement `IVersioned`.
  - The new column is `ROW_VERSION`. It starts at 1 and is an EF concurrency token.
  - Every change a person makes increments it. Sign-in bookkeeping (last sign-in, failed attempts) does not, so a user
    signing in never makes an administrator's open form stale.
- DTOs return `version`. Update requests must send it back.
  - A missing version is a 400 (`Concurrency.VersionRequired`).
  - A different version is a 409 (`Concurrency.Conflict`), and nothing is saved.
- `PlatformExceptionHandler` handles saves that lose a race:
  - Two saves of the same version at the same moment: EF's `DbUpdateConcurrencyException` is answered with the same
    409.
  - A unique index violation (ORA-00001) is a 409 `Conflict.Duplicate`.
  - Neither is logged as an error.
- Sales gets a unique index on `CUSTOMERS.EMAIL`. The application check alone let two pods save the same email.
- Migration `AddRowVersion` covers all four schemas; the Sales one also creates `UX_CUSTOMERS_EMAIL`.
- Frontend:
  - The four edit screens send the version they read.
  - A conflict shows "Someone else changed this record after you opened it" (Arabic and English) instead of blaming a
    field, and the list is refetched.
- Not covered: assigning roles to a user and changing a password carry no version. Their tables are not versioned,
  and the 409 mapping only covers a lost race there.

## A-03: dead-letter topics

- After `Kafka:ConsumerMaxAttempts` failed attempts (default 10; 0 means never), the inbox consumer copies the message
  to `<topic>.dlq` (suffix `Kafka:DeadLetterTopicSuffix`).
  - The copy keeps the original headers and adds `dlq-consumer-group`, `dlq-error`, `dlq-attempts`, `dlq-source` and
    `dlq-at-utc`.
  - The consumer then commits the offset, so the partition moves on.
- Nothing is dead-lettered while the service's database does not answer. An outage is not a poison message.
- `docker-compose.kafka.yml` creates the `.dlq` topics locally. Replay is manual for now.

## Verification

- `dotnet build Company.sln` reports 0 errors, with warnings treated as errors.
- Every backend test project passes. The Oracle-backed outbox tests run only with `COMPANY_ORACLE_TEST_CONNECTION` set
  (and passed against the local database).
- The architecture tests need `COMPANY_BACKEND_ROOT` when the build uses `--artifacts-path`.
- Frontend: lint, typecheck and all 166 tests pass.
- The new migrations are applied to the local Oracle: versions start at 1, `OUTBOX_LOCK` is seeded, and the unique
  email index exists.
