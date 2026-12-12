using BB.Jobs.OracleStorage.Tests.Support;
using Dapper;
using Hangfire.Common;
using Hangfire.Oracle.Core;
using Hangfire.Oracle.Core.BackgroundProcesses;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.OracleStorage.Tests;

using OracleStorage = Hangfire.Oracle.Core.OracleStorage;

/// <summary>The storage-wide processes: the expiration manager and the counter aggregator.</summary>
public sealed class ComponentTests
{
    private static void Commit(OracleStorage storage, Action<JobStorageTransaction> action)
    {
        using var connection = storage.GetConnection();
        using var transaction = (JobStorageTransaction)connection.CreateWriteTransaction();
        action(transaction);
        transaction.Commit();
    }

    private static string CreateJob(OracleStorage storage, TimeSpan expireIn, string? queue = null)
    {
        using var connection = (JobStorageConnection)storage.GetConnection();
        var id = connection.CreateExpiredJob(
            Job.FromExpression(() => TestJobs.Record("component", "v")),
            new Dictionary<string, string?> { ["p"] = "v" },
            DateTime.UtcNow,
            expireIn);
        using var transaction = connection.CreateWriteTransaction();
        transaction.SetJobState(id, new SucceededState(null, 1, 1));
        if (queue != null)
        {
            transaction.AddToQueue(queue, id);
        }

        transaction.Commit();
        return id;
    }

    [OracleFact]
    public void Expiration_manager_removes_expired_rows_of_every_table_and_keeps_the_rest()
    {
        using var scratch = new ScratchStorage(o => o.CleanupBatchSize = 3);
        var storage = scratch.Storage;
        var p = scratch.Prefix;

        var expiredJobs = Enumerable.Range(0, 5).Select(_ => CreateJob(storage, TimeSpan.FromSeconds(1), "default")).ToList();
        var liveJob = CreateJob(storage, TimeSpan.FromHours(1));
        Commit(storage, t =>
        {
            t.AddToSet("expired-set", "x");
            t.ExpireSet("expired-set", TimeSpan.FromSeconds(1));
            t.AddToSet("live-set", "x");
            t.ExpireSet("live-set", TimeSpan.FromHours(1));
            t.AddToSet("persistent-set", "x");
            t.SetRangeInHash("expired-hash", new[] { new KeyValuePair<string, string>("f", "v") });
            t.ExpireHash("expired-hash", TimeSpan.FromSeconds(1));
            t.InsertToList("expired-list", "x");
            t.ExpireList("expired-list", TimeSpan.FromSeconds(1));
            t.IncrementCounter("expired-counter", TimeSpan.FromSeconds(1));
            t.IncrementCounter("live-counter", TimeSpan.FromHours(1));
        });
        using (var db = OracleTestDatabase.Open())
        {
            db.Execute($@"INSERT INTO {p}AGGREGATED_COUNTER (ID, KEY_NAME, VALUE, EXPIRE_AT)
                          VALUES ({p}AGG_COUNTER_SEQ.NEXTVAL, 'expired-aggregate', 1, SYS_EXTRACT_UTC(SYSTIMESTAMP) - NUMTODSINTERVAL(1, 'MINUTE'))");
            db.Execute($@"INSERT INTO {p}DISTRIBUTED_LOCK (RESOURCE_NAME, OWNER_ID, CREATED_AT, EXPIRE_AT)
                          VALUES ('crashed-owner', 'x', SYS_EXTRACT_UTC(SYSTIMESTAMP), SYS_EXTRACT_UTC(SYSTIMESTAMP) - NUMTODSINTERVAL(1, 'MINUTE'))");
        }

        Thread.Sleep(TimeSpan.FromSeconds(2));
        var cleanup = new ExpiredRecordsCleanupProcess(storage, TimeSpan.FromMinutes(30), 3);
        var removed = cleanup.RunOnce(CancellationToken.None);

        Assert.True(removed >= 10, $"removed {removed}");
        using var connection = storage.GetConnection();
        Assert.All(expiredJobs, id => Assert.Null(connection.GetJobData(id)));
        Assert.NotNull(connection.GetJobData(liveJob));
        Assert.Equal(0, OracleTestDatabase.Count(p, "JOB_STATE", "JOB_ID <> :pId", new { pId = long.Parse(liveJob) }));
        Assert.Equal(0, OracleTestDatabase.Count(p, "JOB_PARAMETER", "JOB_ID <> :pId", new { pId = long.Parse(liveJob) }));
        Assert.Equal(0, OracleTestDatabase.Count(p, "JOB_QUEUE"));
        Assert.Empty(connection.GetAllItemsFromSet("expired-set"));
        Assert.Single(connection.GetAllItemsFromSet("live-set"));
        Assert.Single(connection.GetAllItemsFromSet("persistent-set"));
        Assert.Null(connection.GetAllEntriesFromHash("expired-hash"));
        Assert.Empty(((JobStorageConnection)connection).GetAllItemsFromList("expired-list"));
        Assert.Equal(0, ((JobStorageConnection)connection).GetCounter("expired-counter"));
        Assert.Equal(1, ((JobStorageConnection)connection).GetCounter("live-counter"));
        Assert.Equal(0, ((JobStorageConnection)connection).GetCounter("expired-aggregate"));
        Assert.Equal(0, OracleTestDatabase.Count(p, "DISTRIBUTED_LOCK", "RESOURCE_NAME = 'crashed-owner'"));
    }

    [OracleFact]
    public void Expiration_manager_skips_quietly_while_another_server_holds_its_lock()
    {
        using var scratch = new ScratchStorage();
        using var other = scratch.Storage.GetConnection();
        using (other.AcquireDistributedLock(ExpiredRecordsCleanupProcess.LockResource, TimeSpan.FromSeconds(5)))
        {
            var cleanup = new ExpiredRecordsCleanupProcess(scratch.Storage, TimeSpan.FromMinutes(30), 100);
            Assert.Equal(-1, cleanup.RunOnce(CancellationToken.None));
        }
    }

    [OracleFact]
    public void Counter_aggregator_merges_rows_per_key_keeps_totals_and_the_longest_expiration()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        Commit(storage, t =>
        {
            for (var i = 0; i < 25; i++)
            {
                t.IncrementCounter("stats:succeeded");
                t.IncrementCounter("stats:succeeded:2026-12-10", TimeSpan.FromDays(30));
            }

            t.DecrementCounter("stats:succeeded");
            t.IncrementCounter("عداد", TimeSpan.FromDays(1));
        });
        using (var db = OracleTestDatabase.Open())
        {
            db.Execute($@"INSERT INTO {scratch.Prefix}AGGREGATED_COUNTER (ID, KEY_NAME, VALUE, EXPIRE_AT)
                          VALUES ({scratch.Prefix}AGG_COUNTER_SEQ.NEXTVAL, 'stats:succeeded:2026-12-10', 100, SYS_EXTRACT_UTC(SYSTIMESTAMP) + NUMTODSINTERVAL(1, 'DAY'))");
        }

        // A batch of 10 makes the aggregator loop over several batches.
        var aggregator = new CounterAggregationProcess(storage, TimeSpan.FromMinutes(5), 10);
        var aggregated = aggregator.RunOnce(CancellationToken.None);

        Assert.Equal(52, aggregated);
        Assert.Equal(0, OracleTestDatabase.Count(scratch.Prefix, "COUNTER"));
        using var connection = (JobStorageConnection)storage.GetConnection();
        Assert.Equal(24, connection.GetCounter("stats:succeeded"));
        Assert.Equal(125, connection.GetCounter("stats:succeeded:2026-12-10"));
        Assert.Equal(1, connection.GetCounter("عداد"));
        Assert.Equal(1, OracleTestDatabase.Count(scratch.Prefix, "AGGREGATED_COUNTER", "KEY_NAME = 'stats:succeeded:2026-12-10' AND EXPIRE_AT > SYS_EXTRACT_UTC(SYSTIMESTAMP) + NUMTODSINTERVAL(29, 'DAY')"));
        Assert.Equal(1, OracleTestDatabase.Count(scratch.Prefix, "AGGREGATED_COUNTER", "KEY_NAME = 'stats:succeeded' AND EXPIRE_AT IS NULL"));
    }

    [OracleFact]
    public void Counter_aggregators_on_two_servers_never_lose_or_double_count()
    {
        using var scratch = new ScratchStorage();
        var second = scratch.Another();
        var keys = Enumerable.Range(0, 20).Select(i => "key-" + i).ToArray();
        for (var round = 0; round < 5; round++)
        {
            Commit(scratch.Storage, t =>
            {
                foreach (var key in keys)
                {
                    t.IncrementCounter(key);
                }
            });
        }

        var first = new CounterAggregationProcess(scratch.Storage, TimeSpan.FromMinutes(5), 7);
        var other = new CounterAggregationProcess(second, TimeSpan.FromMinutes(5), 7);
        Parallel.Invoke(
            () => first.RunOnce(CancellationToken.None),
            () => other.RunOnce(CancellationToken.None));
        first.RunOnce(CancellationToken.None);

        using var connection = (JobStorageConnection)scratch.Storage.GetConnection();
        Assert.All(keys, key => Assert.Equal(5, connection.GetCounter(key)));
        Assert.Equal(0, OracleTestDatabase.Count(scratch.Prefix, "COUNTER"));
        Assert.Equal(20, OracleTestDatabase.Count(scratch.Prefix, "AGGREGATED_COUNTER"));
    }

    [OracleFact]
    public void Storage_wide_processes_are_the_aggregator_and_the_expiration_manager()
    {
        using var scratch = new ScratchStorage();
        var processes = scratch.Storage.GetStorageWideProcesses().Select(x => x.GetType()).ToList();
        Assert.Contains(typeof(CounterAggregationProcess), processes);
        Assert.Contains(typeof(ExpiredRecordsCleanupProcess), processes);
    }
}
