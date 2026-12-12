using BB.Jobs.OracleStorage.Tests.Support;
using Dapper;
using Hangfire;
using Hangfire.Common;
using Hangfire.Oracle.Core;
using Hangfire.Oracle.Core.Exceptions;
using Hangfire.Oracle.Core.Queue;
using Hangfire.Server;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.OracleStorage.Tests;

using OracleStorage = Hangfire.Oracle.Core.OracleStorage;

/// <summary>Every <see cref="JobStorageConnection"/> method of <see cref="OracleStorageConnection"/>.</summary>
public sealed class StorageConnectionTests : IClassFixture<StorageFixture>
{
    private const string Arabic = "مرحبا بالعالم — مهمة خلفية";

    private readonly StorageFixture _fixture;

    public StorageConnectionTests(StorageFixture fixture)
    {
        _fixture = fixture;
    }

    private OracleStorage Storage => _fixture.Storage;

    private JobStorageConnection Connect() => (JobStorageConnection)Storage.GetConnection();

    private static string Key(string name) => name + ":" + Guid.NewGuid().ToString("N");

    private string CreateJob(JobStorageConnection connection, string? queue = null, IDictionary<string, string?>? parameters = null, TimeSpan? expireIn = null)
    {
        var job = queue == null
            ? Job.FromExpression(() => TestJobs.Record("connection", "value"))
            : Job.FromExpression(() => TestJobs.Record("connection", "value"), queue);
        return connection.CreateExpiredJob(job, parameters ?? new Dictionary<string, string?>(), DateTime.UtcNow, expireIn ?? TimeSpan.FromHours(1));
    }

    private void Write(Action<JobStorageTransaction> action)
    {
        using var connection = Connect();
        using var transaction = (JobStorageTransaction)connection.CreateWriteTransaction();
        action(transaction);
        transaction.Commit();
    }

    [OracleFact]
    public void CreateWriteTransaction_returns_an_oracle_transaction()
    {
        using var connection = Connect();
        using var transaction = connection.CreateWriteTransaction();
        Assert.IsType<OracleWriteOnlyTransaction>(transaction);
    }

    [OracleFact]
    public void CreateExpiredJob_and_GetJobData_round_trip_job_parameters_queue_and_times()
    {
        using var connection = Connect();
        var before = DateTime.UtcNow.AddSeconds(-1);
        var id = CreateJob(connection, "critical", new Dictionary<string, string?> { ["tenant"] = "t-1", ["label"] = Arabic, ["empty"] = null });

        var data = connection.GetJobData(id);

        Assert.NotNull(data);
        Assert.Null(data!.State);
        Assert.Null(data.LoadException);
        Assert.Equal(typeof(TestJobs), data.Job.Type);
        Assert.Equal(nameof(TestJobs.Record), data.Job.Method.Name);
        Assert.Equal(new object[] { "connection", "value" }, data.Job.Args);
        Assert.Equal("critical", data.Job.Queue);
        Assert.Equal(DateTimeKind.Utc, data.CreatedAt.Kind);
        Assert.InRange(data.CreatedAt, before, DateTime.UtcNow.AddSeconds(1));
        Assert.NotNull(data.InvocationData);
        Assert.Equal("t-1", data.ParametersSnapshot["tenant"]);
        Assert.Equal(Arabic, data.ParametersSnapshot["label"]);
        Assert.Null(data.ParametersSnapshot["empty"]);
        Assert.Equal(Arabic, connection.GetJobParameter(id, "label"));
    }

    [OracleFact]
    public void CreateExpiredJob_sets_the_expiration_from_the_given_timespan()
    {
        using var connection = Connect();
        var id = CreateJob(connection, expireIn: TimeSpan.FromMinutes(10));

        var details = Storage.Monitor().JobDetails(id);

        Assert.NotNull(details!.ExpireAt);
        Assert.InRange(details.ExpireAt!.Value, DateTime.UtcNow.AddMinutes(9), DateTime.UtcNow.AddMinutes(11));
    }

    [OracleFact]
    public void GetJobData_returns_null_for_unknown_and_non_numeric_ids()
    {
        using var connection = Connect();
        Assert.Null(connection.GetJobData("999999999999"));
        Assert.Null(connection.GetJobData("not-a-number"));
        Assert.Null(connection.GetStateData("not-a-number"));
        Assert.Null(connection.GetJobParameter("not-a-number", "x"));
    }

    [OracleFact]
    public void GetJobData_reports_a_load_exception_for_an_unknown_type()
    {
        using var connection = Connect();
        var id = CreateJob(connection);
        using (var db = OracleTestDatabase.Open())
        {
            db.Execute(
                $"UPDATE {_fixture.Prefix}JOB SET INVOCATION_DATA = :pPayload WHERE ID = :pId",
                new { pPayload = "{\"t\":\"Missing.Type, Missing.Assembly\",\"m\":\"Run\",\"p\":[]}", pId = long.Parse(id) });
        }

        var data = connection.GetJobData(id);

        Assert.NotNull(data);
        Assert.Null(data!.Job);
        Assert.NotNull(data.LoadException);
    }

    [OracleFact]
    public void SetJobParameter_inserts_overwrites_and_accepts_null_and_large_unicode_values()
    {
        using var connection = Connect();
        var id = CreateJob(connection);
        var large = string.Concat(Enumerable.Repeat(Arabic, 400));

        connection.SetJobParameter(id, "p", "first");
        connection.SetJobParameter(id, "p", "second");
        connection.SetJobParameter(id, "large", large);
        connection.SetJobParameter(id, "null", null);

        Assert.Equal("second", connection.GetJobParameter(id, "p"));
        Assert.Equal(large, connection.GetJobParameter(id, "large"));
        Assert.Null(connection.GetJobParameter(id, "null"));
        Assert.Null(connection.GetJobParameter(id, "missing"));
        Assert.Equal(1, OracleTestDatabase.Count(_fixture.Prefix, "JOB_PARAMETER", "JOB_ID = :pId AND NAME = 'p'", new { pId = long.Parse(id) }));
    }

    [OracleFact]
    public void SetJobParameter_from_many_threads_keeps_one_row()
    {
        var id = CreateJob(Connect());

        Parallel.For(0, 16, index =>
        {
            using var connection = Connect();
            connection.SetJobParameter(id, "race", index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        });

        Assert.Equal(1, OracleTestDatabase.Count(_fixture.Prefix, "JOB_PARAMETER", "JOB_ID = :pId AND NAME = 'race'", new { pId = long.Parse(id) }));
    }

    [OracleFact]
    public void GetStateData_returns_the_current_state_with_case_insensitive_data()
    {
        using var connection = Connect();
        var id = CreateJob(connection);
        Assert.Null(connection.GetStateData(id));

        Write(t => t.SetJobState(id, new EnqueuedState("default") { Reason = "first" }));
        Write(t => t.SetJobState(id, new FailedState(new InvalidOperationException(Arabic)) { Reason = new string('x', 300) }));

        var state = connection.GetStateData(id);

        Assert.NotNull(state);
        Assert.Equal(FailedState.StateName, state!.Name);
        Assert.Equal(99, state.Reason!.Length);
        Assert.Equal(Arabic, state.Data["exceptionmessage"]);
        Assert.Equal(Arabic, state.Data["ExceptionMessage"]);
        Assert.Equal(FailedState.StateName, connection.GetJobData(id)!.State);
    }

    [OracleFact]
    public void FetchNextJob_takes_queues_in_the_given_order_and_honours_the_token()
    {
        using var connection = Connect();
        var low = CreateJob(connection);
        var high = CreateJob(connection);
        var queueLow = "low-" + Guid.NewGuid().ToString("N")[..6];
        var queueHigh = "high-" + Guid.NewGuid().ToString("N")[..6];
        Write(t =>
        {
            t.AddToQueue(queueLow, low);
            t.AddToQueue(queueHigh, high);
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var first = connection.FetchNextJob(new[] { queueHigh, queueLow }, cts.Token);
        using var second = connection.FetchNextJob(new[] { queueHigh, queueLow }, cts.Token);

        Assert.Equal(high, first.JobId);
        Assert.Equal(low, second.JobId);
        Assert.Equal(queueHigh, ((FetchedJobContext)first).Queue);

        first.RemoveFromQueue();
        second.RemoveFromQueue();

        using var canceled = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        Assert.ThrowsAny<OperationCanceledException>(() => connection.FetchNextJob(new[] { queueHigh, queueLow }, canceled.Token));
    }

    [OracleFact]
    public void A_fetched_job_is_invisible_until_requeued_or_disposed_and_gone_after_removal()
    {
        using var connection = Connect();
        var id = CreateJob(connection);
        var queue = "q-" + Guid.NewGuid().ToString("N")[..8];
        Write(t => t.AddToQueue(queue, id));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var fetched = connection.FetchNextJob(new[] { queue }, cts.Token);
        Assert.Equal(1, Storage.Monitor().FetchedCount(queue));
        Assert.Equal(0, Storage.Monitor().EnqueuedCount(queue));

        fetched.Requeue();
        fetched.Dispose();
        Assert.Equal(1, Storage.Monitor().EnqueuedCount(queue));

        var again = connection.FetchNextJob(new[] { queue }, cts.Token);
        again.Dispose();
        Assert.Equal(1, Storage.Monitor().EnqueuedCount(queue));

        var last = connection.FetchNextJob(new[] { queue }, cts.Token);
        last.RemoveFromQueue();
        last.Dispose();
        Assert.Equal(0, OracleTestDatabase.Count(_fixture.Prefix, "JOB_QUEUE", "QUEUE = :pQueue", new { pQueue = queue }));
    }

    [OracleFact]
    public void Concurrent_fetchers_never_get_the_same_job()
    {
        var queue = "race-" + Guid.NewGuid().ToString("N")[..8];
        var ids = new List<string>();
        using (var connection = Connect())
        {
            for (var i = 0; i < 40; i++)
            {
                ids.Add(CreateJob(connection));
            }
        }

        Write(t =>
        {
            foreach (var id in ids)
            {
                t.AddToQueue(queue, id);
            }
        });

        var fetched = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 8, _ =>
        {
            using var connection = Connect();
            for (var i = 0; i < 5; i++)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var job = connection.FetchNextJob(new[] { queue }, cts.Token);
                fetched.Add(job.JobId);
                job.RemoveFromQueue();
            }
        });

        Assert.Equal(40, fetched.Count);
        Assert.Equal(40, fetched.Distinct().Count());
    }

    [OracleFact]
    public void AcquireDistributedLock_is_reentrant_on_one_connection_and_exclusive_across_connections()
    {
        var resource = Key("lock");
        using var owner = Connect();
        using var other = Connect();

        var outer = owner.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5));
        var inner = owner.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5));

        Assert.Throws<DistributedLockAcquisitionException>(() => other.AcquireDistributedLock(resource, TimeSpan.FromMilliseconds(300)));
        var timeout = Assert.ThrowsAny<DistributedLockTimeoutException>(() => other.AcquireDistributedLock(resource, TimeSpan.FromMilliseconds(300)));
        Assert.Contains(resource, timeout.Message, StringComparison.Ordinal);

        inner.Dispose();
        Assert.Throws<DistributedLockAcquisitionException>(() => other.AcquireDistributedLock(resource, TimeSpan.FromMilliseconds(300)));

        outer.Dispose();
        using (other.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5)))
        {
        }
    }

    [OracleFact]
    public void AcquireDistributedLock_accepts_resource_names_longer_than_the_column()
    {
        var resource = Key(new string('r', 400));
        using var connection = Connect();
        using var other = Connect();

        using (connection.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5)))
        {
            Assert.ThrowsAny<DistributedLockTimeoutException>(() => other.AcquireDistributedLock(resource, TimeSpan.FromMilliseconds(200)));
        }

        using (other.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5)))
        {
        }
    }

    [OracleFact]
    public void Disposing_the_connection_releases_its_locks()
    {
        var resource = Key("lock-dispose");
        var owner = Connect();
        owner.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5));
        owner.Dispose();

        using var other = Connect();
        using (other.AcquireDistributedLock(resource, TimeSpan.FromSeconds(2)))
        {
        }
    }

    [OracleFact]
    public void A_lock_lease_is_renewed_while_held_and_taken_over_after_it_expires()
    {
        var resource = Key("lease");
        using var storage = OracleTestDatabase.CreateStorage(_fixture.Prefix, o => o.DistributedLockTimeout = TimeSpan.FromSeconds(3));
        using var owner = storage.GetConnection();
        using var other = storage.GetConnection();

        using (owner.AcquireDistributedLock(resource, TimeSpan.FromSeconds(2)))
        {
            Thread.Sleep(TimeSpan.FromSeconds(5));
            Assert.ThrowsAny<DistributedLockTimeoutException>(() => other.AcquireDistributedLock(resource, TimeSpan.FromMilliseconds(300)));
        }

        // A crashed owner: the row stays, but its lease runs out.
        using (var db = OracleTestDatabase.Open())
        {
            db.Execute(
                $@"INSERT INTO {_fixture.Prefix}DISTRIBUTED_LOCK (RESOURCE_NAME, OWNER_ID, CREATED_AT, EXPIRE_AT)
                   VALUES (:pResource, 'crashed', SYS_EXTRACT_UTC(SYSTIMESTAMP), SYS_EXTRACT_UTC(SYSTIMESTAMP) + NUMTODSINTERVAL(1, 'SECOND'))",
                new { pResource = resource });
        }

        using (other.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5)))
        {
        }
    }

    [OracleFact]
    public void Servers_are_announced_heartbeated_removed_and_timed_out()
    {
        using var connection = Connect();
        var serverId = "pod-" + new string('x', 150) + Guid.NewGuid().ToString("N");
        var stale = "stale-" + Guid.NewGuid().ToString("N");

        connection.AnnounceServer(serverId, new ServerContext { Queues = new[] { "default", "critical" }, WorkerCount = 7 });
        connection.AnnounceServer(stale, new ServerContext { Queues = new[] { "default" }, WorkerCount = 1 });
        connection.Heartbeat(serverId);

        var server = Storage.Monitor().Servers().Single(x => x.Name == serverId);
        Assert.Equal(7, server.WorkersCount);
        Assert.Equal(new[] { "default", "critical" }, server.Queues);
        Assert.Equal(DateTimeKind.Utc, server.Heartbeat!.Value.Kind);
        Assert.InRange(server.Heartbeat.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));

        using (var db = OracleTestDatabase.Open())
        {
            db.Execute(
                $"UPDATE {_fixture.Prefix}SERVER SET LAST_HEARTBEAT = SYS_EXTRACT_UTC(SYSTIMESTAMP) - NUMTODSINTERVAL(1, 'HOUR') WHERE ID = :pId",
                new { pId = stale });
        }

        Assert.True(connection.RemoveTimedOutServers(TimeSpan.FromMinutes(5)) >= 1);
        Assert.DoesNotContain(Storage.Monitor().Servers(), x => x.Name == stale);
        Assert.Throws<BackgroundServerGoneException>(() => connection.Heartbeat(stale));

        connection.RemoveServer(serverId);
        Assert.DoesNotContain(Storage.Monitor().Servers(), x => x.Name == serverId);
    }

    [OracleFact]
    public void Set_reads_cover_items_scores_ranges_counts_contains_and_ttl()
    {
        var key = Key("set");
        var other = Key("set-other");
        Write(t =>
        {
            t.AddToSet(key, "c", 3);
            t.AddToSet(key, "a", 1);
            t.AddToSet(key, "b", 2);
            t.AddToSet(key, Arabic, 10);
            t.AddToSet(other, "x", 5);
            t.ExpireSet(key, TimeSpan.FromMinutes(5));
        });

        using var connection = Connect();
        Assert.Equal(new HashSet<string> { "a", "b", "c", Arabic }, connection.GetAllItemsFromSet(key));
        Assert.Empty(connection.GetAllItemsFromSet(Key("missing")));
        Assert.Equal("a", connection.GetFirstByLowestScoreFromSet(key, 0, 5));
        Assert.Equal("b", connection.GetFirstByLowestScoreFromSet(key, 1.5, 5));
        Assert.Null(connection.GetFirstByLowestScoreFromSet(key, 20, 30));
        Assert.Equal(new[] { "a", "b" }, connection.GetFirstByLowestScoreFromSet(key, 0, 5, 2));
        Assert.Equal(new[] { "a", "b", "c" }, connection.GetFirstByLowestScoreFromSet(key, 0, 5, 10));
        Assert.Throws<ArgumentException>(() => connection.GetFirstByLowestScoreFromSet(key, 5, 0, 1));
        Assert.Throws<ArgumentException>(() => connection.GetFirstByLowestScoreFromSet(key, 0, 5, 0));
        Assert.Equal(4, connection.GetSetCount(key));
        Assert.Equal(5, connection.GetSetCount(new[] { key, other }, 100));
        Assert.Equal(3, connection.GetSetCount(new[] { key, other }, 3));
        Assert.True(connection.GetSetContains(key, Arabic));
        Assert.False(connection.GetSetContains(key, "zzz"));
        Assert.Equal(new[] { "b", "c" }, connection.GetRangeFromSet(key, 1, 2));
        Assert.Equal(new[] { "a", "b", "c", Arabic }, connection.GetRangeFromSet(key, 0, 100));
        Assert.InRange(connection.GetSetTtl(key), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.1));
        Assert.True(connection.GetSetTtl(other) < TimeSpan.Zero);
    }

    [OracleFact]
    public void Hash_reads_cover_entries_values_counts_and_ttl()
    {
        var key = Key("hash");
        using var connection = Connect();
        Assert.Null(connection.GetAllEntriesFromHash(key));
        Assert.Equal(0, connection.GetHashCount(key));

        connection.SetRangeInHash(key, new Dictionary<string, string> { ["a"] = "1", ["b"] = Arabic });
        connection.SetRangeInHash(key, new Dictionary<string, string> { ["a"] = "2", ["c"] = new string('z', 5000) });
        Write(t => t.ExpireHash(key, TimeSpan.FromMinutes(5)));

        var entries = connection.GetAllEntriesFromHash(key);
        Assert.Equal(3, entries!.Count);
        Assert.Equal("2", entries["a"]);
        Assert.Equal(Arabic, connection.GetValueFromHash(key, "b"));
        Assert.Equal(5000, connection.GetValueFromHash(key, "c")!.Length);
        Assert.Null(connection.GetValueFromHash(key, "missing"));
        Assert.Equal(3, connection.GetHashCount(key));
        Assert.InRange(connection.GetHashTtl(key), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.1));
        Assert.True(connection.GetHashTtl(Key("missing")) < TimeSpan.Zero);
    }

    [OracleFact]
    public void List_reads_are_newest_first()
    {
        var key = Key("list");
        Write(t =>
        {
            t.InsertToList(key, "1");
            t.InsertToList(key, "2");
            t.InsertToList(key, Arabic);
            t.ExpireList(key, TimeSpan.FromMinutes(5));
        });

        using var connection = Connect();
        Assert.Equal(new[] { Arabic, "2", "1" }, connection.GetAllItemsFromList(key));
        Assert.Equal(new[] { "2", "1" }, connection.GetRangeFromList(key, 1, 5));
        Assert.Equal(new[] { Arabic }, connection.GetRangeFromList(key, 0, 0));
        Assert.Equal(3, connection.GetListCount(key));
        Assert.InRange(connection.GetListTtl(key), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.1));
        Assert.Empty(connection.GetAllItemsFromList(Key("missing")));
        Assert.True(connection.GetListTtl(Key("missing")) < TimeSpan.Zero);
    }

    [OracleFact]
    public void GetCounter_sums_raw_and_aggregated_rows()
    {
        var key = Key("counter");
        Write(t =>
        {
            t.IncrementCounter(key);
            t.IncrementCounter(key);
            t.DecrementCounter(key);
            t.IncrementCounter(key, TimeSpan.FromHours(1));
        });

        using (var db = OracleTestDatabase.Open())
        {
            db.Execute(
                $"INSERT INTO {_fixture.Prefix}AGGREGATED_COUNTER (ID, KEY_NAME, VALUE) VALUES ({_fixture.Prefix}AGG_COUNTER_SEQ.NEXTVAL, :pKey, 40)",
                new { pKey = key });
        }

        using var connection = Connect();
        Assert.Equal(42, connection.GetCounter(key));
        Assert.Equal(0, connection.GetCounter(Key("missing")));
    }

    [OracleFact]
    public void GetUtcDateTime_is_the_database_utc_clock()
    {
        using var connection = Connect();
        var now = connection.GetUtcDateTime();
        Assert.Equal(DateTimeKind.Utc, now.Kind);
        Assert.InRange(now, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(2));
    }

    [OracleFact]
    public void Storage_advertises_the_hangfire_18_features()
    {
        Assert.True(Storage.HasFeature(JobStorageFeatures.ExtendedApi));
        Assert.True(Storage.HasFeature(JobStorageFeatures.JobQueueProperty));
        Assert.True(Storage.HasFeature(JobStorageFeatures.ProcessesInsteadOfComponents));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Connection.GetUtcDateTime));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Connection.BatchedGetFirstByLowest));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Connection.GetSetContains));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Connection.LimitedGetSetCount));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Transaction.AcquireDistributedLock));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Transaction.CreateJob));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Transaction.SetJobParameter));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Transaction.RemoveFromQueue(typeof(FetchedJobContext))));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Monitoring.AwaitingJobs));
        Assert.True(Storage.HasFeature(JobStorageFeatures.Monitoring.DeletedStateGraphs));
        Assert.True(Storage.LinearizableReads);
        Assert.Equal(2, Storage.GetStorageWideProcesses().Count());
    }
}
