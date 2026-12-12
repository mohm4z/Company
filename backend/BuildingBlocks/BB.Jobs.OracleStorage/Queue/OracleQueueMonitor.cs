using Dapper;

namespace Hangfire.Oracle.Core.Queue;

/// <summary>
/// Oracle-specific queue monitoring implementation.
/// Provides visibility into queue status and job counts.
/// </summary>
/// <remarks>
/// Fork changes (see README.md): bind names prefixed with <c>p</c> (<c>:limit</c> and <c>:offset</c> are keywords
/// in Oracle 23ai row-limiting clauses), negative paging arguments rejected, fetched rows ordered by queue row id.
/// </remarks>
internal sealed class OracleQueueMonitor : IQueueMonitor
{
    private readonly OracleStorage _storage;

    public OracleQueueMonitor(OracleStorage storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetAllQueues()
    {
        using var connection = _storage.CreateAndOpenConnection();

        return connection.Query<string>(
            $@"SELECT DISTINCT QUEUE
               FROM {_storage.GetTableName("JOB_QUEUE")}
               ORDER BY QUEUE",
            commandTimeout: _storage.Options.CommandTimeout).ToList();
    }

    /// <inheritdoc />
    public QueueStatistics GetStatistics(string queue)
    {
        if (string.IsNullOrEmpty(queue))
        {
            throw new ArgumentNullException(nameof(queue));
        }

        using var connection = _storage.CreateAndOpenConnection();

        var row = connection.QueryFirstOrDefault(
            $@"SELECT
                 NVL(SUM(CASE WHEN FETCHED_AT IS NULL THEN 1 ELSE 0 END), 0) AS ENQUEUED_COUNT,
                 NVL(SUM(CASE WHEN FETCHED_AT IS NOT NULL THEN 1 ELSE 0 END), 0) AS FETCHED_COUNT
               FROM {_storage.GetTableName("JOB_QUEUE")}
               WHERE QUEUE = :pQueue",
            new { pQueue = queue },
            commandTimeout: _storage.Options.CommandTimeout);

        return row == null
            ? new QueueStatistics(0, 0)
            : new QueueStatistics((int)OracleSql.ToInt64(row.ENQUEUED_COUNT), (int)OracleSql.ToInt64(row.FETCHED_COUNT));
    }

    /// <inheritdoc />
    public IReadOnlyList<long> GetEnqueuedJobIds(string queue, int offset, int limit)
    {
        return GetJobIds(queue, offset, limit, "FETCHED_AT IS NULL");
    }

    /// <inheritdoc />
    public IReadOnlyList<long> GetFetchedJobIds(string queue, int offset, int limit)
    {
        return GetJobIds(queue, offset, limit, "FETCHED_AT IS NOT NULL");
    }

    private List<long> GetJobIds(string queue, int offset, int limit, string condition)
    {
        if (string.IsNullOrEmpty(queue))
        {
            throw new ArgumentNullException(nameof(queue));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        if (limit == 0)
        {
            return new List<long>();
        }

        using var connection = _storage.CreateAndOpenConnection();

        return connection.Query<long>(
            $@"SELECT JOB_ID
               FROM {_storage.GetTableName("JOB_QUEUE")}
               WHERE QUEUE = :pQueue AND {condition}
               ORDER BY ID
               OFFSET :pOffset ROWS FETCH NEXT :pLimit ROWS ONLY",
            new { pQueue = queue, pOffset = offset, pLimit = limit },
            commandTimeout: _storage.Options.CommandTimeout).ToList();
    }
}
