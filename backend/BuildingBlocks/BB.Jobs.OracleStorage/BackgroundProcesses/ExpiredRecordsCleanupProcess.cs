using Dapper;
using Hangfire.Logging;
using Hangfire.Server;
using Hangfire.Storage;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core.BackgroundProcesses;

/// <summary>
/// Background process that removes expired records from all Hangfire tables (Hangfire.SqlServer's expiration
/// manager).
/// </summary>
/// <remarks>
/// Fork changes (see README.md): a Hangfire 1.8 storage-wide <see cref="IBackgroundProcess"/>; runs under
/// <c>locks:expirationmanager</c> and skips quietly (debug log) when another server holds it — upstream logged a
/// warning on every busy run; expired jobs are deleted with their queue rows (states and parameters cascade);
/// expired distributed-lock rows (owners that crashed) are removed; EXPIRE_AT is compared with the application's
/// UTC clock, which wrote it; each batch is its own short statement. A batch of jobs locks the JOB rows it deletes
/// (<c>FOR UPDATE SKIP LOCKED</c>, rechecking EXPIRE_AT) before it touches their queue rows, in the lock order of
/// <see cref="OracleWriteOnlyTransaction"/>, so a retry that persists and requeues a job between the selection and the
/// delete keeps its queue row (PR 9 review finding 4).
/// </remarks>
#pragma warning disable CS0618 // IServerComponent is obsolete but kept for Hangfire before 1.8
internal sealed class ExpiredRecordsCleanupProcess : IBackgroundProcess, IServerComponent
#pragma warning restore CS0618
{
    internal const string LockResource = "locks:expirationmanager";

    private static readonly ILog _logger = LogProvider.GetLogger(typeof(ExpiredRecordsCleanupProcess));
    private static readonly TimeSpan _lockTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _delayBetweenBatches = TimeSpan.FromMilliseconds(200);

    /// <summary>Tables that carry their own EXPIRE_AT, in cleanup order.</summary>
    private static readonly string[] _keyTables = { "AGGREGATED_COUNTER", "COUNTER", "LIST", "SET", "HASH" };

    private readonly OracleStorage _storage;
    private readonly TimeSpan _cleanupInterval;
    private readonly int _batchSize;

    /// <summary>
    /// Tests only: called inside a batch's transaction with <c>"selected"</c> and the candidate ids (nothing locked
    /// yet), then with <c>"locked"</c> and the ids whose JOB rows the batch now holds.
    /// </summary>
    internal Action<string, IReadOnlyList<long>>? BatchHook { get; set; }

    /// <summary>
    /// Creates a new expired records cleanup process.
    /// </summary>
    /// <param name="storage">The Oracle storage instance.</param>
    /// <param name="cleanupInterval">How often to run cleanup.</param>
    /// <param name="batchSize">Maximum records to delete per batch.</param>
    public ExpiredRecordsCleanupProcess(OracleStorage storage, TimeSpan cleanupInterval, int batchSize = 1000)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _cleanupInterval = cleanupInterval;
        _batchSize = Math.Max(1, batchSize);
    }

    /// <inheritdoc />
    public void Execute(BackgroundProcessContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        RunOnce(context.StoppingToken);
        context.Wait(_cleanupInterval);
    }

    /// <summary>Hangfire before 1.8.</summary>
    public void Execute(CancellationToken cancellationToken)
    {
        RunOnce(cancellationToken);
        cancellationToken.WaitHandle.WaitOne(_cleanupInterval);
    }

    /// <summary>
    /// Deletes everything that has expired now. Returns the number of rows deleted (cascaded child rows not
    /// counted), or -1 when another server holds the expiration lock.
    /// </summary>
    internal int RunOnce(CancellationToken cancellationToken)
    {
        _logger.Debug("Removing outdated records...");

        OracleDistributedLock distributedLock;
        try
        {
            distributedLock = new OracleDistributedLock(_storage, LockResource, _lockTimeout);
        }
        catch (DistributedLockTimeoutException)
        {
            _logger.Debug("Another server is removing outdated records; skipping this run.");
            return -1;
        }

        var total = 0;
        using (distributedLock)
        {
            var now = OracleStorage.UtcNow();

            total += DeleteInBatches("JOB", now, cancellationToken, DeleteExpiredJobs);
            foreach (var table in _keyTables)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                total += DeleteInBatches(table, now, cancellationToken, DeleteExpiredKeys);
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                total += DeleteExpiredLocks();
            }
        }

        if (total > 0)
        {
            _logger.DebugFormat("Removed {0} outdated records.", total);
        }

        return total;
    }

    private int DeleteInBatches(
        string table,
        DateTime now,
        CancellationToken cancellationToken,
        Func<OracleConnection, string, DateTime, int> deleteBatch)
    {
        var total = 0;
        int deleted;
        do
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                using var connection = _storage.CreateAndOpenConnection();
                deleted = deleteBatch(connection, table, now);
            }
            catch (OracleException ex)
            {
                _logger.WarnException($"Error removing outdated records from {table}; will retry on the next run.", ex);
                break;
            }

            total += deleted;
            if (deleted >= _batchSize)
            {
                cancellationToken.WaitHandle.WaitOne(_delayBetweenBatches);
            }
        }
        while (deleted >= _batchSize);

        if (total > 0)
        {
            _logger.DebugFormat("Removed {0} outdated records from {1}.", total, table);
        }

        return total;
    }

    /// <summary>
    /// One batch of expired jobs, in one transaction: lock the candidates' JOB rows (skipping rows another
    /// transaction holds, rechecking EXPIRE_AT under the lock), delete their queue rows (no foreign key), then the
    /// jobs (states and parameters cascade).
    /// </summary>
    private int DeleteExpiredJobs(OracleConnection connection, string table, DateTime now)
    {
        using var transaction = connection.BeginTransaction(System.Data.IsolationLevel.ReadCommitted);
        try
        {
            var candidates = connection.Query<long>(
                $@"SELECT ID FROM {_storage.GetTableName("JOB")}
                   WHERE EXPIRE_AT < :pNow
                   FETCH FIRST :pBatchSize ROWS ONLY",
                new { pNow = now, pBatchSize = _batchSize },
                transaction: transaction,
                commandTimeout: _storage.Options.CommandTimeout).ToArray();

            if (candidates.Length == 0)
            {
                transaction.Commit();
                return 0;
            }

            BatchHook?.Invoke("selected", candidates);

            // The shared lock order: JOB rows first. A row a state change holds is skipped (the next run sees it
            // again); a row that changed since the selection is rechecked, so a job a retry persisted is left alone.
            var (candidateList, candidateParameters) = IdList(candidates);
            candidateParameters.Add("pNow", now);
            var ids = connection.Query<long>(
                $@"SELECT ID FROM {_storage.GetTableName("JOB")}
                   WHERE ID IN ({candidateList}) AND EXPIRE_AT < :pNow
                   FOR UPDATE SKIP LOCKED",
                candidateParameters,
                transaction: transaction,
                commandTimeout: _storage.Options.CommandTimeout).ToArray();

            if (ids.Length == 0)
            {
                transaction.Commit();
                return 0;
            }

            BatchHook?.Invoke("locked", ids);

            var (list, parameters) = IdList(ids);
            connection.Execute(
                $"DELETE FROM {_storage.GetTableName("JOB_QUEUE")} WHERE JOB_ID IN ({list})",
                parameters,
                transaction: transaction,
                commandTimeout: _storage.Options.CommandTimeout);

            var deleted = connection.Execute(
                $"DELETE FROM {_storage.GetTableName("JOB")} WHERE ID IN ({list})",
                parameters,
                transaction: transaction,
                commandTimeout: _storage.Options.CommandTimeout);

            transaction.Commit();

            // A full batch of candidates means there may be more; skipped rows alone end the run.
            return candidates.Length >= _batchSize && deleted > 0 ? Math.Max(deleted, _batchSize) : deleted;
        }
        catch
        {
            try
            {
                transaction.Rollback();
            }
            catch (InvalidOperationException)
            {
                // Preserve the original exception.
            }

            throw;
        }
    }

    private static (string List, DynamicParameters Parameters) IdList(IReadOnlyList<long> ids)
    {
        var parameters = new DynamicParameters();
        var names = new string[ids.Count];
        for (var index = 0; index < ids.Count; index++)
        {
            names[index] = $":pId{index}";
            parameters.Add($"pId{index}", ids[index]);
        }

        return (string.Join(", ", names), parameters);
    }

    private int DeleteExpiredKeys(OracleConnection connection, string table, DateTime now)
    {
        return connection.Execute(
            $@"DELETE FROM {_storage.GetTableName(table)}
               WHERE EXPIRE_AT < :pNow AND ROWNUM <= :pBatchSize",
            new { pNow = now, pBatchSize = _batchSize },
            commandTimeout: _storage.Options.CommandTimeout);
    }

    /// <summary>Lock rows whose lease ran out (the owner crashed); leases use the database clock.</summary>
    private int DeleteExpiredLocks()
    {
        try
        {
            using var connection = _storage.CreateAndOpenConnection();
            return connection.Execute(
                $@"DELETE FROM {_storage.GetTableName("DISTRIBUTED_LOCK")}
                   WHERE EXPIRE_AT < {OracleSql.UtcNow}",
                commandTimeout: _storage.Options.CommandTimeout);
        }
        catch (OracleException ex)
        {
            _logger.WarnException("Error removing expired distributed locks; will retry on the next run.", ex);
            return 0;
        }
    }

    /// <inheritdoc />
    public override string ToString() => nameof(ExpiredRecordsCleanupProcess);
}
