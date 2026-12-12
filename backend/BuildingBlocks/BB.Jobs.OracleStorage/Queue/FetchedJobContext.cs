using Hangfire.Logging;
using Hangfire.Storage;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core.Queue;

/// <summary>
/// Represents a job that has been fetched from the queue and is being processed.
/// Manages the lifecycle of the fetched job including completion and requeuing.
/// </summary>
/// <remarks>
/// Fork changes (see README.md): the sliding renewal writes the database clock; a lost fetch (another server took
/// the job after the invisibility timeout) is logged once; the job can be acknowledged inside a write transaction
/// (<see cref="JobStorageFeatures.Transaction.RemoveFromQueue"/>), after which disposal no longer requeues it.
/// </remarks>
internal sealed class FetchedJobContext : IFetchedJob
{
    private static readonly ILog _logger = LogProvider.GetLogger(typeof(FetchedJobContext));
    private readonly OracleStorage _storage;
    private readonly Timer _heartbeat;
    private readonly object _syncRoot = new();
    private bool _disposed;
    private bool _removedFromQueue;
    private bool _requeued;
    private bool _lostReported;
    private bool _renewalSuspended;

    /// <summary>
    /// Gets the ID of the fetched job.
    /// </summary>
    public string JobId { get; }

    /// <summary>
    /// Gets the name of the queue this job was fetched from.
    /// </summary>
    public string Queue { get; }

    /// <summary>The <c>JOB_QUEUE.ID</c> row this fetch owns.</summary>
    internal long QueueId { get; }

    /// <summary>The token written to <c>JOB_QUEUE.FETCH_TOKEN</c> by this fetch.</summary>
    internal string FetchToken { get; }

    internal OracleStorage Storage => _storage;

    /// <summary>
    /// True when <see cref="RemoveFromQueue"/> found the queue row gone or taken by another fetch (logged as a warning).
    /// Never set by Hangfire's second call after a transactional acknowledge.
    /// </summary>
    internal bool LostOnRemove { get; private set; }

    public FetchedJobContext(
        OracleStorage storage,
        long queueId,
        long jobId,
        string queue,
        string fetchToken)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        QueueId = queueId;
        FetchToken = fetchToken ?? throw new ArgumentNullException(nameof(fetchToken));
        JobId = jobId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Queue = queue ?? throw new ArgumentNullException(nameof(queue));
        var interval = storage.Options.SlidingInvisibilityTimeout;
        _heartbeat = new Timer(ExtendInvisibility, null, interval, interval);
    }

    /// <summary>
    /// Removes the job from the queue after successful processing.
    /// </summary>
    public void RemoveFromQueue()
    {
        lock (_syncRoot)
        {
            ThrowIfDisposed();

            // Hangfire 1.8's worker always calls this after the state change, also when that change's transaction
            // already removed the row (transactional acknowledge): nothing is left to do, and the fetch was not lost.
            if (_removedFromQueue)
            {
                return;
            }

            using var connection = _storage.CreateAndOpenConnection();
            var queueTableName = _storage.GetTableName("JOB_QUEUE");

            var deleteSql = $@"
                DELETE FROM {queueTableName}
                WHERE ID = :pQueueId AND FETCH_TOKEN = :pFetchToken";

            var affected = connection.ExecuteNonQuery(deleteSql, _storage.Options.CommandTimeout, cmd =>
            {
                cmd.Parameters.Add(new OracleParameter("pQueueId", QueueId));
                cmd.Parameters.Add(new OracleParameter("pFetchToken", FetchToken));
            });

            _removedFromQueue = true;
            if (affected != 1)
            {
                LostOnRemove = true;
                _logger.WarnFormat("Job {0} was no longer owned by this fetch when it was removed from the queue.", JobId);
            }
        }
    }

    /// <summary>
    /// Returns the job to the queue for another worker to process.
    /// </summary>
    public void Requeue()
    {
        lock (_syncRoot)
        {
            ThrowIfDisposed();

            _requeued = RequeueCore();
        }
    }

    /// <summary>
    /// Called by <see cref="OracleWriteOnlyTransaction"/> just before a commit that deletes this fetch's queue row:
    /// a renewal would only wait for that commit and then report the fetch as lost.
    /// </summary>
    internal void SuspendRenewal(bool suspended)
    {
        lock (_syncRoot)
        {
            _renewalSuspended = suspended;
        }
    }

    /// <summary>
    /// Called by <see cref="OracleWriteOnlyTransaction"/> once a commit deleted this fetch's queue row.
    /// </summary>
    internal void MarkRemovedByTransaction()
    {
        lock (_syncRoot)
        {
            _removedFromQueue = true;
        }
    }

    private bool RequeueCore()
    {
        using var connection = _storage.CreateAndOpenConnection();
        var queueTableName = _storage.GetTableName("JOB_QUEUE");
        var updateSql = $@"
            UPDATE {queueTableName}
            SET FETCHED_AT = NULL, FETCH_TOKEN = NULL
            WHERE ID = :pQueueId AND FETCH_TOKEN = :pFetchToken";

        return connection.ExecuteNonQuery(updateSql, _storage.Options.CommandTimeout, cmd =>
        {
            cmd.Parameters.Add(new OracleParameter("pQueueId", QueueId));
            cmd.Parameters.Add(new OracleParameter("pFetchToken", FetchToken));
        }) == 1;
    }

    /// <summary>
    /// Disposes the fetched job context. If the job hasn't been explicitly
    /// removed or requeued, it will be automatically requeued.
    /// </summary>
    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _heartbeat.Dispose();

            if (!_removedFromQueue && !_requeued)
            {
                try
                {
                    _requeued = RequeueCore();
                }
                catch (Exception ex) when (ex is OracleException or TimeoutException or InvalidOperationException)
                {
                    _logger.WarnFormat("Could not requeue job {0} during disposal: {1}", JobId, ex.Message);
                }
            }

            _disposed = true;
        }
    }

    private void ExtendInvisibility(object? state)
    {
        lock (_syncRoot)
        {
            if (_disposed || _removedFromQueue || _requeued || _renewalSuspended)
            {
                return;
            }

            try
            {
                using var connection = _storage.CreateAndOpenConnection();
                var affected = connection.ExecuteNonQuery(
                    $@"UPDATE {_storage.GetTableName("JOB_QUEUE")}
                       SET FETCHED_AT = {OracleSql.UtcNow}
                       WHERE ID = :pQueueId AND FETCH_TOKEN = :pFetchToken",
                    _storage.Options.CommandTimeout,
                    command =>
                    {
                        command.Parameters.Add(new OracleParameter("pQueueId", QueueId));
                        command.Parameters.Add(new OracleParameter("pFetchToken", FetchToken));
                    });

                if (affected == 0 && !_lostReported)
                {
                    _lostReported = true;
                    _logger.WarnFormat(
                        "Job {0}: this fetch was lost (the invisibility timeout passed or the job was removed); another server may run it again.",
                        JobId);
                }
            }
            catch (Exception ex) when (ex is OracleException or TimeoutException or InvalidOperationException)
            {
                _logger.WarnFormat("Could not extend invisibility for job {0}: {1}", JobId, ex.Message);
            }
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}

/// <summary>
/// Extension methods for OracleConnection to simplify command execution.
/// </summary>
internal static class OracleConnectionExtensions
{
    public static int ExecuteNonQuery(
        this OracleConnection connection,
        string sql,
        int commandTimeout,
        Action<OracleCommand>? configure = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = commandTimeout;
        command.BindByName = true;
        configure?.Invoke(command);
        return command.ExecuteNonQuery();
    }
}
