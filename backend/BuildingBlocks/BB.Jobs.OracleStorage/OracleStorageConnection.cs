using System.Data;
using System.Globalization;
using Dapper;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.Storage;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core;

/// <summary>
/// Oracle storage connection implementation
/// </summary>
/// <remarks>
/// Fork changes (see README.md), compared with Hangfire.SqlServer 1.8: reentrant distributed locks per connection;
/// every method of <see cref="JobStorageConnection"/> (batched and limited set reads, set membership, database UTC
/// time); job payloads in Hangfire's compact format with the queue; NCLOB binds for long values; non-numeric job ids
/// read as "not found"; lists newest first and set ranges by score; a missing hash is <c>null</c>; heartbeats and
/// server timeouts on the database clock (TTLs on the application clock that wrote EXPIRE_AT, as Hangfire.SqlServer);
/// <see cref="BackgroundServerGoneException"/> for a removed server.
/// </remarks>
public class OracleStorageConnection : JobStorageConnection
{
    private readonly OracleStorage _storage;
    private readonly Dictionary<string, HeldLock> _heldLocks = new(StringComparer.Ordinal);
    private readonly object _locksSync = new();

    /// <inheritdoc/>
    public OracleStorageConnection(OracleStorage storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    internal OracleStorage Storage => _storage;

    private int CommandTimeout => _storage.Options.CommandTimeout;

    /// <inheritdoc/>
    public override IWriteOnlyTransaction CreateWriteTransaction()
    {
        return new OracleWriteOnlyTransaction(this);
    }

    /// <summary>
    /// Acquires a distributed lock. Reentrant on this connection: acquiring a resource this connection already holds
    /// returns at once, and the lock is released when the last handle is disposed (as Hangfire.SqlServer does).
    /// </summary>
    public override IDisposable AcquireDistributedLock(string resource, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(resource))
        {
            throw new ArgumentNullException(nameof(resource));
        }

        lock (_locksSync)
        {
            if (_heldLocks.TryGetValue(resource, out var held))
            {
                held.Count++;
                return new LockHandle(this, resource);
            }
        }

        var acquired = new OracleDistributedLock(_storage, resource, timeout);

        lock (_locksSync)
        {
            _heldLocks[resource] = new HeldLock(acquired);
        }

        return new LockHandle(this, resource);
    }

    /// <summary>Releases every lock still held by this connection.</summary>
    public override void Dispose()
    {
        List<OracleDistributedLock> remaining;
        lock (_locksSync)
        {
            remaining = _heldLocks.Values.Select(held => held.Lock).ToList();
            _heldLocks.Clear();
        }

        foreach (var held in remaining)
        {
            held.Dispose();
        }

        base.Dispose();
    }

    /// <inheritdoc/>
    public override IFetchedJob FetchNextJob(string[] queues, CancellationToken cancellationToken)
    {
        if (queues == null || queues.Length == 0)
        {
            throw new ArgumentNullException(nameof(queues));
        }

        var queue = _storage.QueueProviders.DefaultProvider.GetQueue();
        IFetchedJob? fetchedJob = null;
        var retryAttempt = 0;

        // Polls until a job is fetched or the token is cancelled; QueuePollInterval throttles the attempts.
        while (fetchedJob == null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                fetchedJob = queue.Dequeue(queues, cancellationToken);
                retryAttempt = 0;
            }
            catch (OracleException ex)
                when (OracleErrorCodes.IsTransientError(ex.Number) && retryAttempt < _storage.Options.MaxRetryAttempts)
            {
                retryAttempt++;
                var retryDelay = TimeSpan.FromMilliseconds(
                    _storage.Options.RetryDelay.TotalMilliseconds * Math.Pow(2, retryAttempt - 1));
                cancellationToken.WaitHandle.WaitOne(retryDelay);
                continue;
            }

            if (fetchedJob == null)
            {
                cancellationToken.WaitHandle.WaitOne(_storage.Options.QueuePollInterval);
            }
        }

        return fetchedJob;
    }

    /// <inheritdoc/>
    public override string CreateExpiredJob(Job job, IDictionary<string, string?> parameters, DateTime createdAt, TimeSpan expireIn)
    {
        ArgumentNullException.ThrowIfNull(job);

        using var connection = _storage.CreateAndOpenConnection();
        using var transaction = connection.BeginTransaction(_storage.Options.TransactionIsolationLevel);

        try
        {
            var jobId = NextJobId(connection, transaction);
            InsertJob(_storage, connection, transaction, jobId, job, parameters, createdAt, expireIn, _storage.TransactionCommandTimeout);
            transaction.Commit();
            return jobId.ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            TryRollback(transaction);
            throw;
        }
    }

    /// <inheritdoc/>
    public override JobData? GetJobData(string jobId)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        if (!OracleSql.TryParseJobId(jobId, out var id))
        {
            return null;
        }

        using var connection = _storage.CreateAndOpenConnection();

        var jobData = connection.QuerySingleOrDefault<JobRow>(
            $@"SELECT INVOCATION_DATA AS InvocationData, ARGUMENTS AS Arguments, STATE_NAME AS StateName, CREATED_AT AS CreatedAt
               FROM {_storage.GetTableName("JOB")}
               WHERE ID = :pId",
            new { pId = id },
            commandTimeout: CommandTimeout);

        if (jobData == null)
        {
            return null;
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var parameter in connection.Query<ParameterRow>(
            $@"SELECT NAME AS Name, VALUE AS Value FROM {_storage.GetTableName("JOB_PARAMETER")} WHERE JOB_ID = :pId",
            new { pId = id },
            commandTimeout: CommandTimeout))
        {
            parameters[parameter.Name] = parameter.Value!;
        }

        var invocationData = DeserializeInvocationData(jobData.InvocationData, jobData.Arguments);

        Job? job = null;
        JobLoadException? loadException = null;

        try
        {
            job = invocationData.DeserializeJob();
        }
        catch (JobLoadException ex)
        {
            loadException = ex;
        }

        return new JobData
        {
            Job = job,
            InvocationData = invocationData,
            State = jobData.StateName,
            CreatedAt = OracleSql.AsUtc(jobData.CreatedAt),
            LoadException = loadException,
            ParametersSnapshot = parameters
        };
    }

    /// <inheritdoc/>
    public override StateData? GetStateData(string jobId)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        if (!OracleSql.TryParseJobId(jobId, out var id))
        {
            return null;
        }

        using var connection = _storage.CreateAndOpenConnection();

        var stateData = connection.QuerySingleOrDefault<StateRow>(
            $@"SELECT s.NAME AS Name, s.REASON AS Reason, s.DATA AS Data
               FROM {_storage.GetTableName("JOB_STATE")} s
               INNER JOIN {_storage.GetTableName("JOB")} j ON j.STATE_ID = s.ID AND j.ID = s.JOB_ID
               WHERE j.ID = :pId",
            new { pId = id },
            commandTimeout: CommandTimeout);

        if (stateData == null)
        {
            return null;
        }

        return new StateData
        {
            Name = stateData.Name,
            Reason = stateData.Reason,
            Data = DeserializeStateData(stateData.Data)
        };
    }

    /// <inheritdoc/>
    public override void SetJobParameter(string id, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(name);

        using var connection = _storage.CreateAndOpenConnection();
        UpsertJobParameter(_storage, connection, null, OracleSql.ParseJobId(id), name, value, CommandTimeout);
    }

    /// <inheritdoc/>
    public override string? GetJobParameter(string id, string name)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(name);
        if (!OracleSql.TryParseJobId(id, out var jobId))
        {
            return null;
        }

        using var connection = _storage.CreateAndOpenConnection();

        return connection.ExecuteScalar<string?>(
            $@"SELECT VALUE FROM {_storage.GetTableName("JOB_PARAMETER")}
               WHERE JOB_ID = :pJobId AND NAME = :pName",
            new { pJobId = jobId, pName = name },
            commandTimeout: CommandTimeout);
    }

    /// <inheritdoc/>
    public override HashSet<string> GetAllItemsFromSet(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        var result = connection.Query<string>(
            $@"SELECT VALUE FROM {_storage.GetTableName("SET")}
               WHERE KEY_NAME = :pKey",
            new { pKey = key },
            commandTimeout: CommandTimeout);

        return new HashSet<string>(result, StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public override string? GetFirstByLowestScoreFromSet(string key, double fromScore, double toScore)
    {
        return GetFirstByLowestScoreFromSet(key, fromScore, toScore, 1).FirstOrDefault();
    }

    /// <summary>
    /// Up to <paramref name="count"/> values with the lowest scores between the bounds (inclusive), lowest first.
    /// </summary>
    public override List<string> GetFirstByLowestScoreFromSet(string key, double fromScore, double toScore, int count)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (count <= 0)
        {
            throw new ArgumentException("The value must be a positive number", nameof(count));
        }

        if (toScore < fromScore)
        {
            throw new ArgumentException("The `toScore` value must be higher or equal to the `fromScore` value.", nameof(toScore));
        }

        using var connection = _storage.CreateAndOpenConnection();

        // J1 bug: upstream bound :from and :to, Oracle reserved words (ORA-01745 on every call).
        return connection.Query<string>(
            $@"SELECT VALUE FROM {_storage.GetTableName("SET")}
               WHERE KEY_NAME = :pKey AND SCORE BETWEEN :pFromScore AND :pToScore
               ORDER BY SCORE, ID
               FETCH FIRST :pCount ROWS ONLY",
            new { pKey = key, pFromScore = fromScore, pToScore = toScore, pCount = count },
            commandTimeout: CommandTimeout).ToList();
    }

    /// <inheritdoc/>
    public override long GetCounter(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        var result = connection.ExecuteScalar<long?>(
            $@"SELECT SUM(VALUE) FROM (
                 SELECT VALUE FROM {_storage.GetTableName("COUNTER")} WHERE KEY_NAME = :pKey
                 UNION ALL
                 SELECT VALUE FROM {_storage.GetTableName("AGGREGATED_COUNTER")} WHERE KEY_NAME = :pKey
               )",
            new { pKey = key },
            commandTimeout: CommandTimeout);

        return result ?? 0;
    }

    /// <inheritdoc/>
    public override long GetSetCount(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        return connection.ExecuteScalar<long>(
            $@"SELECT COUNT(*) FROM {_storage.GetTableName("SET")}
               WHERE KEY_NAME = :pKey",
            new { pKey = key },
            commandTimeout: CommandTimeout);
    }

    /// <summary>
    /// The number of values in all of <paramref name="keys"/> together, counting at most <paramref name="limit"/>.
    /// </summary>
    public override long GetSetCount(IEnumerable<string> keys, int limit)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        var keyArray = keys.ToArray();
        if (keyArray.Length == 0 || limit == 0)
        {
            return 0;
        }

        var parameters = new DynamicParameters();
        parameters.Add("pLimit", limit);
        var keyList = AddList(parameters, "pKey", keyArray);

        using var connection = _storage.CreateAndOpenConnection();

        return connection.ExecuteScalar<long>(
            $@"SELECT COUNT(*) FROM (
                 SELECT 1 FROM {_storage.GetTableName("SET")}
                 WHERE KEY_NAME IN ({keyList})
                 FETCH FIRST :pLimit ROWS ONLY
               )",
            parameters,
            commandTimeout: CommandTimeout);
    }

    /// <inheritdoc/>
    public override bool GetSetContains(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        using var connection = _storage.CreateAndOpenConnection();

        return connection.ExecuteScalar<int>(
            $@"SELECT COUNT(*) FROM {_storage.GetTableName("SET")}
               WHERE KEY_NAME = :pKey AND VALUE = :pValue",
            new { pKey = key, pValue = value },
            commandTimeout: CommandTimeout) > 0;
    }

    /// <summary>
    /// Values ranked by score (lowest first, then insertion order), from <paramref name="startingFrom"/> to
    /// <paramref name="endingAt"/> inclusive, zero-based. Upstream ranked by insertion order only.
    /// </summary>
    public override List<string> GetRangeFromSet(string key, int startingFrom, int endingAt)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        var result = connection.Query<string>(
            $@"SELECT VALUE FROM (
                 SELECT VALUE, ROW_NUMBER() OVER (ORDER BY SCORE, ID) AS RN
                 FROM {_storage.GetTableName("SET")}
                 WHERE KEY_NAME = :pKey
               )
               WHERE RN BETWEEN :pStartRow AND :pEndRow
               ORDER BY RN",
            new { pKey = key, pStartRow = startingFrom + 1, pEndRow = endingAt + 1 },
            commandTimeout: CommandTimeout);

        return result.ToList();
    }

    /// <inheritdoc/>
    public override TimeSpan GetSetTtl(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return GetTtl("SET", key);
    }

    /// <inheritdoc/>
    public override long GetHashCount(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        return connection.ExecuteScalar<long>(
            $@"SELECT COUNT(*) FROM {_storage.GetTableName("HASH")}
               WHERE KEY_NAME = :pKey",
            new { pKey = key },
            commandTimeout: CommandTimeout);
    }

    /// <inheritdoc/>
    public override TimeSpan GetHashTtl(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return GetTtl("HASH", key);
    }

    /// <inheritdoc/>
    public override string? GetValueFromHash(string key, string name)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(name);

        using var connection = _storage.CreateAndOpenConnection();

        return connection.ExecuteScalar<string?>(
            $@"SELECT VALUE FROM {_storage.GetTableName("HASH")}
               WHERE KEY_NAME = :pKey AND FIELD = :pField",
            new { pKey = key, pField = name },
            commandTimeout: CommandTimeout);
    }

    /// <inheritdoc/>
    public override long GetListCount(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        return connection.ExecuteScalar<long>(
            $@"SELECT COUNT(*) FROM {_storage.GetTableName("LIST")}
               WHERE KEY_NAME = :pKey",
            new { pKey = key },
            commandTimeout: CommandTimeout);
    }

    /// <inheritdoc/>
    public override TimeSpan GetListTtl(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return GetTtl("LIST", key);
    }

    /// <summary>
    /// List items newest first (the last inserted is index 0), as Hangfire.SqlServer; upstream returned oldest first.
    /// </summary>
    public override List<string> GetRangeFromList(string key, int startingFrom, int endingAt)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        var result = connection.Query<string>(
            $@"SELECT VALUE FROM (
                 SELECT VALUE, ROW_NUMBER() OVER (ORDER BY ID DESC) AS RN
                 FROM {_storage.GetTableName("LIST")}
                 WHERE KEY_NAME = :pKey
               )
               WHERE RN BETWEEN :pStartRow AND :pEndRow
               ORDER BY RN",
            new { pKey = key, pStartRow = startingFrom + 1, pEndRow = endingAt + 1 },
            commandTimeout: CommandTimeout);

        return result.ToList();
    }

    /// <summary>All list items, newest first.</summary>
    public override List<string> GetAllItemsFromList(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        var result = connection.Query<string>(
            $@"SELECT VALUE FROM {_storage.GetTableName("LIST")}
               WHERE KEY_NAME = :pKey
               ORDER BY ID DESC",
            new { pKey = key },
            commandTimeout: CommandTimeout);

        return result.ToList();
    }

    /// <summary>
    /// All fields of a hash, or <c>null</c> when the hash does not exist (Hangfire relies on it: a missing recurring
    /// job is a <c>null</c> hash). Upstream returned an empty dictionary.
    /// </summary>
    public override Dictionary<string, string>? GetAllEntriesFromHash(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        using var connection = _storage.CreateAndOpenConnection();

        var result = connection.Query<HashRow>(
            $@"SELECT FIELD AS Field, VALUE AS Value FROM {_storage.GetTableName("HASH")}
               WHERE KEY_NAME = :pKey",
            new { pKey = key },
            commandTimeout: CommandTimeout)
            .ToDictionary(x => x.Field, x => x.Value!, StringComparer.Ordinal);

        return result.Count != 0 ? result : null;
    }

    /// <inheritdoc/>
    public override void SetRangeInHash(string key, IEnumerable<KeyValuePair<string, string>> keyValuePairs)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(keyValuePairs);

        using var connection = _storage.CreateAndOpenConnection();
        using var transaction = connection.BeginTransaction(_storage.Options.TransactionIsolationLevel);

        try
        {
            foreach (var pair in keyValuePairs)
            {
                UpsertHashField(_storage, connection, transaction, key, pair.Key, pair.Value, _storage.TransactionCommandTimeout);
            }

            transaction.Commit();
        }
        catch
        {
            TryRollback(transaction);
            throw;
        }
    }

    /// <inheritdoc/>
    public override void AnnounceServer(string serverId, ServerContext context)
    {
        ArgumentNullException.ThrowIfNull(serverId);
        ArgumentNullException.ThrowIfNull(context);

        var data = SerializationHelper.Serialize(new ServerData
        {
            WorkerCount = context.WorkerCount,
            Queues = context.Queues,
            StartedAt = DateTime.UtcNow
        });

        using var connection = _storage.CreateAndOpenConnection();

        OracleSql.ExecuteUpsert(
            connection,
            $@"MERGE INTO {_storage.GetTableName("SERVER")} s
               USING (SELECT :pId AS ID FROM DUAL) src
               ON (s.ID = src.ID)
               WHEN MATCHED THEN UPDATE SET s.DATA = :pData, s.LAST_HEARTBEAT = {OracleSql.UtcNow}
               WHEN NOT MATCHED THEN INSERT (ID, DATA, LAST_HEARTBEAT)
                 VALUES (:pId, :pData, {OracleSql.UtcNow})",
            new { pId = serverId, pData = OracleSql.NClob(data) },
            null,
            CommandTimeout);
    }

    /// <inheritdoc/>
    public override void RemoveServer(string serverId)
    {
        ArgumentNullException.ThrowIfNull(serverId);

        using var connection = _storage.CreateAndOpenConnection();

        connection.Execute(
            $@"DELETE FROM {_storage.GetTableName("SERVER")}
               WHERE ID = :pId",
            new { pId = serverId },
            commandTimeout: CommandTimeout);
    }

    /// <summary>
    /// Records a heartbeat on the database clock. Throws <see cref="BackgroundServerGoneException"/> when the server
    /// was removed (for example as timed out), so that Hangfire announces it again; upstream ignored it.
    /// </summary>
    public override void Heartbeat(string serverId)
    {
        ArgumentNullException.ThrowIfNull(serverId);

        using var connection = _storage.CreateAndOpenConnection();

        var affected = connection.Execute(
            $@"UPDATE {_storage.GetTableName("SERVER")}
               SET LAST_HEARTBEAT = {OracleSql.UtcNow}
               WHERE ID = :pId",
            new { pId = serverId },
            commandTimeout: CommandTimeout);

        if (affected == 0)
        {
            throw new BackgroundServerGoneException();
        }
    }

    /// <inheritdoc/>
    public override int RemoveTimedOutServers(TimeSpan timeOut)
    {
        if (timeOut.Duration() != timeOut)
        {
            throw new ArgumentException("The `timeOut` value must be positive.", nameof(timeOut));
        }

        using var connection = _storage.CreateAndOpenConnection();

        return connection.Execute(
            $@"DELETE FROM {_storage.GetTableName("SERVER")}
               WHERE LAST_HEARTBEAT < {OracleSql.UtcNow} - {OracleSql.Seconds("pTimeout")}",
            new { pTimeout = timeOut.TotalSeconds },
            commandTimeout: CommandTimeout);
    }

    /// <summary>The database's current UTC time (Hangfire's schedulers use it instead of the local clock).</summary>
    public override DateTime GetUtcDateTime()
    {
        using var connection = _storage.CreateAndOpenConnection();
        return OracleSql.AsUtc(connection.ExecuteScalar<DateTime>(
            $"SELECT {OracleSql.UtcNow} FROM DUAL",
            commandTimeout: CommandTimeout));
    }

    internal static long NextJobId(OracleConnection connection, IDbTransaction? transaction, OracleStorage storage, int commandTimeout)
    {
        return connection.ExecuteScalar<long>(
            $"SELECT {storage.GetTableName("JOB_SEQ")}.NEXTVAL FROM DUAL",
            transaction: transaction,
            commandTimeout: commandTimeout);
    }

    internal static void InsertJob(
        OracleStorage storage,
        IDbConnection connection,
        IDbTransaction transaction,
        long jobId,
        Job job,
        IDictionary<string, string?>? parameters,
        DateTime createdAt,
        TimeSpan expireIn,
        int commandTimeout)
    {
        var invocationData = InvocationData.SerializeJob(job);
        var payload = invocationData.SerializePayload(excludeArguments: true);

        connection.Execute(
            $@"INSERT INTO {storage.GetTableName("JOB")} (ID, INVOCATION_DATA, ARGUMENTS, CREATED_AT, EXPIRE_AT)
               VALUES (:pId, :pInvocationData, :pArguments, :pCreatedAt, :pExpireAt)",
            new
            {
                pId = jobId,
                pInvocationData = OracleSql.NClob(payload),
                pArguments = OracleSql.NClob(invocationData.Arguments ?? string.Empty),
                pCreatedAt = createdAt,
                pExpireAt = createdAt.Add(expireIn)
            },
            transaction: transaction,
            commandTimeout: commandTimeout);

        if (parameters == null)
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            connection.Execute(
                $@"INSERT INTO {storage.GetTableName("JOB_PARAMETER")} (ID, JOB_ID, NAME, VALUE)
                   VALUES ({storage.GetTableName("JOB_PARAMETER_SEQ")}.NEXTVAL, :pJobId, :pName, :pValue)",
                new { pJobId = jobId, pName = parameter.Key, pValue = OracleSql.NClob(parameter.Value) },
                transaction: transaction,
                commandTimeout: commandTimeout);
        }
    }

    internal static void UpsertJobParameter(
        OracleStorage storage,
        IDbConnection connection,
        IDbTransaction? transaction,
        long jobId,
        string name,
        string? value,
        int commandTimeout)
    {
        OracleSql.ExecuteUpsert(
            connection,
            $@"MERGE INTO {storage.GetTableName("JOB_PARAMETER")} jp
               USING (SELECT :pJobId AS JOB_ID, :pName AS NAME FROM DUAL) src
               ON (jp.JOB_ID = src.JOB_ID AND jp.NAME = src.NAME)
               WHEN MATCHED THEN UPDATE SET jp.VALUE = :pValue
               WHEN NOT MATCHED THEN INSERT (ID, JOB_ID, NAME, VALUE)
                 VALUES ({storage.GetTableName("JOB_PARAMETER_SEQ")}.NEXTVAL, :pJobId, :pName, :pValue)",
            new { pJobId = jobId, pName = name, pValue = OracleSql.NClob(value) },
            transaction,
            commandTimeout);
    }

    internal static void UpsertHashField(
        OracleStorage storage,
        IDbConnection connection,
        IDbTransaction? transaction,
        string key,
        string field,
        string? value,
        int commandTimeout)
    {
        OracleSql.ExecuteUpsert(
            connection,
            $@"MERGE INTO {storage.GetTableName("HASH")} h
               USING (SELECT :pKey AS KEY_NAME, :pField AS FIELD FROM DUAL) src
               ON (h.KEY_NAME = src.KEY_NAME AND h.FIELD = src.FIELD)
               WHEN MATCHED THEN UPDATE SET h.VALUE = :pValue
               WHEN NOT MATCHED THEN INSERT (ID, KEY_NAME, FIELD, VALUE, EXPIRE_AT)
                 VALUES ({storage.GetTableName("HASH_SEQ")}.NEXTVAL, :pKey, :pField, :pValue, NULL)",
            new { pKey = key, pField = field, pValue = OracleSql.NClob(value) },
            transaction,
            commandTimeout);
    }

    /// <summary>
    /// Reads a payload written by this fork (compact, arguments in their own column) or by upstream (the whole
    /// <see cref="InvocationData"/> as JSON, arguments included).
    /// </summary>
    internal static InvocationData DeserializeInvocationData(string payload, string? arguments)
    {
        var invocationData = InvocationData.DeserializePayload(payload);
        if (!string.IsNullOrEmpty(arguments))
        {
            invocationData.Arguments = arguments;
        }

        return invocationData;
    }

    internal static Dictionary<string, string> DeserializeStateData(string? data)
    {
        var deserialized = string.IsNullOrEmpty(data)
            ? null
            : SerializationHelper.Deserialize<Dictionary<string, string>>(data);
        return deserialized != null
            ? new Dictionary<string, string>(deserialized, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    internal static string AddList(DynamicParameters parameters, string prefix, IReadOnlyList<string> values)
    {
        var names = new string[values.Count];
        for (var index = 0; index < values.Count; index++)
        {
            names[index] = $":{prefix}{index}";
            parameters.Add($"{prefix}{index}", values[index]);
        }

        return string.Join(", ", names);
    }

    private long NextJobId(OracleConnection connection, IDbTransaction transaction)
    {
        return NextJobId(connection, transaction, _storage, _storage.TransactionCommandTimeout);
    }

    private TimeSpan GetTtl(string table, string key)
    {
        using var connection = _storage.CreateAndOpenConnection();

        // EXPIRE_AT is written from the application's UTC clock (as Hangfire.SqlServer), so it is compared with it.
        var expireAt = connection.ExecuteScalar<DateTime?>(
            $@"SELECT MIN(EXPIRE_AT) FROM {_storage.GetTableName(table)}
               WHERE KEY_NAME = :pKey",
            new { pKey = key },
            commandTimeout: CommandTimeout);

        return expireAt.HasValue ? expireAt.Value - DateTime.UtcNow : TimeSpan.FromSeconds(-1);
    }

    private void ReleaseLock(string resource)
    {
        OracleDistributedLock? toDispose = null;
        lock (_locksSync)
        {
            if (_heldLocks.TryGetValue(resource, out var held))
            {
                held.Count--;
                if (held.Count == 0)
                {
                    _heldLocks.Remove(resource);
                    toDispose = held.Lock;
                }
            }
        }

        toDispose?.Dispose();
    }

    private static void TryRollback(IDbTransaction transaction)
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

    private sealed class HeldLock
    {
        public HeldLock(OracleDistributedLock acquired)
        {
            Lock = acquired;
            Count = 1;
        }

        public OracleDistributedLock Lock { get; }

        public int Count { get; set; }
    }

    private sealed class LockHandle : IDisposable
    {
        private readonly OracleStorageConnection _connection;
        private readonly string _resource;
        private int _disposed;

        public LockHandle(OracleStorageConnection connection, string resource)
        {
            _connection = connection;
            _resource = resource;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _connection.ReleaseLock(_resource);
            }
        }
    }

    internal sealed class ServerData
    {
        public int WorkerCount { get; set; }

        public string[]? Queues { get; set; }

        public DateTime? StartedAt { get; set; }
    }

    private sealed class JobRow
    {
        public string InvocationData { get; set; } = string.Empty;

        public string? Arguments { get; set; }

        public string? StateName { get; set; }

        public DateTime CreatedAt { get; set; }
    }

    private sealed class ParameterRow
    {
        public string Name { get; set; } = string.Empty;

        public string? Value { get; set; }
    }

    private sealed class StateRow
    {
        public string Name { get; set; } = string.Empty;

        public string? Reason { get; set; }

        public string? Data { get; set; }
    }

    private sealed class HashRow
    {
        public string Field { get; set; } = string.Empty;

        public string? Value { get; set; }
    }
}
