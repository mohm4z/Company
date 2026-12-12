using System.Data;
using Hangfire.Logging;
using Hangfire.Server;
using Hangfire.Storage;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core.BackgroundProcesses;

/// <summary>
/// Background process that aggregates individual counter records into summarized counters.
/// This reduces the number of rows in the counter table and improves query performance.
/// </summary>
/// <remarks>
/// Fork changes (see README.md): a Hangfire 1.8 storage-wide <see cref="IBackgroundProcess"/> that waits with the
/// server's stopping token; runs under the distributed lock <c>locks:counters:aggregate</c> so two servers never
/// aggregate at once (upstream could fail with ORA-00001 when two servers inserted the same new key, or deadlock
/// when they updated keys in opposite order); one set-based MERGE per batch instead of one MERGE per row; a busy
/// lock is skipped quietly.
/// </remarks>
#pragma warning disable CS0618 // IServerComponent is obsolete but kept for Hangfire before 1.8
internal sealed class CounterAggregationProcess : IBackgroundProcess, IServerComponent
#pragma warning restore CS0618
{
    internal const string LockResource = "locks:counters:aggregate";

    /// <summary>The ODCINUMBERLIST collection holds at most 32,767 ids.</summary>
    private const int MaxBatchSize = 10_000;

    private static readonly ILog _logger = LogProvider.GetLogger(typeof(CounterAggregationProcess));
    private static readonly TimeSpan _lockTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _delayBetweenBatches = TimeSpan.FromMilliseconds(500);

    private readonly OracleStorage _storage;
    private readonly TimeSpan _aggregationInterval;
    private readonly int _batchSize;

    /// <summary>
    /// Creates a new counter aggregation process.
    /// </summary>
    /// <param name="storage">The Oracle storage instance.</param>
    /// <param name="aggregationInterval">How often to run aggregation.</param>
    /// <param name="batchSize">Maximum records to process per batch.</param>
    public CounterAggregationProcess(OracleStorage storage, TimeSpan aggregationInterval, int batchSize = 1000)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _aggregationInterval = aggregationInterval;
        _batchSize = Math.Clamp(batchSize, 1, MaxBatchSize);
    }

    /// <inheritdoc />
    public void Execute(BackgroundProcessContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        RunOnce(context.StoppingToken);
        context.Wait(_aggregationInterval);
    }

    /// <summary>Hangfire before 1.8.</summary>
    public void Execute(CancellationToken cancellationToken)
    {
        RunOnce(cancellationToken);
        cancellationToken.WaitHandle.WaitOne(_aggregationInterval);
    }

    /// <summary>
    /// Aggregates every counter row present now, in batches. Returns the number of rows aggregated, or -1 when
    /// another server holds the aggregation lock.
    /// </summary>
    internal int RunOnce(CancellationToken cancellationToken)
    {
        _logger.Debug("Aggregating records in the counter table...");

        OracleDistributedLock distributedLock;
        try
        {
            distributedLock = new OracleDistributedLock(_storage, LockResource, _lockTimeout);
        }
        catch (DistributedLockTimeoutException)
        {
            _logger.Debug("Another server is aggregating counters; skipping this run.");
            return -1;
        }

        var total = 0;
        using (distributedLock)
        {
            int aggregated;
            do
            {
                aggregated = ProcessBatch();
                total += aggregated;

                if (aggregated >= _batchSize)
                {
                    cancellationToken.WaitHandle.WaitOne(_delayBetweenBatches);
                }
            }
            while (aggregated >= _batchSize && !cancellationToken.IsCancellationRequested);
        }

        if (total > 0)
        {
            _logger.DebugFormat("Aggregated {0} counter records.", total);
        }

        return total;
    }

    /// <summary>Moves up to one batch of counter rows into the aggregated table in one transaction.</summary>
    internal int ProcessBatch()
    {
        var counterTable = _storage.GetTableName("COUNTER");
        var aggregatedTable = _storage.GetTableName("AGGREGATED_COUNTER");
        var sequence = _storage.GetTableName("AGG_COUNTER_SEQ");

        try
        {
            using var connection = _storage.CreateAndOpenConnection();
            using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.BindByName = true;
            command.CommandTimeout = _storage.Options.CommandTimeout;
            command.CommandText = $@"DECLARE
  CURSOR counter_rows IS
    SELECT ID FROM {counterTable} FOR UPDATE SKIP LOCKED;
  l_ids SYS.ODCINUMBERLIST;
BEGIN
  OPEN counter_rows;
  FETCH counter_rows BULK COLLECT INTO l_ids LIMIT :pBatchSize;
  CLOSE counter_rows;

  IF l_ids.COUNT > 0 THEN
    FOR attempt IN 1 .. 2 LOOP
      BEGIN
        MERGE INTO {aggregatedTable} target
        USING (
          SELECT KEY_NAME, SUM(VALUE) AS VALUE, MAX(EXPIRE_AT) AS EXPIRE_AT
          FROM {counterTable}
          WHERE ID IN (SELECT COLUMN_VALUE FROM TABLE(l_ids))
          GROUP BY KEY_NAME
        ) source
        ON (target.KEY_NAME = source.KEY_NAME)
        WHEN MATCHED THEN UPDATE SET
          target.VALUE = target.VALUE + source.VALUE,
          target.EXPIRE_AT = CASE
            WHEN target.EXPIRE_AT IS NULL THEN source.EXPIRE_AT
            WHEN source.EXPIRE_AT IS NULL THEN target.EXPIRE_AT
            ELSE GREATEST(target.EXPIRE_AT, source.EXPIRE_AT)
          END
        WHEN NOT MATCHED THEN INSERT (ID, KEY_NAME, VALUE, EXPIRE_AT)
          VALUES ({sequence}.NEXTVAL, source.KEY_NAME, source.VALUE, source.EXPIRE_AT);
        EXIT;
      EXCEPTION
        WHEN DUP_VAL_ON_INDEX THEN
          -- A row for a new key was inserted meanwhile; the statement was rolled back, run it again.
          IF attempt = 2 THEN RAISE; END IF;
      END;
    END LOOP;

    DELETE FROM {counterTable} WHERE ID IN (SELECT COLUMN_VALUE FROM TABLE(l_ids));
  END IF;

  :pProcessed := l_ids.COUNT;
END;";
            command.Parameters.Add("pBatchSize", OracleDbType.Int32, _batchSize, ParameterDirection.Input);
            var processed = command.Parameters.Add("pProcessed", OracleDbType.Int32, ParameterDirection.Output);

            try
            {
                command.ExecuteNonQuery();
                transaction.Commit();
            }
            catch
            {
                TryRollback(transaction);
                throw;
            }

            return (int)OracleSql.ToInt64(processed.Value);
        }
        catch (OracleException ex)
        {
            _logger.WarnException("Error during counter aggregation batch; will retry on the next run.", ex);
            return 0;
        }
    }

    /// <inheritdoc />
    public override string ToString() => nameof(CounterAggregationProcess);

    private static void TryRollback(OracleTransaction transaction)
    {
        try
        {
            transaction.Rollback();
        }
        catch (InvalidOperationException)
        {
            // Preserve the original exception.
        }
        catch (OracleException)
        {
            // Preserve the original exception.
        }
    }
}
