# How to run Company

How to run the platform on a developer machine, what a staging or test environment needs, and what production needs
on top of that.

| | |
|---|---|
| Updated | 2026-12-09 (after the caching + realtime work, branch `feature/caching-realtime`) |
| Details | [README.md](README.md) (features, design), [backend/README.md](backend/README.md) (per-service notes, runbooks), [frontend/README.md](frontend/README.md) |
| Known gaps | [docs/reviews/readiness/PLATFORM-CHALLENGES.md](docs/reviews/readiness/PLATFORM-CHALLENGES.md), [docs/plans/CACHING-REALTIME-PLAN.md §12](docs/plans/CACHING-REALTIME-PLAN.md#12-still-open) |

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
| `Workflow.Api` | Workflow engine: cases, tasks, timers, jobs (`docs/plans/WORKFLOW-PLAN.md`) | 5067 | Oracle `WORKFLOW`, Kafka |
| `Sales.Api` | Customers (+ copy of warehouses); internal gRPC API on its own port | 5087, gRPC 5086 | Oracle `SALES`, Kafka, Redis |
| `Sales.Worker` | Sales background jobs (Hangfire): message purge, job history purge | 5088 | Oracle `SALES` (+ `HF_*` tables), Kafka, Redis |
| `Inventory.Api` | Warehouses | 5071 | Oracle `INVENTORY`, Kafka, Redis |
| `Inventory.Worker` | Inventory background jobs (Hangfire): message purge, job history purge | 5072 | Oracle `INVENTORY` (+ `HF_*` tables), Kafka, Redis |
| `Integration.Api` | Third-party connections (management API); capability gRPC on its own port | 5081, gRPC 5084 | Oracle `INTEGRATION`, Kafka, Redis |
| `Integration.Worker` / `Integration.Gateway` | Async requests to third parties, the inbound pump and Integration's background jobs (purges, phase I9) / partner webhooks (phase I5) and queries (phase I6) | 5082 / 5083 | Oracle `INTEGRATION` (+ `HF_*` tables for the worker), Kafka, Redis; the Gateway also Identity and Sales gRPC for queries |
| `MockPartner` | Fake third party for Integration (Development and CI only) | 5099 | — |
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
- Free ports: 1521, 5016, 5061, 5063, 5065, 5067, 5071, 5072, 5081-5084, 5086, 5087, 5088, 5097, 5099, 5173, 5540, 6379, 8080, 9092 (and 5601, 9200 for logs;
  3000, 9090 for metrics).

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
docker exec company-oracle createAppUser INTEGRATION IntegrationDev123 FREEPDB1

# Workflow's migrations change column types online (DBMS_REDEFINITION); without these grants Workflow.Api stops at start
# with PLS-00201 "identifier 'DBMS_REDEFINITION' must be declared" (Git Bash: prefix MSYS_NO_PATHCONV=1)
docker exec -i company-oracle sqlplus -s "/ as sysdba" <<'SQL'
alter session set container=FREEPDB1;
grant execute on sys.dbms_redefinition to WORKFLOW;
grant create materialized view, create trigger, create table to WORKFLOW;
exit
SQL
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
   dotnet run --project Platform/Integration/src/Integration.Api --launch-profile http    # :5081  third parties
   dotnet run --project Platform/Integration/src/Integration.Worker --launch-profile http # :5082  async requests (CRM), inbound pump
   dotnet run --project Platform/Integration/src/Integration.Gateway --launch-profile http # :5083 partner webhooks + queries
   dotnet run --project Tools/MockPartner --launch-profile http                           # :5099  fake vendor
   dotnet run --project Platform/Notification/src/Notification.Api --launch-profile http  # :5065  realtime
   dotnet run --project BFF/Web.Bff --launch-profile http                                 # :5016  gateway
   ```

   You only need the services you work on, plus Identity, Authorization and Web.Bff to sign in. Without Notification
   the app works, but screens do not refresh by themselves. A customer with a tax number needs Integration.Api and
   MockPartner (Sales verifies the number through Integration and waits); set
   `Sales:Customers:TaxNumberVerification=Off` to work on Sales without them (the number is then saved as not verified).
   A verified customer is also sent to the partner CRM through Integration.Worker (the CRM id appears once it has
   answered); without the worker the requests wait in Kafka, or set `Sales:Customers:CrmSync=Off`. A partner's
   "tax number revoked" webhook (try `POST http://localhost:5099/admin/send-webhook {"taxNumber":"<number>"}` on the
   mock partner) needs Integration.Gateway and Integration.Worker; the customer then shows `Revoked`. A partner's
   "customer status" query (try `GET http://localhost:5099/admin/query-customer?taxNumber=<number>` on the mock partner:
   it signs the query, sends it to the Gateway and shows `{exists, status}`) needs Integration.Gateway, Identity (the
   Gateway's service token, machine client `integration-gateway`) and Sales (its gRPC port 5086). Without Audit, changes are queued in each service's outbox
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
   `forbidden`. A user needs `Sales.Jobs.View` / `Inventory.Jobs.View` / `Integration.Jobs.View` (read) or
   `Sales.Jobs.Manage` / `Inventory.Jobs.Manage` / `Integration.Jobs.Manage` (run, pause, retry, cancel). `admin` has them
   through the Super Administrator role; other users need them through a role in the Authorization screens. They reach the catalog once Sales.Api /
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
- `admin` is the root user: it has the system roles **Super Administrator** (every permission of every service, so every
  screen) and Platform Administrator, plus, in Development, "Sales and Inventory (local demo)". Super Administrator follows
  the permission catalog by itself: a permission a service declares (its manifest, sent when it starts) is added at once
  and `admin` sees the new screen after a page reload. Authorization gives `admin` these roles back at every start if
  someone took them away. Users other than `admin` get only what their roles list.
- First time only (or after `docker compose -f docker-compose.kafka.yml down`): copy the warehouses to Sales with
  `POST http://localhost:5016/api/inventory/warehouses/republish` (Swagger: http://localhost:5016/swagger → Inventory).
- Integrations (management API, phase I7): through the gateway at `http://localhost:5016/api/integration/...` (e.g.
  `GET /api/integration/overview`), Swagger: http://localhost:5016/swagger → Integration. Needs Integration.Api (:5081);
  the user needs the `Integration.*` permissions (`admin` has them through Super Administrator; for anyone else create
  a role in Administration → Roles and assign it).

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

**Internal gRPC (Sales' `sales.internal.v1`, port 5086).** With [grpcurl](https://github.com/fullstorydev/grpcurl)
(or its image, `docker run --rm fullstorydev/grpcurl ...` with `host.docker.internal` instead of `localhost`).
Reflection and the health service answer in Development only, without a token:

```bash
grpcurl -plaintext localhost:5086 list                                        # grpc.health.v1.Health, grpc.reflection..., sales.internal.v1.SalesInternal
grpcurl -plaintext localhost:5086 describe sales.internal.v1.SalesInternal
grpcurl -plaintext localhost:5086 grpc.health.v1.Health/Check                 # SERVING
grpcurl -plaintext -d '{"note":"hi"}' localhost:5086 sales.internal.v1.SalesInternal/Ping   # Unauthenticated: no token
```

`Ping` needs a **service token** (a user's token is refused). Get one for a development machine client
(Identity's appsettings.Development.json, `Identity:MachineClients`) and pass it as metadata:

```bash
TOKEN=$(curl -s -d grant_type=client_credentials -d client_id=grpc-probe -d client_secret=grpc-probe-dev-secret \
  -d scope=sales.internal http://localhost:5061/connect/token | sed -E 's/.*"access_token":"([^"]+)".*/\1/')
grpcurl -plaintext -H "authorization: Bearer $TOKEN" -d '{"note":"hi"}' localhost:5086 sales.internal.v1.SalesInternal/Ping
# { "pod": "<your machine>", "caller": "grpc-probe", "servedAt": "...", "note": "hi" }
```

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
ingress (http://localhost:5180). Use it to test anything that depends on several pods (`sh multipod/integration-checks.sh` runs the Integration service's many-pod checks of phase I9; `sh multipod/grpc-lb-check.sh` checks that gRPC calls spread
over every Sales pod). Steps and checks:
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
| Oracle | One database with one user/schema per service: `SALES`, `INVENTORY`, `IDENTITY`, `AUTHZ`, `AUDITLOG`, `WORKFLOW`, `INTEGRATION` | Own passwords, never the dev ones |
| Kafka | 1 broker is acceptable for staging, 3 if you want to test failover | Topics must be created up front (auto-create is off), see 3.4 |
| Redis-compatible server (Valkey or Redis) | One instance with a **password**, `maxmemory-policy noeviction`, `appendonly yes` | One instance can serve both roles in staging |
| TLS certificate | For the public host name (e.g. `staging.company.example`) | All browser traffic over HTTPS |
| Secrets store | Kubernetes Secrets at least | For the passwords and certificates in 3.5 |
| Elasticsearch + Kibana (recommended) | Logs shipped from stdout by Filebeat | [backend/README.md](backend/README.md#production-ecs-json-on-stdout-shipped-by-filebeat-logging-plan-9) |
| Prometheus Operator + Grafana (recommended) | e.g. kube-prometheus-stack | The chart creates a ServiceMonitor per service; `kubectl apply -k backend/deploy/observability` adds the alert rules and the dashboard ([docs/reference/METRICS.md](docs/reference/METRICS.md)) |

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
docker build -f Platform/Integration/deploy/Dockerfile          -t <registry>/integration-api:<version> .
docker build -f Platform/Integration/deploy/Dockerfile.worker   -t <registry>/integration-worker:<version> .
docker build -f Platform/Integration/deploy/Dockerfile.gateway  -t <registry>/integration-gateway:<version> .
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

Do the same for Inventory, Identity, Authorization, Audit, Workflow and Integration (`Integration.Api` migrates the `INTEGRATION` schema). For the Workflow online upgrade, provision the Oracle grants described in the [Workflow deployment guide](backend/Platform/Workflow/README.md). Notification has no database.

**Sales.Worker**, **Inventory.Worker** and **Integration.Worker** (background jobs) share their service's migrations
with its API and add the Hangfire tables (`HF_*`). The image's `--migrate` applies both, in that order, and the worker's chart release
(`values.worker.yaml`) runs it as the same kind of hook. Deploy `sales-api` first and `sales-worker` after it (and
`inventory-api` before `inventory-worker`), never both releases of one service at once. Without the chart, run
`dotnet Sales.Worker.dll --migrate` (or `Inventory.Worker.dll`, `Integration.Worker.dll`) with the service's connection string after the EF
bundle; the `HF_*` tables are not in
the bundle. Alternatively, produce an
idempotent SQL script with `dotnet ef migrations script --idempotent` and let a DBA apply it.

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
| `integration.requests.v1` | 12 | — |
| every `<topic>.dlq` | 1 | — |

The partition count limits how many pods of one consumer group do work, and raising it later breaks per-key ordering:
a topic that needs more partitions gets a new versioned topic ([docs/reference/EVENT-COMPATIBILITY.md](docs/reference/EVENT-COMPATIBILITY.md)).

### 3.5 Configuration and secrets

Set `ASPNETCORE_ENVIRONMENT=Staging` (anything but `Development`). Settings go in as environment variables
(`Section__Key`, e.g. `Redis__Cache__ConnectionString`) or a mounted `appsettings.Staging.json`. **Secrets come from the
secrets store, never from the image.**

**The service refuses to start without these:**

| Setting | Services | Value |
|---|---|---|
| `ConnectionStrings:<Name>Db` | Sales (`SalesDb`), Inventory (`InventoryDb`), Identity (`IdentityDb`), AuthZ (`AuthZDb`), Audit (`AuditDb`), Workflow (`WorkflowDb`), Integration (`IntegrationDb`) | Oracle connection string for the service's own user |
| `Kafka:BootstrapServers` | all | broker list |
| `Authentication:Authority` | all except Identity | Identity's public issuer URL (HTTPS) |
| `Redis:Environment` | Sales, Inventory, Audit, Identity, Web.Bff, Notification, Integration | key prefix, e.g. `stg` (never the same as another environment on the same Redis) |
| `Redis:Cache:ConnectionString`, `Redis:Coordination:ConnectionString` | same | `host:6379,password=...,ssl=true` (password is required outside Development) |
| `DataProtection:CertificatePath`, `DataProtection:CertificatePassword` | Web.Bff, Identity | a PFX (RSA) mounted from a secret; encrypts the cookie key ring at rest |
| `Identity:Keys:SigningCertificatePath` / `...Password`, `Identity:Keys:EncryptionCertificatePath` / `...Password` | Identity | PFX files for token signing and encryption |
| `Integration:Secrets:Keys:<n>:Id` / `Key` / `Active` | Integration (Api, Worker, Gateway) | master keys for connection secrets: base64 of 32 random bytes, exactly one active; keep a retired key until `POST /integration/secrets/re-encrypt` has run (the app refuses to start while a stored secret names an unknown key) |

**Needed for sign-in to work:**

| Setting | Services | Value |
|---|---|---|
| `Identity:Issuer` | Identity | the HTTPS URL Identity is reached at; every other service uses the same value as `Authentication:Authority` and must be able to reach it |
| `Identity:LoginPageUrl` | Identity | `https://<host>/login` |
| `Identity:WebBffClient:ClientSecret` and `BffAuth:ClientSecret` | Identity and Web.Bff | **the same** generated secret |
| `Identity:WebBffClient:RedirectUris` / `PostLogoutRedirectUris` and `BffAuth:RedirectUris` | Identity and Web.Bff | `https://<host>/auth/callback` / `https://<host>/` |
| `Identity:Seed:Password` (+ `UserName`, `Email`) | Identity | first administrator, **first deploy only**. Remove it afterwards; the user must change it at first sign-in |
| `AuthZ:Seed:AdministratorUserName` | AuthZ | the same user name: the root user, who gets the Super Administrator (every permission) and Platform Administrator roles, again at every start if taken away |
| `ForwardedHeaders:KnownNetworks` | Web.Bff, Identity (and every service behind the ingress) | the pod network CIDR, so client IPs and HTTPS are taken from the ingress |
| `ReverseProxy:Clusters:<name>:Destinations:primary:Address` | Web.Bff | in-cluster service URLs (defaults are `http://<service>-api:8080/`) |

**Needed for internal gRPC calls (service tokens, [docs/plans/INTEGRATION-PLAN.md](docs/plans/INTEGRATION-PLAN.md) §5):**

| Setting | Services | Value |
|---|---|---|
| `Identity:MachineClients:<n>:ClientId` / `Secrets:0` (`Secrets:1` while rotating) / `Scopes:<n>` | Identity | one machine client per calling deployable (`sales-api`, `integration-gateway`, …); seeded by the migration Job; a client removed from the list is deleted |
| `ServiceClient:ClientId`, `ServiceClient:ClientSecret` | every calling deployable | **the same** client id and secret as in Identity's list (a generated secret per client) |
| `Grpc:Clients:<target>:Address` | every caller | `dns:///<release>-grpc.<namespace>.svc.cluster.local:8081` (the headless Service); any other address stops the start |
| `Authentication:ServiceAudience` | every gRPC server (Sales, Integration) | its short name (`sales`, `integration`, set in appsettings.json); the Helm chart's `grpc.enabled: true` sets `Grpc:Port` |
| `Integration:Callers:<client_id>:Capabilities:<n>` | Integration.Api and Integration.Worker | which capabilities each machine client may call (`sales-api` → `party-verification`, `crm`); any other caller gets `PERMISSION_DENIED` (sync) or a `Failed` request (async) |
| `Integration:Async:Lease` / `PollInterval` / `BatchSize` / `Parallelism` / `PausedRecheck` | Integration.Worker | optional (defaults 2 min / 1 s / 20 / 8 / 5 s); keep the lease longer than every async operation's timeout |
| `Integration:Inbound:PollInterval` / `BatchSize` / `MapTimeout` / `TopicFormat` | Integration.Worker | optional (defaults 1 s / 20 / 30 s / `integration.inbound.{0}.v1`): the inbound pump |
| `Integration:Gateway:MaxBodyBytes` / `TimestampTolerance` | Integration.Gateway | optional (defaults 262144 / 5 min): webhook body cap and signature time window |
| `ForwardedHeaders:KnownNetworks:<n>` | Integration.Gateway (and Web.Bff) | the ingress controller's pod network; required outside Development (partners' IP allow-lists use the forwarded address) |
| `Sales:Customers:CrmSync` | Sales | `Enabled` (default: verified customers go to the CRM through Integration) or `Off` |
| `Sales:Customers:TaxNumberVerification` | Sales | `Required` (default: a new or changed tax number is verified through Integration and the save waits) or `Off` (environments without Integration) |

To rotate a machine client's secret: add the new one as `Secrets:1` in Identity (migration Job), give it to the caller,
then remove the old one.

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
| Sales.Worker, Inventory.Worker | Hangfire hands each job to one server; every recurring occurrence runs once, and a job that must not overlap also takes its `JOB_LOCK` row. Checked with 2 replicas each in phase J8: a killed pod's run resumes on the other (at least once, so jobs are idempotent), a rolling restart requeues running jobs and loses none, an Oracle outage only pauses them |
| Inventory, Sales, AuthZ, Audit, Workflow | One pod at a time publishes the outbox (`OUTBOX_LOCK`); the audit retention job and AuthZ's snapshot reconciler run on one pod (`JOB_LOCK`) |

### 3.8 Smoke test after each deploy

1. Every pod `/health` = 200 and `/health/ready` = 200.
2. Sign in as the administrator, change the first password, open Customers and Warehouses.
3. Add a warehouse: it appears in a second browser window without a refresh, and in the customer form's drop-down.
4. Audit → the change is listed with your user.
5. Kibana shows request lines from `web-bff` and the service with the same trace id.
6. Grafana's **Company services** dashboard shows every service; no alert is firing.

### 3.9 Integration screens in a browser (once, before the first production release)

The Integration service (phases I3–I8) was tested through its APIs and with the live suite against real Oracle, Kafka
and Redis (46/46). Its screens were **never** walked through in a browser, because no one could sign in during the
build. Do it once, before the first production release, then after big changes to `frontend/src/modules/integrations`.

**Who.** `admin` (Super Administrator) can do every step. To check that the screens also respect permissions, create a
role with:

- `Integration.Connections.View` and `Integration.Connections.Manage`;
- `Integration.Secrets.Manage`;
- `Integration.Payloads.View`;
- `Integration.Messages.Replay`;
- `Integration.Jobs.View` and `Integration.Jobs.Manage`.

Give it to a test user.

**Where.**

- On a developer machine (§2) with **MockPartner** (:5099), Integration.Api, Integration.Worker,
  Integration.Gateway, Sales and Sales.Worker running: every step below.
- On staging, MockPartner does not exist (Development and CI only). There, do steps 1–3 and 7 against the partner's
  sandbox connection.

| # | Do | Expect |
|---|---|---|
| 1 | Administration → **Integrations**: the overview | Every connection with its state and recent outcomes; nothing in an error state you cannot explain |
| 2 | Open a connection, change a setting (e.g. the timeout), save; set a secret | The setting is saved; the secret is accepted and **never shown again** (write-only). A user without `Integration.Secrets.Manage` cannot set it |
| 3 | **Disable** the connection, then create a Sales customer with a tax number; **enable** it and try again | While disabled, the tax number cannot be verified (outcome `Disabled`), and the change is seen by every Integration pod within about a second. Enabled, the customer is saved as verified |
| 4 | The connection's **Calls** | The `Verify` call with outcome `Success`, its duration and call id; the payload only with `Integration.Payloads.View`, with secrets masked |
| 5 | **Async requests** after saving the verified customer | The CRM upsert goes `Pending` → `Succeeded`; the customer shows its CRM id |
| 6 | Mock partner: `POST http://localhost:5099/admin/send-webhook {"taxNumber":"<number>"}`; then **Inbound messages** | The message is `Processed`; the customer shows `Revoked`. Stop Integration.Worker, send another, start it: the message waits as `Received`, then is processed. A message that ended `Failed` can be **Replayed** (`Integration.Messages.Replay`) and is then processed |
| 7 | Administration → **Background jobs** → Integration | `integration.calls.purge`, `integration.history.purge`, `integration.messaging.purge` and the job-history purge are listed; run one by hand: it succeeds and shows progress |

Write down anything that does not match, and fix it before the release.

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

The code items of the readiness reviews are done ([docs/reviews/readiness/ROUND2-FIXES.md](docs/reviews/readiness/ROUND2-FIXES.md),
[docs/reviews/readiness/ROUND3-FIXES.md](docs/reviews/readiness/ROUND3-FIXES.md)): one outbox publisher and one job runner at a time, migrations and
seeders as a release Job, readiness that checks Oracle, Kafka TLS / SASL, dead-letter topics, the Helm chart, CI,
metrics with alerts and a dashboard, idempotent creates. Still to do before go-live:

| Item | Why |
|---|---|
| Install on a real cluster: fresh Strimzi install, 3 replicas of every service, pods killed under traffic | These were checked by tests and locally, never in a cluster |
| Load and failover tests | Capacity and the behaviour when a node, broker or Redis fails are unknown |
| The production infrastructure of §4.1 | Single copies of Oracle, Kafka, Redis or the ingress stop the whole system |
| Pushing images from CI to a registry, a deploy pipeline | Deploys are manual today |
| **Integration screens in a browser: [§3.9](#39-integration-screens-in-a-browser-once-before-the-first-production-release)** | The Integrations module and the Sales flows that use it were tested through the APIs and live tests only; no one walked through the screens |
| **An outbox stops at one message Kafka refuses** (all services, `BB.Messaging`) | The publisher sends the oldest unsent row first and stops at the first one that fails, to keep the order per key. A message Kafka refuses every time (a deleted or never-created topic, a missing ACL, a message over the size limit) therefore blocks every later event of that service, with nothing lost but nothing sent. The `OutboxStuck` alert fires after 5 min. **Fix in code before go-live:** after N attempts, move the message to a dead-letter table or topic and go on. **Until then, by hand:** find the row with `SELECT ID, TOPIC, ATTEMPTS, LAST_ERROR FROM <SCHEMA>.OUTBOX_MESSAGES WHERE PROCESSED_AT_UTC IS NULL ORDER BY ID FETCH FIRST 5 ROWS ONLY`. Fix the cause (create the topic, grant the ACL) and the outbox continues by itself. Only if the message must be dropped, save a copy of the row, set its `PROCESSED_AT_UTC`, and agree that with the owning team, because that event is then lost |
| **Code and security review of the Integration service** ([PR #11](https://github.com/5alil/Company/pull/11)) | It was checked by tests and CI only. Integration.Gateway is the only host open to partners: look closely at the API key + HMAC check, the replay window, the event-id idempotency, the secret encryption (AES-256-GCM, keys from a Kubernetes Secret) and what the call log masks |
| **gRPC load spreading on Kubernetes: [§4.5](#45-grpc-load-spreading-on-a-real-kubernetes-cluster-required-before-the-first-production-release)** | Internal sync calls (Sales ↔ Integration) were proven to spread over every pod on Docker Compose only; the Helm chart's headless Services, DNS and drain were never checked on a cluster |

Decisions still open: Valkey or Redis in production, the Data Protection key ring store, guaranteed (inbox)
notifications, devices: [docs/plans/CACHING-REALTIME-PLAN.md §12](docs/plans/CACHING-REALTIME-PLAN.md#12-still-open).

### 4.5 gRPC load spreading on a real Kubernetes cluster (required before the first production release)

**Why this check exists.** Services call each other synchronously over gRPC (Sales → Integration.Api,
Integration.Gateway → Sales). gRPC uses HTTP/2, so one connection carries every call. A normal Kubernetes Service
(kube-proxy) balances **connections**, not calls. Without the setup below, a Sales pod would open one connection to
one Integration.Api pod and send it every call for days. That pod would take all the load, and pods added later
would get none. The design that prevents this is in
[docs/plans/INTEGRATION-PLAN.md §5.3](docs/plans/INTEGRATION-PLAN.md#53-how-the-spreading-over-pods-is-guaranteed-d23):

- a headless Service `<release>-grpc` (`clusterIP: None`, ready pods only);
- per-call round-robin in BB.Grpc on `dns:///<release>-grpc:8081`, with DNS refreshed every 15 s;
- a `preStop` drain;
- idempotent retries on another pod.

The same checks passed with Docker Compose (phase I9, the table at the end of INTEGRATION-PLAN.md I9 "As built"):

| Check | Result on compose |
|---|---|
| Spread over 3 pods | 33 / 34 / 33 %, 0 failed |
| Scale-out 2 → 3 | the new pod answered within 3.2 s |
| One pod stopped (SIGTERM) | 0 failed |
| Rolling restart | 0 failed |

These checks have **never run on Kubernetes**. Compose's DNS behaves like a headless Service, so the client logic is
proven. What only a real cluster proves is that the Helm chart and the cluster really give the clients that
behaviour:

- the headless Service;
- DNS answers that follow readiness;
- the `preStop` sleep and the grace period during a Deployment's rolling update;
- the NetworkPolicy, and the CNI's DNS.

One wrong value (for example a `<release>-grpc` Service with a cluster IP) sends every call to one pod. Nothing fails;
one pod simply carries the whole service, so this mistake does not show up in a normal smoke test.

**When.**

- Run all of it on **staging** (the production shape, 3 pods per target) before the first production release.
- After every change to the chart's `grpc.*` values, the `service-grpc.yaml` / `deployment.yaml` templates, the
  cluster's CNI or DNS, or BB.Grpc's client settings, run it again.
- On **production**, run steps 1 and 4 (read-only, no load) after the first deploy and after each such change.

**Before you start (staging).**

- Sales.Api, Integration.Api, Integration.Worker and Integration.Gateway are deployed from the same images as
  production.
- `grpc.enabled: true` is set for `sales-api` and `integration-api`.
- `replicaCount: 3` is set for the targets (`integration-api`, `sales-api`).
- Prometheus scrapes the ServiceMonitors.
- Grafana has the **Company services** dashboard (row **Integration**, panel *gRPC calls per answering pod*).
- `kubectl` and `helm` point at the staging namespace (`NS` below).

**Step 1: the shape the chart produced (read-only, staging and production).**

```sh
NS=<namespace>
for svc in integration-api-grpc sales-api-grpc; do
  # headless: must print "None"; anything else balances connections, not calls
  kubectl -n $NS get svc $svc -o jsonpath='{.metadata.name}: clusterIP={.spec.clusterIP} publishNotReady={.spec.publishNotReadyAddresses}{"\n"}'
  # one ready address per pod (3 for 3 replicas)
  kubectl -n $NS get endpointslices -l kubernetes.io/service-name=$svc -o jsonpath='{range .items[*].endpoints[*]}{.addresses[0]} ready={.conditions.ready}{"\n"}{end}'
done
# DNS from inside the namespace: one A record per ready pod, NOT a single virtual IP
kubectl -n $NS run dnscheck --rm -i --restart=Never --image=busybox:1.36 -- nslookup integration-api-grpc
kubectl -n $NS run dnscheck --rm -i --restart=Never --image=busybox:1.36 -- nslookup sales-api-grpc
# callers use dns:/// on the headless name (not the normal Service, not a pod IP)
kubectl -n $NS get deploy sales-api            -o yaml | grep Grpc__Clients__integration__Address   # dns:///integration-api-grpc:8081
kubectl -n $NS get deploy integration-gateway  -o yaml | grep Grpc__Clients__sales__Address         # dns:///sales-api-grpc:8081
# drain on shutdown: a preStop sleep, and a grace period = the chart's value + grpc.drainDelaySeconds
kubectl -n $NS get deploy integration-api -o jsonpath='{.spec.template.spec.terminationGracePeriodSeconds} {.spec.template.spec.containers[0].lifecycle.preStop.exec.command}{"\n"}'
# the gRPC port is reachable only from inside the namespace (no ingress route to 8081)
kubectl -n $NS get networkpolicy integration-api-grpc sales-api-grpc
```

Expected:

- `clusterIP=None` and `publishNotReady=false` for both Services;
- 3 ready addresses each;
- `nslookup` lists 3 addresses (the pod IPs from `kubectl get pods -o wide`);
- the callers' addresses as shown in the comments;
- a `sleep` preStop and the longer grace period;
- both NetworkPolicies exist.

**Step 2: a load probe inside the cluster (staging only).**

The checks use the probe `backend/Tests/Grpc.LoadBalancing.Probe`, the same one the compose scripts use. It calls
through BB.Grpc exactly as a service does and prints the calls each pod answered.

1. Build and push it:

   ```sh
   docker build -f Tests/Grpc.LoadBalancing.Probe/Dockerfile -t <registry>/grpc-probe:<version> .
   docker push <registry>/grpc-probe:<version>
   ```

2. Give it a **temporary** machine client in Identity (staging only), the same way the services' clients are
   configured:

   ```text
   Identity__MachineClients__<n>__ClientId=grpc-probe
   Identity__MachineClients__<n>__Secrets__0=<random secret>
   Identity__MachineClients__<n>__Scopes__0=sales.internal
   Identity__MachineClients__<n>__Scopes__1=integration.invoke
   ```

   Then run Identity's migration Job, so the client is seeded. Remove it again when you are done (step 5).

3. Run one or two probe pods in the namespace, so the traffic comes from 2 callers like in the compose checks. Use
   the same configuration as a service:

   ```text
   ServiceClient__ClientId=grpc-probe
   ServiceClient__ClientSecret=<the secret>
   Authentication__Authority=<Identity's in-cluster URL>
   Grpc__Clients__sales__Address=dns:///sales-api-grpc:8081
   Grpc__Clients__integration__Address=dns:///integration-api-grpc:8081
   Probe__MetricsHost=integration-api
   ```

   For example:

   ```sh
   kubectl -n $NS run grpc-probe-1 --restart=Never --image=<registry>/grpc-probe:<version> --env=...
   ```

   The probe modes (header of `Program.cs`):

   | Mode | What it runs |
   |---|---|
   | `Probe__Mode=count` | Sales Ping, a fixed number of calls |
   | `Probe__Mode=load` | Sales Ping for `Probe__Duration`, per-second TICK lines |
   | `Probe__Mode=integration` | Integration Verify, as Sales calls it |
   | `Probe__Mode=integration-load` | Integration Verify for `Probe__Duration`, per-second TICK lines |

   Read the results with `kubectl logs grpc-probe-1`: the `TOTAL`, `POD`, `TICK` and `FAIL` lines.

**Step 3: the four checks (staging, for both targets: `integration-api` and `sales-api`).**

| # | How | Pass when |
|---|---|---|
| 1 | **Spread**: 3,000 calls from 2 probe pods (`count` / `integration`) | every target pod answered 25–42 % |
| 2 | **Scale-out**: start `load` / `integration-load` for 3 min with the target at 2 replicas, then `kubectl -n $NS scale deploy integration-api --replicas=3` | the new pod answers calls within **20 s** of becoming ready, the probes are not restarted, 0 failed |
| 3 | **One pod stopped**: under load, `kubectl -n $NS delete pod <one target pod>` (a normal SIGTERM) | **0 failed** calls; that pod's share moves to the others, then to its replacement |
| 4 | **Rolling restart**: under load, `kubectl -n $NS rollout restart deploy integration-api`, then wait for `kubectl rollout status` | **0 failed** calls during the whole rollout |

Also worth running once, with the same probe (compose versions in `backend/multipod/integration-checks.sh`):

- every `integration-api` pod scaled to 0 for 20 s: Sales keeps serving, and its calls to Integration end no later
  than their deadline;
- a node drained (`kubectl drain <node> --ignore-daemonsets`) under load: 0 failed.

**Step 4: what the metrics show (staging and production, no load needed).**

- Grafana, **Company services** → row **Integration** → *gRPC calls per answering pod*: every pod of a target is a
  line at about the same height. One line that carries everything means the spreading is broken.
- Prometheus: no `GrpcPodImbalance` alert is firing.
- Ad hoc, in Prometheus:

  ```promql
  sum by (exported_pod, pod) (rate(grpc_server_calls_total{service="integration-api"}[5m]))
  ```

  All pods should be close to each other. The BB.Grpc label arrives as `exported_pod`, because the scrape sets its own
  `pod`.

**Step 5: clean up.**

- Delete the probe pods.
- Remove the `grpc-probe` machine client from Identity's configuration and run Identity's migration Job again.
- Delete the probe image tag if your registry keeps staging images.

**If a check fails.**

| What you see | Likely cause |
|---|---|
| One pod gets everything | The `-grpc` Service is not headless, or a caller's `Grpc__Clients__*__Address` is not `dns:///<release>-grpc:8081` (BB.Grpc refuses a non-`dns:///` address outside Development, so look for a typo in the name) |
| A new pod gets nothing for minutes | DNS caching in the cluster (NodeLocal DNSCache or CoreDNS `cache` TTL far above 15 s): lower the TTL for the `*-grpc` names |
| Failed calls during a restart | `grpc.drainDelaySeconds` is shorter than the time DNS takes to drop the pod, or the grace period was overridden |
| `UNAVAILABLE` only between namespaces | The NetworkPolicy: add the caller's namespace to `grpc.networkPolicy.allowFromNamespaces` |

Write the date, the cluster and the numbers of each check into the release notes. Until this section has passed once
on staging, the integration service is **not** ready for production.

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
- [ ] gRPC load spreading (4.5): headless `*-grpc` Services, spread / scale-out / pod stopped / rolling restart with 0 failed

**Production**: everything in staging, and:

- [ ] HA Kafka (3 brokers, RF 3, TLS), Redis Sentinel with split roles, Oracle HA + connection budget
- [ ] Probes, preStop, rollout strategy, resources, non-root, anti-affinity
- [ ] Certificate rotation procedure, backups
- [ ] Every item of 4.4 done
- [ ] gRPC load spreading checked on staging (4.5, steps 1–4) and steps 1 and 4 on production after the first deploy
- [ ] Integration screens walked through in a browser (3.9)
- [ ] Outbox dead-letter done in `BB.Messaging`, or the manual procedure of 4.4 known by operations
- [ ] Code and security review of the Integration service done
