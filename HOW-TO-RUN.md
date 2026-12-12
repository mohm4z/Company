# How to run Company

How to run the platform on a developer machine, what a staging or test environment needs, and what production needs
on top of that.

| | |
|---|---|
| Updated | 2026-12-09 (after the caching + realtime work, branch `feature/caching-realtime`) |
| Details | [README.md](README.md) (features, design), [backend/README.md](backend/README.md) (per-service notes, runbooks), [frontend/README.md](frontend/README.md) |
| Known gaps | [docs/PLATFORM-CHALLENGES.md](docs/PLATFORM-CHALLENGES.md), [docs/CACHING-REALTIME-PLAN.md §12](docs/CACHING-REALTIME-PLAN.md#12-still-open) |

## Contents

1. [What runs](#1-what-runs)
2. [Developer machine](#2-developer-machine)
3. [Staging / test environment](#3-staging--test-environment)
4. [Production](#4-production)
5. [Checklists](#5-checklists)

---

## 1. What runs

| Piece | What it is | Dev port | Needs |
|---|---|---|---|
| Frontend | React SPA (Vite in dev, static files elsewhere) | 5173 | Web.Bff, Notification |
| `Web.Bff` | Gateway (YARP) + sign-in endpoints `/bff/auth/*` | 5016 | Identity, Kafka, Redis |
| `Identity.Api` | Users, sign-in, our own tokens (OpenID Connect) | 5061 | Oracle `IDENTITY`, Kafka, Redis |
| `AuthZ.Api` | Permissions, roles, user roles | 5063 | Oracle `AUTHZ`, Kafka |
| `Audit.Api` | Audit trail | 5097 | Oracle `AUDITLOG`, Kafka, Redis |
| `Notification.Api` | Realtime hub (SignalR) `/hubs/notification` | 5065 | Kafka, Redis |
| `Workflow.Api` | Workflow engine: cases, tasks, timers, jobs (`docs/WORKFLOW-PLAN.md`; being built, no endpoint yet) | 5067 | Oracle `WORKFLOW`, Kafka |
| `Sales.Api` | Customers (+ copy of warehouses) | 5087 | Oracle `SALES`, Kafka, Redis |
| `Sales.Worker` | Sales background jobs (Hangfire): message purge, job history purge | 5088 | Oracle `SALES` (+ `HF_*` tables), Kafka, Redis |
| `Inventory.Api` | Warehouses | 5071 | Oracle `INVENTORY`, Kafka, Redis |
| `Inventory.Worker` | Inventory background jobs (Hangfire): message purge, job history purge | 5072 | Oracle `INVENTORY` (+ `HF_*` tables), Kafka, Redis |
| Oracle Free 23 | One schema (user) per service | 1521 | — |
| Kafka (KRaft) + Kafka UI | Events between services | 9092 / UI 8080 | — |
| Valkey (Redis) + RedisInsight | Cache and coordination (two roles) | 6379 / UI 5540 | — |
| Elasticsearch + Kibana | Technical logs (optional in dev) | 9200 / 5601 | — |
| Prometheus + Grafana | Metrics, dashboard and alerts (optional in dev) | 9090 / 3000 | the services' `/metrics` |

Every service except Identity also checks the access token against Identity (`Authentication:Authority`), so
**Identity must be running** before anyone can sign in.

---

## 2. Developer machine

### 2.1 Prerequisites

- Windows, macOS or Linux with **Docker Desktop** (about 8 GB RAM for Docker with Oracle + Kafka + Redis; 3 GB more for
  Elasticsearch/Kibana).
- **.NET SDK 10.0.404** or a later 10.0.x (`backend/global.json`).
- **Node.js 22 LTS** or newer, with npm.
- Free ports: 1521, 5016, 5061, 5063, 5065, 5071, 5087, 5088, 5097, 5173, 5540, 6379, 8080, 9092 (and 5601, 9200 for logs;
  3000, 9090 for metrics).
- Free ports: 1521, 5016, 5061, 5063, 5065, 5067, 5071, 5087, 5097, 5173, 5540, 6379, 8080, 9092 (and 5601, 9200 for
  logs; 3000, 9090 for metrics).

### 2.2 One-time setup

Run from the repository root unless a step says `backend/`.

**Oracle** (container + one user per service; passwords are throwaway values that match `appsettings.Development.json`):

```bash
docker run -d --name company-oracle -p 1521:1521 \
  -e ORACLE_PASSWORD=OracleDev123 \
  -e APP_USER=SALES -e APP_USER_PASSWORD=SalesDev123 \
  gvenzl/oracle-free:23-slim-faststart

# when `docker ps` shows it healthy:
docker exec company-oracle createAppUser INVENTORY InventoryDev123 FREEPDB1
docker exec company-oracle createAppUser IDENTITY IdentityDev123 FREEPDB1
docker exec company-oracle createAppUser AUTHZ AuthzDev123 FREEPDB1
docker exec company-oracle createAppUser AUDITLOG AuditDev123 FREEPDB1
docker exec company-oracle createAppUser WORKFLOW WorkflowDev123 FREEPDB1
```

**Kafka, Redis (and optionally the logs stack)**, from `backend/`:

```bash
docker compose -f docker-compose.kafka.yml up -d          # broker :9092, creates all topics, Kafka UI :8080
docker compose -f docker-compose.redis.yml up -d          # Valkey :6379 (password RedisDev123), RedisInsight :5540
docker compose -f docker-compose.observability.yml up -d  # optional: Elasticsearch + Kibana :5601
docker compose -f docker-compose.metrics.yml up -d        # optional: Prometheus :9090 + Grafana :3000
```

**Tools and packages:**

```bash
cd backend && dotnet tool restore && dotnet build Company.sln
cd ../frontend && npm install
```

### 2.3 Every day: start everything

1. **Containers** (they keep their data between restarts):

   ```bash
   docker start company-oracle
   cd backend
   docker compose -f docker-compose.kafka.yml up -d
   docker compose -f docker-compose.redis.yml up -d
   docker compose -f docker-compose.observability.yml up -d   # optional: logs
   docker compose -f docker-compose.metrics.yml up -d         # optional: metrics
   ```

2. **Backend**, from `backend/`, each command in its own terminal. In Development each service applies its own database
   migrations on start; Identity and Authorization also seed the first administrator and roles.

   ```bash
   dotnet run --project Platform/Identity/src/Identity.Api --launch-profile http          # :5061  start first
   dotnet run --project Platform/Authorization/src/AuthZ.Api                              # :5063
   dotnet run --project Services/Inventory/src/Inventory.Api --launch-profile http        # :5071
   dotnet run --project Services/Inventory/src/Inventory.Worker --launch-profile http     # :5072  Inventory jobs
   dotnet run --project Services/Sales/src/Sales.Api --launch-profile http                # :5087
   dotnet run --project Services/Sales/src/Sales.Worker --launch-profile http             # :5088  Sales jobs
   dotnet run --project Platform/Audit/src/Audit.Api                                      # :5097
   dotnet run --project Platform/Workflow/src/Workflow.Api                                # :5067
   dotnet run --project Platform/Notification/src/Notification.Api --launch-profile http  # :5065  realtime
   dotnet run --project BFF/Web.Bff --launch-profile http                                 # :5016  gateway
   ```

   You only need the services you work on, plus Identity, Authorization and Web.Bff to sign in. Without Notification
   the app works, but screens do not refresh by themselves. Without Audit, changes are queued in each service's outbox
   until it runs. Without `Sales.Worker` or `Inventory.Worker` nothing breaks; their recurring jobs (old outbox/inbox
   rows at 02:00 / 02:15 UTC, job history at 02:30 UTC) just wait for them. In Development each applies its service's
   migrations and its Hangfire tables (`HF_*`) on start; `/health`, `/health/ready` and `/metrics` work as on the APIs.
   To try a recurring job now, override its cron on the command line (a dotted id cannot be an environment variable):

   ```bash
   dotnet run --project Services/Sales/src/Sales.Worker --launch-profile http -- "--Jobs:Definitions:sales.messaging.purge:Cron=* * * * *"
   ```

   Through the gateway the workers are at `http://localhost:5016/api/jobs/sales/...` and `.../api/jobs/inventory/...`
   (Swagger: http://localhost:5016/swagger → "Sales jobs" / "Inventory jobs"), and `GET /api/jobs/overview` lists
   every job service the signed-in user may see, each `ok`, `unavailable` (worker stopped or slower than 3 s) or
   `forbidden`. A user needs `Sales.Jobs.View` / `Inventory.Jobs.View` (read) or `Sales.Jobs.Manage` /
   `Inventory.Jobs.Manage` (run, pause, retry, cancel); neither Platform Administrator nor the local demo role has
   them, so give them through a role in the Authorization screens. They reach the catalog once Sales.Api /
   Inventory.Api has started. With one
   of them, **Administration → Background jobs** (`/jobs`) appears in the app: the overview card per service, the
   definitions (run now, run at, pause, resume) and runs of a service, and each run's details (retry, cancel). Only
   the buttons the API allows are shown; View alone shows none.

   In Development every worker also has **Diagnostics: fail on purpose** (`sales.diagnostics.fail`,
   `inventory.diagnostics.fail`, on demand): it fails its first `FailTimes` attempts (default 3) with `Message`, then
   succeeds; `DurationSeconds` makes it run longer. Use it to see a failed run, its error id and trace id, automatic
   retries and Retry. It exists only in Development, or in another non-Production environment with
   `Jobs:Diagnostics:Enabled=true`; Production never has it (a worker set to enable it there does not start).

3. **Frontend:**

   ```bash
   cd frontend
   npm run dev        # http://localhost:5173
   ```

   Vite proxies `/api`, `/bff`, `/identity` and `/hubs` (WebSocket) to Web.Bff, so everything shares one origin.

### 2.4 First sign-in

- Open http://localhost:5173 and sign in as **`admin`**. On a fresh `IDENTITY` schema the first password is
  `ChangeMe-Admin1` (from `Identity:Seed` in `appsettings.Development.json`) and you must change it at the first
  sign-in. If someone already changed it on your database, ask them or recreate the `IDENTITY` user.
- `admin` has the Platform Administrator role plus, in Development, "Sales and Inventory (local demo)". That role also
  lists the Workflow permissions. A seed role is created once: on an `AUTHZ` schema older than the Workflow service,
  add them to the role by hand (Roles screen, after `Workflow.Api` has run once and sent its manifest).
- First time only (or after `docker compose -f docker-compose.kafka.yml down`): copy the warehouses to Sales with
  `POST http://localhost:5016/api/inventory/warehouses/republish` (Swagger: http://localhost:5016/swagger → Inventory).

### 2.5 Check that it works

| Check | How |
|---|---|
| Services up | `http://localhost:<port>/health` → 200 for each service |
| Ready (permissions loaded from Kafka) | `http://localhost:<port>/health/ready` → 200 |
| Caching | list warehouses twice; RedisInsight (http://localhost:5540) shows `dev:cache:inventory:*` keys |
| Realtime | open http://localhost:5173/inventory/warehouses in two tabs; add a warehouse in one: it appears in the other without a refresh |
| Kafka | Kafka UI http://localhost:8080 → topics and consumer groups |
| Logs (if started) | Kibana http://localhost:5601 → data view **Company logs** |
| Metrics (if started) | Prometheus http://localhost:9090 → Status → Targets: every running service **up**; Grafana http://localhost:3000 → Dashboards → Company → **Company services** |

### 2.6 Common problems

| Symptom | Cause | Fix |
|---|---|---|
| Sign-in or refresh answers **503**, the app shows "try again" | Redis is not running (Web.Bff keeps its key ring and refresh coordination there) | `docker compose -f docker-compose.redis.yml up -d` |
| Signed out after pulling this branch | Cookies are now protected with keys stored in Redis; old cookies cannot be read | Sign in again (once) |
| **403** right after a service starts | Its permission cache is still loading from Kafka | Wait for `/health/ready` = 200 |
| Screens do not update by themselves | Notification not running, or the `notification.*` topics are missing | Start `Notification.Api`; run `docker compose -f docker-compose.kafka.yml up kafka-init` once |
| A warehouse is missing in the customer form's drop-down | Sales missed the event (e.g. Kafka was reset) | `POST /api/inventory/warehouses/republish` |
| `dotnet build` fails: file in use | A `dotnet run` of that project is still running | Stop it, then build |
| Port already in use | Another copy of the service (or another tool) is running | Stop it, or change the port in `Properties/launchSettings.json` |

### 2.7 Stop

Ctrl+C in each terminal, then from `backend/`:

```bash
docker compose -f docker-compose.kafka.yml stop
docker compose -f docker-compose.redis.yml stop
docker compose -f docker-compose.observability.yml stop
docker compose -f docker-compose.metrics.yml stop
docker stop company-oracle
```

`down` instead of `stop` removes the containers. For Kafka that also deletes the topics' messages. For Redis, `down -v`
also deletes the key ring, so everyone has to sign in again.

### 2.8 Several pods on one machine (optional)

`backend/docker-compose.multipod.yml` runs 2–3 copies of each service behind an nginx that behaves like the Kubernetes
ingress (http://localhost:5180). Use it to test anything that depends on several pods. Steps and checks:
[backend/README.md](backend/README.md#many-pods-locally-docker-composemultipodyml-phase-c6). Stop your `dotnet run`
processes first, because they share the Kafka consumer groups and Oracle schemas. Remove it afterwards with
`docker compose -f docker-compose.multipod.yml down -v --rmi all`.

---

## 3. Staging / test environment

The goal of staging is the production shape on a smaller scale: Kubernetes, the same images, the same kind of
configuration and secrets, and real TLS.

### 3.1 Infrastructure you need

| Component | Staging minimum | Notes |
|---|---|---|
| Kubernetes namespace | 1 namespace, an ingress controller (e.g. NGINX Ingress) with WebSocket support | One Helm chart for every service: `backend/deploy/helm/platform-service`, with each service's values in `<service>/deploy/helm/values.yaml` |
| Container registry | One registry the cluster can pull from | Images built from each `deploy/Dockerfile` |
| Oracle | One database with one user/schema per service: `SALES`, `INVENTORY`, `IDENTITY`, `AUTHZ`, `AUDITLOG`, `WORKFLOW` | Own passwords, never the dev ones |
| Kafka | 1 broker is acceptable for staging, 3 if you want to test failover | Topics must be created up front (auto-create is off), see 3.4 |
| Redis-compatible server (Valkey or Redis) | One instance with a **password**, `maxmemory-policy noeviction`, `appendonly yes` | One instance can serve both roles in staging |
| TLS certificate | For the public host name (e.g. `staging.company.example`) | All browser traffic over HTTPS |
| Secrets store | Kubernetes Secrets at least | For the passwords and certificates in 3.5 |
| Elasticsearch + Kibana (recommended) | Logs shipped from stdout by Filebeat | [backend/README.md](backend/README.md#production-ecs-json-on-stdout-shipped-by-filebeat-logging-plan-9) |
| Prometheus Operator + Grafana (recommended) | e.g. kube-prometheus-stack | The chart creates a ServiceMonitor per service; `kubectl apply -k backend/deploy/observability` adds the alert rules and the dashboard ([docs/METRICS.md](docs/METRICS.md)) |

### 3.2 Build what you deploy

```bash
# backend images, from backend/ (each Dockerfile builds one service)
docker build -f Services/Sales/deploy/Dockerfile          -t <registry>/sales-api:<version> .
docker build -f Services/Sales/deploy/Dockerfile.worker   -t <registry>/sales-worker:<version> .
docker build -f Services/Inventory/deploy/Dockerfile      -t <registry>/inventory-api:<version> .
docker build -f Services/Inventory/deploy/Dockerfile.worker -t <registry>/inventory-worker:<version> .
docker build -f Platform/Identity/deploy/Dockerfile       -t <registry>/identity-api:<version> .
docker build -f Platform/Authorization/deploy/Dockerfile  -t <registry>/authz-api:<version> .
docker build -f Platform/Audit/deploy/Dockerfile          -t <registry>/audit-api:<version> .
docker build -f Platform/Notification/deploy/Dockerfile   -t <registry>/notification-api:<version> .
docker build -f Platform/Workflow/deploy/Dockerfile       -t <registry>/workflow-api:<version> .
docker build -f BFF/deploy/Dockerfile                     -t <registry>/web-bff:<version> .

# frontend static files
cd frontend && npm ci && npm run build      # output: frontend/dist
```

The build context is always `backend/` (`.dockerignore` keeps `bin/` and `obj/` out). CI (`.github/workflows/ci.yml`) builds every image on each push and pull request but does not push them to a registry yet. The frontend `dist` needs a static host, for example an nginx container or the ingress's default backend, behind
the same host name as the API.

### 3.3 Database migrations (not automatic outside Development)

Outside Development the services **do not migrate their schema on start**. The Helm chart runs the service's image with
`--migrate` as a pre-install / pre-upgrade Job (`migrations.enabled`): it applies the migrations and, for Identity and
Authorization, seeds the first administrator and roles, once per release. Without the chart, run migrations as a
release step before the new pods start, once per service, for example:

```bash
# from backend/, one per service (Sales shown); produces a self-contained executable
dotnet ef migrations bundle --project Services/Sales/src/Sales.Infrastructure \
  --startup-project Services/Sales/src/Sales.Api -o efbundle-sales --self-contained
./efbundle-sales --connection "<SALES connection string>"
```

Do the same for Inventory, Identity, Authorization and Audit. Notification has no database.

**Sales.Worker** and **Inventory.Worker** (background jobs) share their service's migrations with its API and add the
Hangfire tables (`HF_*`). The image's `--migrate` applies both, in that order, and the worker's chart release
(`values.worker.yaml`) runs it as the same kind of hook. Deploy `sales-api` first and `sales-worker` after it (and
`inventory-api` before `inventory-worker`), never both releases of one service at once. Without the chart, run
`dotnet Sales.Worker.dll --migrate` (or `Inventory.Worker.dll`) with the service's connection string after the EF
bundle; the `HF_*` tables are not in
the bundle. Alternatively, produce an
idempotent SQL script with `dotnet ef migrations script --idempotent` and let a DBA apply it.
Do the same for Inventory, Identity, Authorization, Audit and Workflow. Notification has no database. Alternatively,
produce an idempotent SQL script with `dotnet ef migrations script --idempotent` and let a DBA apply it.

### 3.4 Kafka topics

With Strimzi, `kubectl apply -f backend/deploy/kafka/` creates every topic, its `.dlq` twin and one Kafka user per
service with its ACLs (replication factor 3, `min.insync.replicas` 2; see
[backend/deploy/kafka/README.md](backend/deploy/kafka/README.md)). Without Strimzi, create the same topics by hand
before the first deploy:

| Topic | Partitions | Config |
|---|---|---|
| `inventory.warehouses.v1` | 6 | — |
| `identity.users.v1` | 12 | — |
| `identity.security-events.v1` | 12 | — |
| `audit.entries.v1` | 12 | — |
| `authz.permission-manifests.v1` | 3 | `cleanup.policy=compact` |
| `authz.effective-permissions.v1` | 12 | `cleanup.policy=compact` |
| `notification.realtime.v1` | 6 | `retention.ms=3600000` |
| `notification.realtime-topics.v1` | 3 | `cleanup.policy=compact` |
| `workflow.cases.v1` | 12 | — |
| `workflow.tasks.v1` | 12 | — |
| `workflow.jobs.v1` | 12 | — |
| `workflow.definitions.v1` | 3 | — |
| `workflow.commands.v1` | 12 | `retention.ms=604800000` |
| every `<topic>.dlq` | 1 | — |

The partition count limits how many pods of one consumer group do work, and raising it later breaks per-key ordering:
a topic that needs more partitions gets a new versioned topic ([docs/EVENT-COMPATIBILITY.md](docs/EVENT-COMPATIBILITY.md)).

### 3.5 Configuration and secrets

Set `ASPNETCORE_ENVIRONMENT=Staging` (anything but `Development`). Settings go in as environment variables
(`Section__Key`, e.g. `Redis__Cache__ConnectionString`) or a mounted `appsettings.Staging.json`. **Secrets come from the
secrets store, never from the image.**

**The service refuses to start without these:**

| Setting | Services | Value |
|---|---|---|
| `ConnectionStrings:<Name>Db` | Sales (`SalesDb`), Inventory (`InventoryDb`), Identity (`IdentityDb`), AuthZ (`AuthZDb`), Audit (`AuditDb`), Workflow (`WorkflowDb`) | Oracle connection string for the service's own user |
| `Kafka:BootstrapServers` | all | broker list |
| `Authentication:Authority` | all except Identity | Identity's public issuer URL (HTTPS) |
| `Redis:Environment` | Sales, Inventory, Audit, Identity, Web.Bff, Notification | key prefix, e.g. `stg` (never the same as another environment on the same Redis) |
| `Redis:Cache:ConnectionString`, `Redis:Coordination:ConnectionString` | same | `host:6379,password=...,ssl=true` (password is required outside Development) |
| `DataProtection:CertificatePath`, `DataProtection:CertificatePassword` | Web.Bff, Identity | a PFX (RSA) mounted from a secret; encrypts the cookie key ring at rest |
| `Identity:Keys:SigningCertificatePath` / `...Password`, `Identity:Keys:EncryptionCertificatePath` / `...Password` | Identity | PFX files for token signing and encryption |

**Needed for sign-in to work:**

| Setting | Services | Value |
|---|---|---|
| `Identity:Issuer` | Identity | the HTTPS URL Identity is reached at; every other service uses the same value as `Authentication:Authority` and must be able to reach it |
| `Identity:LoginPageUrl` | Identity | `https://<host>/login` |
| `Identity:WebBffClient:ClientSecret` and `BffAuth:ClientSecret` | Identity and Web.Bff | **the same** generated secret |
| `Identity:WebBffClient:RedirectUris` / `PostLogoutRedirectUris` and `BffAuth:RedirectUris` | Identity and Web.Bff | `https://<host>/auth/callback` / `https://<host>/` |
| `Identity:Seed:Password` (+ `UserName`, `Email`) | Identity | first administrator, **first deploy only**. Remove it afterwards; the user must change it at first sign-in |
| `AuthZ:Seed:AdministratorUserName` | AuthZ | the same user name (gets the Platform Administrator role) |
| `ForwardedHeaders:KnownNetworks` | Web.Bff, Identity (and every service behind the ingress) | the pod network CIDR, so client IPs and HTTPS are taken from the ingress |
| `ReverseProxy:Clusters:<name>:Destinations:primary:Address` | Web.Bff | in-cluster service URLs (defaults are `http://<service>-api:8080/`) |

**Recommended:** `Observability:*` (Elasticsearch shipping or stdout + Filebeat), `Audit:Retention:Days`,
`RateLimiting:*`.

### 3.6 Ingress (one host name for everything)

| Path | Goes to | Notes |
|---|---|---|
| `/hubs/` | Notification | WebSocket upgrade, read timeout ≥ 60 s, **straight to Notification** (not through Web.Bff) |
| `/api/`, `/bff/`, `/identity/` | Web.Bff | |
| everything else | frontend static files | SPA fallback to `index.html` |

- HTTPS only. Do **not** log query strings: the realtime access token travels in one (`?access_token=`), and the nginx
  error log counts too.
- No sticky sessions needed: the browser uses WebSockets only.

### 3.7 How many pods in staging

**At least 2 pods of every service** (the chart's default; `DeployRulesTests` keeps it that way), with the
PodDisruptionBudget on:

| Service | Why several pods are safe |
|---|---|
| Web.Bff, Notification | Their state is in Redis, and this is tested (phase C6) |
| Identity | Key ring and refresh locks in Redis; the seeder runs once per release in the migration Job |
| Inventory, Sales, AuthZ, Audit | One pod at a time publishes the outbox (`OUTBOX_LOCK`); the audit retention job and AuthZ's snapshot reconciler run on one pod (`JOB_LOCK`) |
| Sales.Worker, Inventory.Worker | Hangfire hands each job to one server; every recurring occurrence runs once, and a job that must not overlap also takes its `JOB_LOCK` row. Checked with 2 replicas each in phase J8: a killed pod's run resumes on the other (at least once, so jobs are idempotent), a rolling restart requeues running jobs and loses none, an Oracle outage only pauses them |
| Inventory, Sales, AuthZ, Audit, Workflow | One pod at a time publishes the outbox (`OUTBOX_LOCK`); the audit retention job and AuthZ's snapshot reconciler run on one pod (`JOB_LOCK`) |

### 3.8 Smoke test after each deploy

1. Every pod `/health` = 200 and `/health/ready` = 200.
2. Sign in as the administrator, change the first password, open Customers and Warehouses.
3. Add a warehouse: it appears in a second browser window without a refresh, and in the customer form's drop-down.
4. Audit → the change is listed with your user.
5. Kibana shows request lines from `web-bff` and the service with the same trace id.
6. Grafana's **Company services** dashboard shows every service; no alert is firing.

---

## 4. Production

Production needs everything in staging, **plus** the items below.

### 4.1 Infrastructure

| Component | Production requirement |
|---|---|
| Kubernetes | Several nodes across failure domains; pod anti-affinity for every service with more than one pod |
| Kafka | ≥ 3 brokers, replication factor 3, `min.insync.replicas=2`, TLS + authentication, retention set per topic |
| Redis-compatible server | High availability: **Sentinel** (1 primary, 2 replicas, 3 sentinels). Separate **Cache** (`allkeys-lru`, no persistence) and **Coordination** (`noeviction`, AOF) instances. TLS, password / ACL users per role, `maxclients` with headroom |
| Oracle | HA and backups agreed with the DBA; a **connection budget**: pods × pool size per service must stay under the database's session limit |
| Logs | Filebeat (or Elastic Agent) shipping stdout ECS JSON, 30 days retention |
| Metrics | Prometheus (Operator) scraping the ServiceMonitors, Alertmanager routing the alerts to the on-call channel, Grafana |
| Secrets | A real secrets store (Vault, cloud KMS, sealed secrets); per-service credentials |

### 4.2 Kubernetes settings each deployment needs

- **Probes:** readiness = `/health/ready`, liveness = `/health`, plus a startup probe for slow
  starts (the permission cache warm-up).
- **Shutdown:** a `preStop` delay of a few seconds and `terminationGracePeriodSeconds` ≥ 30, so a pod leaves the Service
  before it stops and realtime clients reconnect calmly.
- **Rollout:** `maxSurge: 1`, `maxUnavailable: 0` (new pods first).
- **Resources:** requests and limits for every container.
- **Security:** run as the non-root `app` user (`USER $APP_UID` in the Dockerfiles), read-only root filesystem where
  possible.
- **Autoscaling:** on the right signal. For Notification that is connections per pod, not CPU; the metrics are in
  Prometheus now, but an autoscaler on them (Prometheus Adapter or KEDA) is not set up.

### 4.3 Security and operations

- `Identity:RequireHttps`, `Authentication:RequireHttpsMetadata` and `BffAuth:SecureCookies` stay `true`.
- **Certificate rotation:**
  - Identity signing and encryption certificates: rotate with an overlap, so tokens issued before the rotation stay valid.
  - Data Protection certificate: put the old one in `DataProtection:PreviousCertificates` for 90 days after rotating.
- Never lose the Coordination Redis data. If the key ring is lost, everybody signs in again.
- Back up Oracle, Kafka offsets and key material to the same point in time.

### 4.4 Must be fixed before go-live

The code items of the readiness reviews are done ([docs/ROUND2-FIXES.md](docs/ROUND2-FIXES.md),
[docs/ROUND3-FIXES.md](docs/ROUND3-FIXES.md)): one outbox publisher and one job runner at a time, migrations and
seeders as a release Job, readiness that checks Oracle, Kafka TLS / SASL, dead-letter topics, the Helm chart, CI,
metrics with alerts and a dashboard, idempotent creates. Still to do before go-live:

| Item | Why |
|---|---|
| Install on a real cluster: fresh Strimzi install, 3 replicas of every service, pods killed under traffic | These were checked by tests and locally, never in a cluster |
| Load and failover tests | Capacity and the behaviour when a node, broker or Redis fails are unknown |
| The production infrastructure of §4.1 | Single copies of Oracle, Kafka, Redis or the ingress stop the whole system |
| Pushing images from CI to a registry, a deploy pipeline | Deploys are manual today |

Decisions still open: Valkey or Redis in production, the Data Protection key ring store, guaranteed (inbox)
notifications, devices: [docs/CACHING-REALTIME-PLAN.md §12](docs/CACHING-REALTIME-PLAN.md#12-still-open).

---

## 5. Checklists

**Developer machine**

- [ ] Docker, .NET 10.0.404+, Node 22+
- [ ] Oracle container + 6 users
- [ ] Kafka and Redis compose up
- [ ] `dotnet build`, `npm install`
- [ ] Identity, AuthZ, the services you need, Notification, Web.Bff, `npm run dev`
- [ ] Sign in as `admin`, change the first password, republish warehouses once

**Staging**

- [ ] Namespace, ingress with WebSockets, TLS, registry, secrets
- [ ] Oracle users, Kafka topics (3.4), Redis with password + `noeviction` + AOF
- [ ] Images and frontend built and pushed
- [ ] Migrations applied (3.3)
- [ ] Configuration and secrets of 3.5 (certificates: Identity signing + encryption, Data Protection)
- [ ] Ingress routes of 3.6, no query strings in logs
- [ ] 2+ pods of every service (chart default), PodDisruptionBudget on
- [ ] Prometheus scraping the ServiceMonitors, alert rules and dashboard applied (`backend/deploy/observability`)
- [ ] Smoke test (3.8); remove `Identity:Seed:Password` after the first deploy

**Production**: everything in staging, and:

- [ ] HA Kafka (3 brokers, RF 3, TLS), Redis Sentinel with split roles, Oracle HA + connection budget
- [ ] Probes, preStop, rollout strategy, resources, non-root, anti-affinity
- [ ] Certificate rotation procedure, backups
- [ ] Every item of 4.4 done
