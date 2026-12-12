# Distributed platform challenges

**Date** 9 December 2026 · **Code baseline** `main @ d9f2518` · **Target** Kubernetes, several pods per service, per platform service and for the BFF

None of these items is solved yet. Each item has a short **Impact** line that says what goes wrong if we leave it.

**Legend**
- `[exists today — fix]`: the problem is already in the code we wrote and needs fixing.
- `[not built yet — decide early]`: the part is not built yet. It needs the right design from the start, because changing it later is hard.

## Data and schema
- Random GUID v4 primary keys on Oracle `[exists today — fix]`
  - Impact: random inserts fragment indexes, so inserts slow down and indexes grow as tables get big. Changing the key type later means migrating every table and foreign key.
- Migrations and seeders run inside app startup, not as a release job `[exists today — fix]`
  - Impact: several pods race on the same migration or seed during a deploy, which leaves crash-looping pods or a half-applied schema.
- Migrations not backward compatible with the previous app version during a rolling deploy (expand/contract) `[not built yet — decide early]`
  - Impact: old pods hit the new schema mid-rollout, so users get errors until the rollout ends. Rolling back then requires downtime.
- No optimistic concurrency on business entities `[exists today — fix]`
  - Impact: when two users edit the same record, the last save silently overwrites the other user's change.
- Oracle connection budget across pods × services `[not built yet — decide early]`
  - Impact: pods × pool size exceeds Oracle's sessions, so new connections are refused and every service fails at once when we scale out.
- One Oracle instance as a shared failure domain for "independent" services `[not built yet — decide early]`
  - Impact: one database outage or one heavy query takes down all services together.
- Offset pagination, `COUNT` and `Contains` search on large tables `[exists today — fix]`
  - Impact: deep pages and searches turn into full scans, so screens get slow and database CPU spikes as data grows.
- Audit table growth without partitioning `[exists today — fix]`
  - Impact: the table grows without bound, and retention deletes get slower and heavier on I/O and locks.
- Eventual consistency between services visible in the UI `[exists today — fix]`
  - Impact: a change saved in one service doesn't appear in another screen yet, which leads to "bug" reports and double submissions.
- Projection rebuild does not reconcile deleted rows `[exists today — fix]`
  - Impact: deleted records stay in other services' projections forever, and users pick records that no longer exist.
- Backup/restore of Oracle, Kafka offsets and keys to the same point in time `[not built yet — decide early]`
  - Impact: after a restore, projections and the audit trail don't match the source data, and events are missing or duplicated.

## Messaging (Kafka)
- Partition count fixed early; raising it later breaks per-key ordering `[exists today — fix]`
  - Impact: consumers can't scale past the partition count. Increasing it remaps keys, so events for the same entity are processed out of order during the switch.
- Active consumers per group capped by the partition count (3) `[exists today — fix]`
  - Impact: extra pods sit idle and consumer lag grows under load.
- No event schema versioning or schema registry (only the `.v1` topic suffix) `[exists today — fix]`
  - Impact: a producer changing an event breaks its consumers (messages fail or are skipped), which forces lock-step deploys.
- Outbox publisher assumes a single instance `[exists today — fix]`
  - Impact: with several pods the same event is sent several times, which wastes capacity and confuses ordering.
- Poison messages retried forever, no dead-letter `[exists today — fix]`
  - Impact: one bad message blocks its whole partition, and projections or audit for those keys stop updating.
- Inbox/outbox retention vs replay window `[exists today — fix]`
  - Impact: purging inbox rows before Kafka retention ends means replayed events get processed twice. Never purging means the tables grow forever.
- Replication factor 1, no `min.insync.replicas` `[exists today — fix]`
  - Impact: losing one broker loses data and makes topics unavailable, and events stop across the platform.
- No TLS/SASL or per-topic ACL support in `KafkaOptions` `[exists today — fix]`
  - Impact: we can't connect to a secured production Kafka. Otherwise traffic is unencrypted and any pod can read or write any topic.
- No ordering guarantee across topics `[not built yet — decide early]`
  - Impact: a consumer can see a dependent event before the event it depends on, which leaves wrong state unless handled.
- Topic ownership, naming and retention governance `[not built yet — decide early]`
  - Impact: we end up with duplicate or ambiguous topics, unknown owners and mismatched retention, all hard to clean up later.

## State inside a pod
- Data Protection keys per pod (BFF and Identity) `[exists today — fix]`
  - Impact: a cookie made on one pod can't be read on another, which causes login loops, random sign-outs, and everyone signed out on each deploy.
- Refresh-token single-flight in memory per BFF pod `[exists today — fix]`
  - Impact: two tabs refresh on different pods, the token is reused, and Identity ends the session, so the user is logged out.
- Rate-limiter counters per pod `[exists today — fix]`
  - Impact: the real limit becomes limit × pods, which weakens brute-force protection and makes 429s inconsistent.
- Full permission cache in every pod: memory and warm-up grow with users `[exists today — fix]`
  - Impact: memory per pod keeps growing, and new pods take long to become ready, so autoscaling is slow during spikes.
- Permission cache never goes unready after warm-up `[exists today — fix]`
  - Impact: a pod whose feed stalls keeps granting revoked permissions, and no alarm goes off.
- Background jobs run in every pod (outbox, audit retention, snapshot reconciler) `[exists today — fix]`
  - Impact: duplicate work, database contention, and double deletes or republishes, with load that grows with the replica count.
- In-memory caches differ between pods (audit facets) `[exists today — fix]`
  - Impact: users see different values depending on which pod served them.
- SignalR connections pinned to a pod without a backplane `[not built yet — decide early]`
  - Impact: users connected to other pods miss notifications.

## Identity and security
- Refresh-token reuse leeway of zero + multi-pod BFF = random logouts `[exists today — fix]`
  - Impact: any concurrent refresh that isn't coordinated across pods ends the user's session.
- Signing/encryption certificate rotation without downtime `[exists today — fix]`
  - Impact: rotating without an overlap invalidates all tokens, so everyone is signed out or services reject valid calls.
- Permission revocation delay neither bounded nor measured `[exists today — fix]`
  - Impact: a removed user keeps access for an unknown time, which becomes a security and compliance finding.
- Secrets management and per-service runtime identities `[not built yet — decide early]`
  - Impact: secrets leak through config or images, one leaked secret exposes every service, and rotation needs a redeploy.
- Service-to-service authentication inside the cluster (mTLS / tokens) `[not built yet — decide early]`
  - Impact: any compromised workload in the cluster can call internal APIs directly and bypass the BFF.
- SSO (OIDC/SAML) changing the login flow later `[not built yet — decide early]`
  - Impact: if the login flow or user model assumes local passwords, adding SSO forces changes in the BFF, the frontend and user data.

## API and contracts
- No HTTP API versioning `[exists today — fix]`
  - Impact: any breaking change breaks the frontend and other callers at deploy time, and old and new clients can't run side by side.
- No idempotency keys for retried POST/PUT `[exists today — fix]`
  - Impact: a retry after a timeout creates duplicate records.
- No timeouts/retries/circuit breakers per route `[exists today — fix]`
  - Impact: one slow service ties up BFF threads and connections, and the failure cascades across the platform (retry storms).
- OpenAPI → frontend client drift not checked in CI `[exists today — fix]`
  - Impact: the frontend breaks at runtime after a backend change, and users are the ones who find it.
- Backward-compatible contracts required for independent releases `[not built yet — decide early]`
  - Impact: services have to be deployed together, so we lose independent releases and outages get bigger.
- Old frontend bundle calling a new API after a deploy `[not built yet — decide early]`
  - Impact: users with tabs left open get errors after each deploy.

## Kubernetes and deployment
- No Helm charts or manifests (placeholders only) `[exists today — fix]`
  - Impact: there is no repeatable deploy, every environment is configured by hand, and that leads to drift and failed releases.
- Readiness ignores Oracle; no startup probe; liveness vs readiness split `[exists today — fix]`
  - Impact: traffic goes to pods that can't reach Oracle, and liveness kills slow-warming pods, which causes restart loops.
- No CI/CD pipeline or release artifact `[exists today — fix]`
  - Impact: builds are manual, nobody knows exactly what is deployed, and there is no fast rollback.
- Graceful shutdown and connection draining (YARP, consumers, outbox) `[not built yet — decide early]`
  - Impact: every deploy or scale-down cuts in-flight requests, reprocesses messages and shows users errors.
- Mixed versions during rolling deploy (old and new pods together) `[not built yet — decide early]`
  - Impact: old and new pods disagree on schema, events or cookies during a rollout, which causes intermittent errors.
- Resource requests/limits and the autoscaling signal `[not built yet — decide early]`
  - Impact: OOM kills and noisy neighbours, and the autoscaler can scale on the wrong signal (CPU while the database is the bottleneck).
- Pod placement across nodes and zones `[not built yet — decide early]`
  - Impact: if all replicas land on one node or zone, one failure is a full outage despite the replicas.

## Observability and operations
- No metrics pipeline (logs only) `[exists today — fix]`
  - Impact: saturation, lag and pool exhaustion stay invisible until users complain, and autoscaling has no signal.
- No distributed tracing backend (OpenTelemetry/APM deferred) `[exists today — fix]`
  - Impact: we can't find which service made a request slow.
- No SLOs, alerts or dashboards for latency, saturation and consumer lag `[exists today — fix]`
  - Impact: users discover outages before we do, and releases have no objective quality bar.
- No load or failover tests; capacity unknown `[exists today — fix]`
  - Impact: the first real peak or failure happens in production.
- Empty integration tests for Sales and Inventory `[exists today — fix]`
  - Impact: regressions in core flows reach production.
- No runbooks or service ownership `[not built yet — decide early]`
  - Impact: incident response is slow, and nobody knows who fixes what.
