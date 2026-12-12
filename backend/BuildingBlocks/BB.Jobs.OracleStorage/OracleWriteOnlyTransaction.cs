using Dapper;
using Hangfire.Common;
using Hangfire.Logging;
using Hangfire.Oracle.Core.Queue;
using Hangfire.States;
using Hangfire.Storage;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core;

/// <summary>
/// Oracle write-only transaction implementation for batching job storage operations.
/// </summary>
/// <remarks>
/// <para>
/// Commands are queued and executed together in a single database transaction when Commit is called: either all of
/// them are applied or none is.
/// </para>
/// <para>
/// Fork changes (see README.md): created from a connection (for its reentrant locks); every Hangfire 1.8 transaction
/// method (<c>AddRangeToSet</c>, <c>RemoveSet</c>, <c>AcquireDistributedLock</c>, <c>CreateJob</c>,
/// <c>SetJobParameter</c>, <c>RemoveFromQueue</c>); state reasons cut to 99 characters (the column holds 100,
/// upstream failed with ORA-12899); NCLOB binds for long values; lists trimmed newest first; upserts that survive a
/// concurrent insert (ORA-00001); a commit that hits a deadlock is rolled back and run again.
/// </para>
/// <para>
/// Lock order (PR 9 review finding 4): a commit first locks the JOB rows of every job it touches, one at a time in
/// ascending id, before it writes any JOB, JOB_STATE, JOB_PARAMETER or JOB_QUEUE row. The expiration manager locks
/// the same JOB rows (<c>FOR UPDATE SKIP LOCKED</c>) before it deletes their queue rows and the jobs, so a requeue and
/// an expiration of the same job never interleave. A queue row is only inserted for a job that still exists.
/// </para>
/// </remarks>
public class OracleWriteOnlyTransaction : JobStorageTransaction
{
    private static readonly ILog _logger = LogProvider.GetLogger(typeof(OracleWriteOnlyTransaction));

    private readonly OracleStorageConnection _connection;
    private readonly OracleStorage _storage;
    private readonly List<CommandAction> _commands = new();
    private readonly List<IDisposable> _acquiredLocks = new();
    private readonly List<FetchedJobContext> _removedFetchedJobs = new();
    private readonly SortedSet<long> _jobIds = new();
    private readonly int _commandTimeout;
    private bool _committed;
    private bool _locksReleased;

    /// <summary>
    /// Represents a queued command action.
    /// </summary>
    private readonly struct CommandAction
    {
        public string Description { get; init; }
        public Action<OracleConnection, OracleTransaction> Execute { get; init; }
    }

    /// <summary>
    /// Initializes a new write-only transaction on a storage connection.
    /// </summary>
    /// <param name="connection">The storage connection (its distributed locks are reentrant for this transaction).</param>
    public OracleWriteOnlyTransaction(OracleStorageConnection connection)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _storage = connection.Storage;
        _commandTimeout = _storage.TransactionCommandTimeout;
    }

    /// <summary>Whether <see cref="Commit"/> completed.</summary>
    public bool Committed => _committed;

    /// <summary>
    /// Commits all queued commands in a single transaction, then releases the locks this transaction acquired.
    /// </summary>
    /// <exception cref="OracleException">When a database error occurs; nothing was applied.</exception>
    public override void Commit()
    {
        if (_committed)
        {
            throw new InvalidOperationException("The transaction was already committed.");
        }

        try
        {
            if (_commands.Count > 0)
            {
                CommitCore();
            }

            _committed = true;
        }
        finally
        {
            ReleaseLocks();
        }
    }

    /// <summary>Releases the locks this transaction acquired when it was not committed.</summary>
    public override void Dispose()
    {
        ReleaseLocks();
        base.Dispose();
    }

    private void CommitCore()
    {
        var attempt = 0;
        while (true)
        {
            attempt++;
            foreach (var fetched in _removedFetchedJobs)
            {
                fetched.SuspendRenewal(true);
            }

            using var connection = _storage.CreateAndOpenConnection();
            using var transaction = connection.BeginTransaction(_storage.Options.TransactionIsolationLevel);

            try
            {
                LockJobRows(connection, transaction);
                foreach (var command in _commands)
                {
                    command.Execute(connection, transaction);
                }

                transaction.Commit();
            }
            catch (OracleException ex) when (IsRetryable(ex) && attempt <= _storage.Options.MaxRetryAttempts)
            {
                // Nothing was applied: Oracle rolled back the failed statement and we roll back the rest.
                TryRollback(transaction);
                _logger.WarnFormat("Transient error during commit (ORA-{0}), rolled back; retrying (attempt {1}).", ex.Number, attempt);
                Thread.Sleep(OracleErrorCodes.CalculateRetryDelay(attempt, _storage.Options.RetryDelay, TimeSpan.FromSeconds(5)));
                continue;
            }
            catch
            {
                TryRollback(transaction);
                foreach (var fetched in _removedFetchedJobs)
                {
                    fetched.SuspendRenewal(false);
                }

                throw;
            }

            foreach (var fetched in _removedFetchedJobs)
            {
                fetched.MarkRemovedByTransaction();
            }

            _logger.TraceFormat("Committed transaction with {0} commands.", _commands.Count);
            return;
        }
    }

    /// <summary>
    /// Locks the JOB row of every job this transaction touches, in ascending id (the shared lock order, see the class
    /// remarks). A job created by this transaction or already removed has no row to lock yet; that is fine.
    /// </summary>
    private void LockJobRows(OracleConnection connection, OracleTransaction transaction)
    {
        foreach (var id in _jobIds)
        {
            connection.Query<long>(
                $"SELECT ID FROM {_storage.GetTableName("JOB")} WHERE ID = :pId FOR UPDATE",
                new { pId = id },
                transaction: transaction,
                commandTimeout: _commandTimeout).AsList();
        }
    }

    /// <summary>
    /// Deadlock and lock waits: the whole transaction can safely run again (nothing was committed). Lost connections
    /// are not retried, because the commit itself may have succeeded.
    /// </summary>
    private static bool IsRetryable(OracleException ex)
    {
        return ex.Number is OracleErrorCodes.DeadlockDetected or OracleErrorCodes.ResourceBusy or OracleErrorCodes.WaitTimeoutExpired;
    }

    /// <summary>
    /// Acquires the lock now (reentrant on the owning connection) and holds it until the transaction is committed or
    /// disposed.
    /// </summary>
    public override void AcquireDistributedLock(string resource, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(resource))
        {
            throw new ArgumentNullException(nameof(resource));
        }

        _acquiredLocks.Add(_connection.AcquireDistributedLock(resource, timeout));
    }

    /// <summary>
    /// Creates a job inside this transaction. Its id is taken from the sequence now (sequences are not
    /// transactional), the row is written by <see cref="Commit"/>.
    /// </summary>
    public override string CreateJob(Job job, IDictionary<string, string?> parameters, DateTime createdAt, TimeSpan expireIn)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(parameters);

        long jobId;
        using (var connection = _storage.CreateAndOpenConnection())
        {
            jobId = OracleStorageConnection.NextJobId(connection, null, _storage, _storage.Options.CommandTimeout);
        }

        var parametersCopy = parameters.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        QueueCommand("CreateJob", (connection, transaction) =>
            OracleStorageConnection.InsertJob(_storage, connection, transaction, jobId, job, parametersCopy, createdAt, expireIn, _commandTimeout));

        return jobId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public override void SetJobParameter(string jobId, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        ArgumentNullException.ThrowIfNull(name);
        var id = TouchJob(jobId);

        QueueCommand("SetJobParameter", (connection, transaction) =>
            OracleStorageConnection.UpsertJobParameter(_storage, connection, transaction, id, name, value, _commandTimeout));
    }

    /// <summary>
    /// Removes a fetched job from its queue as part of this transaction (Hangfire's transactional acknowledge: the job
    /// leaves the queue exactly when its new state is committed).
    /// </summary>
    public override void RemoveFromQueue(IFetchedJob fetchedJob)
    {
        ArgumentNullException.ThrowIfNull(fetchedJob);

        if (fetchedJob is not FetchedJobContext fetched || !ReferenceEquals(fetched.Storage, _storage))
        {
            throw new NotSupportedException(
                $"Only '{nameof(FetchedJobContext)}' of the same storage supports transactional acknowledge, '{fetchedJob.GetType().Name}' given.");
        }

        _removedFetchedJobs.Add(fetched);
        TouchJob(fetched.JobId);
        QueueCommand("RemoveFromQueue", (connection, transaction) =>
        {
            connection.Execute(
                $@"DELETE FROM {_storage.GetTableName("JOB_QUEUE")}
                   WHERE ID = :pQueueId AND FETCH_TOKEN = :pFetchToken",
                new { pQueueId = fetched.QueueId, pFetchToken = fetched.FetchToken },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void ExpireJob(string jobId, TimeSpan expireIn)
    {
        var id = TouchJob(jobId);
        QueueCommand("ExpireJob", (connection, transaction) =>
        {
            connection.Execute(
                $@"UPDATE {_storage.GetTableName("JOB")}
                   SET EXPIRE_AT = :pExpireAt
                   WHERE ID = :pId",
                new { pId = id, pExpireAt = OracleStorage.UtcNow().Add(expireIn) },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void PersistJob(string jobId)
    {
        var id = TouchJob(jobId);
        QueueCommand("PersistJob", (connection, transaction) =>
        {
            connection.Execute(
                $@"UPDATE {_storage.GetTableName("JOB")}
                   SET EXPIRE_AT = NULL
                   WHERE ID = :pId",
                new { pId = id },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void SetJobState(string jobId, IState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var id = TouchJob(jobId);
        var data = SerializeStateData(state);
        var createdAt = OracleStorage.UtcNow();

        QueueCommand("SetJobState", (connection, transaction) =>
        {
            var stateTableName = _storage.GetTableName("JOB_STATE");
            var stateSeqName = _storage.GetTableName("JOB_STATE_SEQ");

            connection.Execute(
                $@"INSERT INTO {stateTableName} (ID, JOB_ID, NAME, REASON, CREATED_AT, DATA)
                   VALUES ({stateSeqName}.NEXTVAL, :pJobId, :pName, :pReason, :pCreatedAt, :pData)",
                new
                {
                    pJobId = id,
                    pName = state.Name,
                    pReason = OracleSql.TruncateReason(state.Reason),
                    pCreatedAt = createdAt,
                    pData = OracleSql.NClob(data)
                },
                transaction: transaction,
                commandTimeout: _commandTimeout);

            connection.Execute(
                $@"UPDATE {_storage.GetTableName("JOB")}
                   SET STATE_ID = {stateSeqName}.CURRVAL, STATE_NAME = :pStateName
                   WHERE ID = :pJobId",
                new { pStateName = state.Name, pJobId = id },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void AddJobState(string jobId, IState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var id = TouchJob(jobId);
        var data = SerializeStateData(state);
        var createdAt = OracleStorage.UtcNow();

        QueueCommand("AddJobState", (connection, transaction) =>
        {
            connection.Execute(
                $@"INSERT INTO {_storage.GetTableName("JOB_STATE")} (ID, JOB_ID, NAME, REASON, CREATED_AT, DATA)
                   VALUES ({_storage.GetTableName("JOB_STATE_SEQ")}.NEXTVAL, :pJobId, :pName, :pReason, :pCreatedAt, :pData)",
                new
                {
                    pJobId = id,
                    pName = state.Name,
                    pReason = OracleSql.TruncateReason(state.Reason),
                    pCreatedAt = createdAt,
                    pData = OracleSql.NClob(data)
                },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void AddToQueue(string queue, string jobId)
    {
        ArgumentNullException.ThrowIfNull(queue);
        var id = TouchJob(jobId);

        // JOB_QUEUE has no foreign key: only a job that still exists (its row locked by this commit) gets a queue row,
        // so a requeue that lost the race with the expiration manager leaves no orphan entry.
        QueueCommand("AddToQueue", (connection, transaction) =>
        {
            connection.Execute(
                $@"INSERT INTO {_storage.GetTableName("JOB_QUEUE")} (ID, JOB_ID, QUEUE, FETCHED_AT)
                   SELECT {_storage.GetTableName("JOB_QUEUE_SEQ")}.NEXTVAL, j.ID, :pQueue, NULL
                   FROM {_storage.GetTableName("JOB")} j
                   WHERE j.ID = :pJobId",
                new { pJobId = id, pQueue = queue },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void IncrementCounter(string key)
    {
        AddCounter(key, 1, null);
    }

    /// <inheritdoc />
    public override void IncrementCounter(string key, TimeSpan expireIn)
    {
        AddCounter(key, 1, expireIn);
    }

    /// <inheritdoc />
    public override void DecrementCounter(string key)
    {
        AddCounter(key, -1, null);
    }

    /// <inheritdoc />
    public override void DecrementCounter(string key, TimeSpan expireIn)
    {
        AddCounter(key, -1, expireIn);
    }

    /// <inheritdoc />
    public override void AddToSet(string key, string value)
    {
        AddToSet(key, value, 0.0);
    }

    /// <inheritdoc />
    public override void AddToSet(string key, string value, double score)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        QueueCommand("AddToSet", (connection, transaction) => UpsertSetValue(connection, transaction, key, value, score));
    }

    /// <summary>Adds every item with score 0 (existing items get score 0).</summary>
    public override void AddRangeToSet(string key, IList<string> items)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(items);

        var copy = items.ToArray();
        QueueCommand("AddRangeToSet", (connection, transaction) =>
        {
            foreach (var item in copy)
            {
                UpsertSetValue(connection, transaction, key, item, 0.0);
            }
        });
    }

    /// <inheritdoc />
    public override void RemoveFromSet(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        QueueCommand("RemoveFromSet", (connection, transaction) =>
        {
            connection.Execute(
                $@"DELETE FROM {_storage.GetTableName("SET")}
                   WHERE KEY_NAME = :pKey AND VALUE = :pValue",
                new { pKey = key, pValue = value },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <summary>Removes the whole set.</summary>
    public override void RemoveSet(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        QueueCommand("RemoveSet", (connection, transaction) =>
        {
            connection.Execute(
                $@"DELETE FROM {_storage.GetTableName("SET")}
                   WHERE KEY_NAME = :pKey",
                new { pKey = key },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void InsertToList(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);

        QueueCommand("InsertToList", (connection, transaction) =>
        {
            connection.Execute(
                $@"INSERT INTO {_storage.GetTableName("LIST")} (ID, KEY_NAME, VALUE, EXPIRE_AT)
                   VALUES ({_storage.GetTableName("LIST_SEQ")}.NEXTVAL, :pKey, :pValue, NULL)",
                new { pKey = key, pValue = OracleSql.NClob(value) },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <summary>Removes every occurrence of the value from the list.</summary>
    public override void RemoveFromList(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        QueueCommand("RemoveFromList", (connection, transaction) =>
        {
            connection.Execute(
                $@"DELETE FROM {_storage.GetTableName("LIST")}
                   WHERE KEY_NAME = :pKey AND VALUE IS NOT NULL AND DBMS_LOB.COMPARE(VALUE, :pValue) = 0",
                new { pKey = key, pValue = OracleSql.NClob(value) },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <summary>
    /// Keeps the items from <paramref name="keepStartingFrom"/> to <paramref name="keepEndingAt"/> (zero-based,
    /// newest first, as <see cref="OracleStorageConnection.GetRangeFromList"/>) and removes the rest.
    /// </summary>
    public override void TrimList(string key, int keepStartingFrom, int keepEndingAt)
    {
        ArgumentNullException.ThrowIfNull(key);

        QueueCommand("TrimList", (connection, transaction) =>
        {
            connection.Execute(
                $@"DELETE FROM {_storage.GetTableName("LIST")}
                   WHERE ID IN (
                     SELECT ID FROM (
                       SELECT ID, ROW_NUMBER() OVER (ORDER BY ID DESC) AS RN
                       FROM {_storage.GetTableName("LIST")}
                       WHERE KEY_NAME = :pKey
                     )
                     WHERE RN < :pStartRow OR RN > :pEndRow
                   )",
                new { pKey = key, pStartRow = keepStartingFrom + 1, pEndRow = keepEndingAt + 1 },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void SetRangeInHash(string key, IEnumerable<KeyValuePair<string, string>> keyValuePairs)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(keyValuePairs);

        var pairs = keyValuePairs.ToArray();
        QueueCommand("SetRangeInHash", (connection, transaction) =>
        {
            foreach (var pair in pairs)
            {
                OracleStorageConnection.UpsertHashField(_storage, connection, transaction, key, pair.Key, pair.Value, _commandTimeout);
            }
        });
    }

    /// <inheritdoc />
    public override void RemoveHash(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        QueueCommand("RemoveHash", (connection, transaction) =>
        {
            connection.Execute(
                $@"DELETE FROM {_storage.GetTableName("HASH")}
                   WHERE KEY_NAME = :pKey",
                new { pKey = key },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    /// <inheritdoc />
    public override void ExpireSet(string key, TimeSpan expireIn)
    {
        SetExpiration("SET", key, expireIn);
    }

    /// <inheritdoc />
    public override void ExpireHash(string key, TimeSpan expireIn)
    {
        SetExpiration("HASH", key, expireIn);
    }

    /// <inheritdoc />
    public override void ExpireList(string key, TimeSpan expireIn)
    {
        SetExpiration("LIST", key, expireIn);
    }

    /// <inheritdoc />
    public override void PersistSet(string key)
    {
        SetExpiration("SET", key, null);
    }

    /// <inheritdoc />
    public override void PersistHash(string key)
    {
        SetExpiration("HASH", key, null);
    }

    /// <inheritdoc />
    public override void PersistList(string key)
    {
        SetExpiration("LIST", key, null);
    }

    private void AddCounter(string key, int value, TimeSpan? expireIn)
    {
        ArgumentNullException.ThrowIfNull(key);
        DateTime? expireAt = expireIn.HasValue ? OracleStorage.UtcNow().Add(expireIn.Value) : null;

        QueueCommand(value > 0 ? "IncrementCounter" : "DecrementCounter", (connection, transaction) =>
        {
            connection.Execute(
                $@"INSERT INTO {_storage.GetTableName("COUNTER")} (ID, KEY_NAME, VALUE, EXPIRE_AT)
                   VALUES ({_storage.GetTableName("COUNTER_SEQ")}.NEXTVAL, :pKey, :pValue, :pExpireAt)",
                new { pKey = key, pValue = value, pExpireAt = expireAt },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    private void SetExpiration(string table, string key, TimeSpan? expireIn)
    {
        ArgumentNullException.ThrowIfNull(key);
        DateTime? expireAt = expireIn.HasValue ? OracleStorage.UtcNow().Add(expireIn.Value) : null;

        QueueCommand(expireIn.HasValue ? $"Expire{table}" : $"Persist{table}", (connection, transaction) =>
        {
            connection.Execute(
                $@"UPDATE {_storage.GetTableName(table)}
                   SET EXPIRE_AT = :pExpireAt
                   WHERE KEY_NAME = :pKey",
                new { pKey = key, pExpireAt = expireAt },
                transaction: transaction,
                commandTimeout: _commandTimeout);
        });
    }

    private void UpsertSetValue(OracleConnection connection, OracleTransaction transaction, string key, string value, double score)
    {
        OracleSql.ExecuteUpsert(
            connection,
            $@"MERGE INTO {_storage.GetTableName("SET")} s
               USING (SELECT :pKey AS KEY_NAME, :pValue AS VALUE FROM DUAL) src
               ON (s.KEY_NAME = src.KEY_NAME AND s.VALUE = src.VALUE)
               WHEN MATCHED THEN UPDATE SET s.SCORE = :pScore
               WHEN NOT MATCHED THEN INSERT (ID, KEY_NAME, VALUE, SCORE, EXPIRE_AT)
                 VALUES ({_storage.GetTableName("SET_SEQ")}.NEXTVAL, :pKey, :pValue, :pScore, NULL)",
            new { pKey = key, pValue = value, pScore = score },
            transaction,
            _commandTimeout);
    }

    /// <summary>
    /// Serializes state data to JSON with Hangfire's internal settings (as Hangfire.SqlServer; upstream used the
    /// user's settings, which differ when an application customizes them).
    /// </summary>
    private static string? SerializeStateData(IState state)
    {
        var data = state.SerializeData();
        return data.Count > 0 ? SerializationHelper.Serialize(data) : null;
    }

    /// <summary>Parses a job id and records it for <see cref="LockJobRows"/>.</summary>
    private long TouchJob(string jobId)
    {
        var id = OracleSql.ParseJobId(jobId);
        _jobIds.Add(id);
        return id;
    }

    /// <summary>
    /// Fork extension (README "Hangfire 1.8 features added", for BB.Jobs' run history, PR 9 review finding 7): queues a
    /// command of the caller that runs in the commit's database transaction, after the commands queued before it, with
    /// the JOB row of <paramref name="jobId"/> locked like every job the commit touches (so it sees that job's committed
    /// state and no other state change of the job can commit meanwhile). If it throws, nothing of the transaction is
    /// applied. A commit that is run again (deadlock) runs it again: it must be repeatable.
    /// </summary>
    /// <param name="jobId">The job the command belongs to (its row is locked first).</param>
    /// <param name="description">For the trace log.</param>
    /// <param name="execute">The command; <see cref="OracleCommitContext"/> holds the connection and the transaction.</param>
    public void AddCommand(string jobId, string description, Action<OracleCommitContext> execute)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        ArgumentNullException.ThrowIfNull(execute);
        TouchJob(jobId);
        QueueCommand(description ?? "Command", (connection, transaction) => execute(new OracleCommitContext(this, connection, transaction)));
    }

    /// <summary>Writes a set item at once in a running commit (<see cref="OracleCommitContext.AddToSet"/>).</summary>
    internal void AddToSetNow(OracleConnection connection, OracleTransaction transaction, string key, string value, double score)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        UpsertSetValue(connection, transaction, key, value, score);
    }

    /// <summary>
    /// Queues a command for execution during commit.
    /// </summary>
    private void QueueCommand(string description, Action<OracleConnection, OracleTransaction> execute)
    {
        if (_committed)
        {
            throw new InvalidOperationException("The transaction was already committed.");
        }

        _commands.Add(new CommandAction
        {
            Description = description,
            Execute = execute
        });
    }

    private void ReleaseLocks()
    {
        if (_locksReleased)
        {
            return;
        }

        _locksReleased = true;
        foreach (var acquired in _acquiredLocks)
        {
            acquired.Dispose();
        }

        _acquiredLocks.Clear();
    }

    private static void TryRollback(OracleTransaction transaction)
    {
        try
        {
            transaction.Rollback();
        }
        catch (InvalidOperationException)
        {
            // Preserve the exception that caused the rollback.
        }
        catch (OracleException)
        {
            // Preserve the exception that caused the rollback.
        }
    }
}
