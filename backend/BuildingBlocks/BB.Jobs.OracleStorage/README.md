# BB.Jobs.OracleStorage

Hangfire 1.8 job storage on Oracle, used by `BB.Jobs` and the `*.Worker` hosts
(see [docs/plans/BACKGROUND-JOBS-PLAN.md](../../../docs/plans/BACKGROUND-JOBS-PLAN.md)).

## Origin

- Vendored from **DevDad.Hangfire.Oracle** (<https://github.com/wouternijenhuis/Hangfire.Storage.Oracle>), tag `v1.0.4`, commit
  `6cb2b8c`. License: MIT, kept in [LICENSE](LICENSE).
- The namespace stays `Hangfire.Oracle.Core`, so code written against the package compiles against this fork unchanged.
- The embedded scripts `Scripts/Install.sql` and `Scripts/Uninstall.sql` come from the same tag (Install.sql is now
  schema version 3, see below).
- Removed from the vendored copy: the package's own `.csproj` and `packages.lock.json` (replaced by
  `BB.Jobs.OracleStorage.csproj` on the repo's central package versions) and `OracleDatabaseExtensions.cs` (unused
  internal async helpers).
- Why a fork: the package fails on every recurring-job check with ORA-01745 (phase J1, bug 1 below) and had no fix
  upstream at the time. Phase J2 then reviewed the whole code against Hangfire.SqlServer 1.8 (the reference
  implementation) and fixed everything below.

## Rule for returning to the package

Go back to the `DevDad.Hangfire.Oracle` NuGet package (and delete this folder) only when **both** hold:

1. An upstream release contains the fixes listed below that matter to us (at least 1–7, 10–16, 19, 21, 28, 29 and the
   features in "Hangfire 1.8 features added"), and
2. `backend/Tests/BB.Jobs.OracleStorage.Tests`, pointed at that package instead of this project, passes in full three
   times in a row against real Oracle.

Until then, fix bugs here, add a test for each one in the test project, and list the change in this file.

## Changes against upstream v1.0.4

### Bugs fixed

| # | Area | Bug in v1.0.4 | Fix |
|---|------|---------------|-----|
| 1 | Binds | `:from` / `:to` are Oracle reserved words: `GetRangeFromSet` (every recurring-job check) failed with ORA-01745. `:limit` / `:offset` in the queue monitor are keywords of the 23ai row-limiting clause. | Every bind name is prefixed with `p` (`:pFrom`, `:pKey`, ...). |
| 2 | Locks | A lock timeout threw `DistributedLockAcquisitionException : Exception`. Hangfire's recurring and delayed schedulers catch only `DistributedLockTimeoutException`, so with two servers the loser logged an error and backed off. | `DistributedLockAcquisitionException` derives from `DistributedLockTimeoutException`. |
| 3 | Locks | Not reentrant: Hangfire takes the same lock twice on one connection (for example a transaction lock inside a connection lock) and deadlocked itself until timeout. | Locks are counted per connection; the row is released when the last handle is disposed (as Hangfire.SqlServer). Disposing the connection releases what is left. |
| 4 | Locks | The lease (`EXPIRE_AT`) was computed on the application clock: a pod whose clock runs ahead could take a live lock. | Leases use the database clock (`SYS_EXTRACT_UTC(SYSTIMESTAMP)`). |
| 5 | Locks | One connection was held for the lock's lifetime and shared by the renewal timer and `Dispose` (race on one `OracleConnection`). | Each acquire / renew / release takes a pooled connection; renewal and release are serialized; a lost lease is logged once. |
| 6 | Locks | `RESOURCE_NAME` was 100 characters; Hangfire resources (for example `DisableConcurrentExecution` with a long type name) are longer. | Column widened to 255; longer names are shortened to 190 characters + SHA-256. |
| 7 | Locks | `UseDbmsLock` mode: the lock name ignored the schema (two schemas blocked each other), a failed release left the lock on a pooled session, and it needs a `DBMS_LOCK` grant our users do not have. | Mode removed: `Validate()` rejects `UseDbmsLock = true`. |
| 8 | Connections | Every connection open ran `ALTER SESSION SET CURRENT_SCHEMA` (one extra round trip, and the setting leaked to whoever used the pooled session next). | Tables are qualified with the schema in SQL; sessions are left as they are. The schema installer restores the caller's `CURRENT_SCHEMA`. A connection that fails to open is disposed. |
| 9 | Time | `UseUtcTime = false` mixed local and UTC times; `DateTime` values came back with `Kind = Unspecified`. | UTC only (`Validate()` rejects `false`); every `DateTime` read is `DateTimeKind.Utc`. |
| 10 | States | State reasons longer than 100 characters failed the commit with ORA-12899. | Cut to 99 characters (as Hangfire.SqlServer). |
| 11 | Lists | Lists came back oldest first and `TrimList` kept the wrong end (Hangfire expects newest first). | Newest first everywhere (`ORDER BY ID DESC`), `TrimList` included. |
| 12 | Sets | `GetRangeFromSet` ranked by insertion, not by score. | Ranked by `SCORE, ID`. |
| 13 | Hashes | `GetAllEntriesFromHash` returned an empty dictionary for a missing hash (Hangfire uses `null` to see that a recurring job does not exist). | Returns `null`. |
| 14 | Servers | `Heartbeat` for a server that was removed (timed out) did nothing, so the server never announced itself again. | Throws `BackgroundServerGoneException`. |
| 15 | Ids | A job id that is not a number threw `FormatException` (the dashboard passes user input). | Treated as "not found". |
| 16 | Jobs | `GetJobData` had no `ParametersSnapshot` / `InvocationData`; the payload repeated the arguments; `Job.Queue` was lost. | Payload in Hangfire's compact format (`SerializePayload(excludeArguments: true)`), arguments in their own column, queue kept; old payloads still read. |
| 17 | States | State data dictionaries were case-sensitive. | `OrdinalIgnoreCase`, as Hangfire.SqlServer. |
| 18 | Unicode | Values over 4,000 characters and non-Latin text were bound as `NVARCHAR2`, failing or truncating. | NCLOB columns are bound as `OracleDbType.NClob`. Arabic and supplementary characters round-trip. |
| 19 | Upserts | `MERGE` upserts raced into ORA-00001 when two servers inserted the same new key; `JOB_PARAMETER` had no unique index, so duplicates were possible. | Upserts retry once on ORA-00001 (Oracle rolls back only the statement); unique index `UX_<prefix>JOB_PARAMETER_JOB_NAME`. |
| 20 | Servers | `SERVER.ID` was 100 characters; Kubernetes pod names make longer server ids. | 200 characters. |
| 21 | Queues | Fetch ignored the server's queue order (oldest job across all queues first); `FETCHED_AT` used the application clock. | Queues are served in the order given, then oldest first; `FETCHED_AT` and the invisibility check use the database clock. |
| 22 | Transactions | State data was serialized with the application's serializer settings; a deadlock (ORA-00060) during commit failed the state change. | Hangfire's internal settings; ORA-00060 / ORA-00054 / ORA-30006 roll back and run the whole transaction again (nothing was committed). |
| 23 | Monitoring | Daily / hourly graphs counted `JOB_STATE` rows (gone once jobs expire) and the hourly keys never matched; enqueued and fetched lists showed every queue row; `EnqueuedAt` was the job's creation time; job details had no parameters, ordered history by time and threw for jobs whose type cannot be loaded; Processing / Scheduled lists were newest first and dates came from state data; counts were not capped. | Rewritten on Hangfire.SqlServer's semantics: graphs from the `stats:*` counters (raw + aggregated), waiting / fetched lists from the queue monitor, `EnqueuedAt` = time of the Enqueued state, parameters and `DBG_*` details, history newest first, load exceptions, list orders and dates as SqlServer, counts capped at `DashboardJobListLimit`. |
| 24 | Expiration | Logged a warning on every run where another server held its lock; left queue rows of expired jobs behind; never removed lock rows of crashed owners. | Lock `locks:expirationmanager`, busy → debug log and skip; queue rows deleted with their jobs (states and parameters cascade); expired lock rows removed. |
| 25 | Counters | Two servers aggregating at once could fail with ORA-00001 or deadlock; one `MERGE` per row. | Aggregation runs under `locks:counters:aggregate`; one set-based `MERGE` per batch with ORA-00001 handling. |
| 26 | Options | `SlidingInvisibilityTimeout >= InvisibilityTimeout` was accepted (a long job would be fetched twice). | `Validate()` (now public) rejects it. |
| 27 | Queues (found in J4) | Hangfire 1.8's worker calls `IFetchedJob.RemoveFromQueue()` after every state change, also when the change's transaction already removed the queue row (transactional acknowledge, J2). The second `DELETE` found nothing and logged "no longer owned by this fetch" for every successful run, hiding real lost fetches. | `RemoveFromQueue()` after a committed transactional acknowledge does nothing; the warning stays for a fetch that really was lost. Test: `RemoveFromQueue_after_a_transactional_acknowledge_is_a_quiet_no_op`. |
| 28 | Expiration (PR 9 review, finding 4) | The expiration manager selected expired job ids without locking them, deleted their queue rows by job id, and rechecked `EXPIRE_AT` only when deleting the job. A retry that persisted and requeued a cancelled job in between lost its new queue row: the job stayed Enqueued with nothing to fetch. | A batch locks the candidates' JOB rows (`FOR UPDATE SKIP LOCKED`, rechecking `EXPIRE_AT` under the lock) before it deletes their queue rows and the jobs, in one transaction. Every write transaction first locks the JOB rows it touches, one at a time in ascending id, so both paths take JOB, then JOB_QUEUE / JOB_STATE / JOB_PARAMETER. `AddToQueue` inserts only for a job that still exists. Tests: `CleanupRetryRaceTests`. |
| 29 | Schema (PR 9 review, finding 9) | `EnsureSchemaCreated` ran the migrations and the install DDL, stamped version 3 and only then verified the objects, without reading the installed version. An older build pointed at a newer schema rewrote it and restamped it as version 3, so that build's readiness check passed. | The installed version is read before the first change: a newer version (or an unreadable marker) throws `SchemaVersionNotSupportedException` with nothing changed. An install or upgrade verifies every version 3 object and change (tables, sequences, the unique parameter index, the queue-by-job index, column widths, lock columns) before it writes the marker. The worker's readiness check reports a newer schema without suggesting `--migrate`. Tests: `SchemaVersionGuardTests`, `JobsOnOracleTests.Migrate_and_readiness_refuse_a_job_storage_schema_newer_than_this_build`. |

### Hangfire 1.8 features added

All advertised through `JobStorage.HasFeature`:

- `ExtendedApi`, `JobQueueProperty` (`Job.Queue`), `ProcessesInsteadOfComponents` (`GetStorageWideProcesses`:
  the counter aggregator and the expiration manager as `IBackgroundProcess`).
- Connection: `GetUtcDateTime` (database clock), `BatchedGetFirstByLowest` (`GetFirstByLowestScoreFromSet` with a
  count), `GetSetContains`, `LimitedGetSetCount`; every `JobStorageConnection` read (counts, TTLs, ranges, values).
- Transaction: `AcquireDistributedLock` (held until commit or dispose), `CreateJob` (id from the sequence, row written
  by the commit), `SetJobParameter`, `RemoveFromQueue` for our fetched jobs (transactional acknowledge: the job leaves
  the queue exactly when its new state commits), plus `AddRangeToSet`, `RemoveSet`, `Expire*` / `Persist*`.
- Monitoring (`JobStorageMonitor`): `AwaitingJobs` / `AwaitingCount` with the parent's state, `DeletedStateGraphs`
  (`DeletedByDatesCount`, `HourlyDeletedJobs`), `Awaiting` and `Retries` in the statistics.
- `LinearizableReads = true`.

### Extension for BB.Jobs (PR 9 review, finding 7)

Not a Hangfire feature and not part of any upstream API: `OracleWriteOnlyTransaction.AddCommand(jobId, description,
execute)` queues a caller's command that runs in the commit's database transaction, after the commands queued before
it, with the job's JOB row locked like every job the commit touches. `OracleCommitContext` gives it the connection, the
transaction and `AddToSet` (a set item written at once, in the same commit). If it throws, nothing of the commit is
applied; a commit run again after a deadlock runs it again. BB.Jobs writes the run history (JOB_RUNS, JOB_RUN_EVENTS)
this way, so it commits exactly when Hangfire's state does, and repairs a run under its job's row lock. Test:
`WriteOnlyTransactionTests.AddCommand_runs_in_the_commit_with_the_job_row_locked_and_commits_or_rolls_back_with_it`.
Upstream has no equivalent; returning to the package (see the rule above) needs another way to couple the writes.

### Schema version 3

`Install.sql` creates version 3; `OracleSchemaManager.EnsureSchemaCreated` upgrades 1.0.3 (version 1) and 1.0.4
(version 2) schemas in place, keeping their data:

- `SERVER.ID` → `NVARCHAR2(200)`, `DISTRIBUTED_LOCK.RESOURCE_NAME` → `NVARCHAR2(255)`.
- `JOB_PARAMETER`: duplicate `(JOB_ID, NAME)` rows removed (the newest kept), the non-unique `(JOB_ID, NAME)` index replaced by
  `UX_<prefix>JOB_PARAMETER_JOB_NAME` (new installs no longer create the redundant `JOB_ID` index).
- New `IX_<prefix>JOB_QUEUE_JOB_ID` (the expiration manager deletes queue rows by job).
- 1.0.3 lock table: `OWNER_ID` and `EXPIRE_AT` added and filled.

Running it again changes nothing (idempotent; covered by a test). A schema whose marker is newer than 3 is refused
before any change, and the marker is written only after the version 3 objects are verified (bug 29).

### Not supported

- `UseDbmsLock = true` (bug 7) and `UseUtcTime = false` (bug 9): rejected by `Validate()`.
- `Transaction.RemoveFromQueue` for fetched jobs of another storage or another queue provider: throws
  `NotSupportedException` (Hangfire only calls it for our own fetched jobs when the feature is advertised).

## Tests

`backend/Tests/BB.Jobs.OracleStorage.Tests` runs every connection, transaction and monitoring method, both background
processes and four end-to-end scenarios against real Oracle. Each test works on its own random table prefix and drops
it afterwards. Set `COMPANY_ORACLE_TEST_CONNECTION` (and `COMPANY_ORACLE_TEST_CONNECTION_2`, a second user, for the
schema-isolation test); without them the tests are skipped. CI runs them in the `backend-oracle` job of
`.github/workflows/ci.yml` against a disposable Oracle Free container and fails if any of them skips (PR 9 review R4).
See the "As built (phase J2)" section of the plan for the coverage table.
