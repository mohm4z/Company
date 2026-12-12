using BB.Jobs.OracleStorage.Tests.Support;
using Dapper;
using Hangfire;
using Hangfire.Common;
using Hangfire.Oracle.Core;
using Hangfire.Oracle.Core.Queue;
using Hangfire.States;
using Hangfire.Storage;
using Oracle.ManagedDataAccess.Client;

namespace BB.Jobs.OracleStorage.Tests;

using OracleStorage = Hangfire.Oracle.Core.OracleStorage;

/// <summary>Every <see cref="JobStorageTransaction"/> method of <see cref="OracleWriteOnlyTransaction"/>, commit atomicity and rollback.</summary>
public sealed class WriteOnlyTransactionTests : IClassFixture<StorageFixture>
{
    private const string Arabic = "قائمة انتظار عربية";

    private readonly StorageFixture _fixture;

    public WriteOnlyTransactionTests(StorageFixture fixture)
    {
        _fixture = fixture;
    }

    private OracleStorage Storage => _fixture.Storage;

    private string P => _fixture.Prefix;

    private JobStorageConnection Connect() => (JobStorageConnection)Storage.GetConnection();

    private static string Key(string name) => name + ":" + Guid.NewGuid().ToString("N");

    private string NewJob()
    {
        using var connection = Connect();
        return connection.CreateExpiredJob(
            Job.FromExpression(() => TestJobs.Record("tx", "v")),
            new Dictionary<string, string?>(),
            DateTime.UtcNow,
            TimeSpan.FromHours(1));
    }

    private void Commit(Action<JobStorageTransaction> action)
    {
        using var connection = Connect();
        using var transaction = (JobStorageTransaction)connection.CreateWriteTransaction();
        action(transaction);
        transaction.Commit();
    }

    private static DateTime? ExpireAt(string sql, object param)
    {
        using var db = OracleTestDatabase.Open();
        return db.ExecuteScalar<DateTime?>(sql, param);
    }

    [OracleFact]
    public void ExpireJob_and_PersistJob_set_and_clear_the_expiration()
    {
        var id = NewJob();
        Commit(t => t.PersistJob(id));
        Assert.Null(ExpireAt($"SELECT EXPIRE_AT FROM {P}JOB WHERE ID = :pId", new { pId = long.Parse(id) }));

        Commit(t => t.ExpireJob(id, TimeSpan.FromDays(1)));
        var expireAt = ExpireAt($"SELECT EXPIRE_AT FROM {P}JOB WHERE ID = :pId", new { pId = long.Parse(id) });
        Assert.InRange(expireAt!.Value, DateTime.UtcNow.AddHours(23), DateTime.UtcNow.AddHours(25));
    }

    [OracleFact]
    public void SetJobState_sets_the_current_state_and_AddJobState_only_adds_history()
    {
        var id = NewJob();
        Commit(t =>
        {
            t.SetJobState(id, new EnqueuedState("default"));
            t.AddJobState(id, TestStates.Processing("server", "worker"));
        });

        using var connection = Connect();
        Assert.Equal(EnqueuedState.StateName, connection.GetJobData(id)!.State);
        Assert.Equal(EnqueuedState.StateName, connection.GetStateData(id)!.Name);
        Assert.Equal(new[] { EnqueuedState.StateName, ProcessingState.StateName }, TestServer.History(Storage, id));
    }

    [OracleFact]
    public void State_reasons_are_cut_to_the_column_and_state_data_keeps_unicode()
    {
        var id = NewJob();
        Commit(t => t.AddJobState(id, new FailedState(new InvalidOperationException(Arabic)) { Reason = new string('r', 500) }));

        var history = TestServer.HistoryDetails(Storage, id).Single();
        Assert.Equal(99, history.Reason.Length);
        Assert.Equal(Arabic, history.Data["ExceptionMessage"]);
    }

    [OracleFact]
    public void AddToQueue_makes_the_job_fetchable()
    {
        var id = NewJob();
        var queue = "q-" + Guid.NewGuid().ToString("N")[..8];
        Commit(t => t.AddToQueue(queue, id));

        using var connection = Connect();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var fetched = connection.FetchNextJob(new[] { queue }, cts.Token);
        Assert.Equal(id, fetched.JobId);
        fetched.RemoveFromQueue();
    }

    [OracleFact]
    public void Counters_increment_and_decrement_with_and_without_expiration()
    {
        var key = Key("counter");
        Commit(t =>
        {
            t.IncrementCounter(key);
            t.IncrementCounter(key, TimeSpan.FromHours(1));
            t.DecrementCounter(key);
            t.DecrementCounter(key, TimeSpan.FromHours(1));
            t.IncrementCounter(key);
        });

        using var connection = Connect();
        Assert.Equal(1, connection.GetCounter(key));
        Assert.Equal(2, OracleTestDatabase.Count(P, "COUNTER", "KEY_NAME = :pKey AND EXPIRE_AT IS NOT NULL", new { pKey = key }));
    }

    [OracleFact]
    public void Set_writes_add_update_score_remove_range_and_whole_set()
    {
        var key = Key("set");
        Commit(t =>
        {
            t.AddToSet(key, "a");
            t.AddToSet(key, "b", 5);
            t.AddToSet(key, "b", 1);
            t.AddRangeToSet(key, new List<string> { "c", "d", Arabic });
            t.RemoveFromSet(key, "d");
        });

        using var connection = Connect();
        Assert.Equal(new HashSet<string> { "a", "b", "c", Arabic }, connection.GetAllItemsFromSet(key));
        // Ordered by score, then insertion: b's score was lowered to 1, the others have 0.
        Assert.Equal(new[] { "a", "c", Arabic, "b" }, connection.GetRangeFromSet(key, 0, 10));
        Assert.Equal("b", connection.GetFirstByLowestScoreFromSet(key, 0.5, 2));

        Commit(t => t.RemoveSet(key));
        Assert.Empty(connection.GetAllItemsFromSet(key));
    }

    [OracleFact]
    public void Set_hash_and_list_expiration_and_persistence()
    {
        var set = Key("set");
        var hash = Key("hash");
        var list = Key("list");
        Commit(t =>
        {
            t.AddToSet(set, "x");
            t.SetRangeInHash(hash, new[] { new KeyValuePair<string, string>("f", "v") });
            t.InsertToList(list, "x");
            t.ExpireSet(set, TimeSpan.FromMinutes(10));
            t.ExpireHash(hash, TimeSpan.FromMinutes(10));
            t.ExpireList(list, TimeSpan.FromMinutes(10));
        });

        using var connection = Connect();
        Assert.InRange(connection.GetSetTtl(set), TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10.1));
        Assert.InRange(connection.GetHashTtl(hash), TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10.1));
        Assert.InRange(connection.GetListTtl(list), TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10.1));

        Commit(t =>
        {
            t.PersistSet(set);
            t.PersistHash(hash);
            t.PersistList(list);
        });

        Assert.True(connection.GetSetTtl(set) < TimeSpan.Zero);
        Assert.True(connection.GetHashTtl(hash) < TimeSpan.Zero);
        Assert.True(connection.GetListTtl(list) < TimeSpan.Zero);
    }

    [OracleFact]
    public void List_writes_insert_remove_every_occurrence_and_trim_newest_first()
    {
        var key = Key("list");
        var large = new string('L', 6000);
        Commit(t =>
        {
            for (var i = 1; i <= 6; i++)
            {
                t.InsertToList(key, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            t.InsertToList(key, "dup");
            t.InsertToList(key, large);
            t.InsertToList(key, "dup");
            t.RemoveFromList(key, "dup");
        });

        using var connection = Connect();
        Assert.Equal(new[] { large, "6", "5", "4", "3", "2", "1" }, connection.GetAllItemsFromList(key));

        Commit(t => t.TrimList(key, 1, 3));
        Assert.Equal(new[] { "6", "5", "4" }, connection.GetAllItemsFromList(key));

        Commit(t => t.TrimList(key, 1, 0));
        Assert.Empty(connection.GetAllItemsFromList(key));
    }

    [OracleFact]
    public void Hash_writes_upsert_and_remove()
    {
        var key = Key("hash");
        Commit(t =>
        {
            t.SetRangeInHash(key, new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" });
            t.SetRangeInHash(key, new Dictionary<string, string> { ["a"] = Arabic });
        });

        using var connection = Connect();
        Assert.Equal(Arabic, connection.GetValueFromHash(key, "a"));
        Assert.Equal(2, connection.GetHashCount(key));

        Commit(t => t.RemoveHash(key));
        Assert.Null(connection.GetAllEntriesFromHash(key));
    }

    [OracleFact]
    public void CreateJob_and_SetJobParameter_are_written_by_the_commit()
    {
        using var connection = Connect();
        using var transaction = (JobStorageTransaction)connection.CreateWriteTransaction();
        var id = transaction.CreateJob(
            Job.FromExpression(() => TestJobs.Echo("k", Arabic), "critical"),
            new Dictionary<string, string?> { ["created"] = "yes" },
            DateTime.UtcNow,
            TimeSpan.FromHours(1));
        transaction.SetJobParameter(id, "later", Arabic);
        transaction.SetJobState(id, new EnqueuedState("critical"));
        transaction.AddToQueue("critical", id);

        Assert.True(long.Parse(id) > 0);
        Assert.Null(connection.GetJobData(id));

        transaction.Commit();

        var data = connection.GetJobData(id)!;
        Assert.Equal("critical", data.Job.Queue);
        Assert.Equal(EnqueuedState.StateName, data.State);
        Assert.Equal("yes", data.ParametersSnapshot["created"]);
        Assert.Equal(Arabic, connection.GetJobParameter(id, "later"));
        Assert.Equal(1, OracleTestDatabase.Count(P, "JOB_QUEUE", "JOB_ID = :pId", new { pId = long.Parse(id) }));
        using var db = OracleTestDatabase.Open();
        db.Execute($"DELETE FROM {P}JOB_QUEUE WHERE JOB_ID = :pId", new { pId = long.Parse(id) });
    }

    [OracleFact]
    public void A_failing_command_rolls_back_every_command_of_the_commit()
    {
        var set = Key("atomic");
        var id = NewJob();

        using var connection = Connect();
        using var transaction = (JobStorageTransaction)connection.CreateWriteTransaction();
        transaction.AddToSet(set, "written-before-the-failure");
        transaction.SetJobState(id, new SucceededState(null, 1, 1));
        transaction.IncrementCounter(set);
        transaction.AddJobState("999999999999", new EnqueuedState()); // ORA-02291: no such job.
        transaction.InsertToList(set, "after");

        var error = Assert.Throws<OracleException>(() => transaction.Commit());
        Assert.Equal(2291, error.Number);

        Assert.Empty(connection.GetAllItemsFromSet(set));
        Assert.Null(connection.GetJobData(id)!.State);
        Assert.Equal(0, connection.GetCounter(set));
        Assert.Empty(connection.GetAllItemsFromList(set));
    }

    [OracleFact]
    public void Disposing_without_commit_applies_nothing_and_releases_the_locks()
    {
        var key = Key("rollback");
        var resource = Key("tx-lock");
        using (var connection = Connect())
        using (var transaction = (JobStorageTransaction)connection.CreateWriteTransaction())
        {
            transaction.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5));
            transaction.AddToSet(key, "x");

            using var other = Connect();
            Assert.ThrowsAny<DistributedLockTimeoutException>(() => other.AcquireDistributedLock(resource, TimeSpan.FromMilliseconds(300)));
        }

        using var check = Connect();
        Assert.Empty(check.GetAllItemsFromSet(key));
        using (check.AcquireDistributedLock(resource, TimeSpan.FromSeconds(2)))
        {
        }
    }

    [OracleFact]
    public void AcquireDistributedLock_holds_until_commit_and_is_reentrant_with_the_connection()
    {
        var resource = Key("tx-lock-commit");
        using var connection = Connect();
        using var outer = connection.AcquireDistributedLock(resource, TimeSpan.FromSeconds(5));

        using (var transaction = (JobStorageTransaction)connection.CreateWriteTransaction())
        {
            transaction.AcquireDistributedLock(resource, TimeSpan.FromMilliseconds(500));
            transaction.AddToSet(Key("lock-set"), "x");
            transaction.Commit();
        }

        using var other = Connect();
        Assert.ThrowsAny<DistributedLockTimeoutException>(() => other.AcquireDistributedLock(resource, TimeSpan.FromMilliseconds(300)));
        outer.Dispose();
        using (other.AcquireDistributedLock(resource, TimeSpan.FromSeconds(2)))
        {
        }
    }

    [OracleFact]
    public void RemoveFromQueue_acknowledges_the_fetched_job_with_the_commit()
    {
        var id = NewJob();
        var queue = "ack-" + Guid.NewGuid().ToString("N")[..8];
        Commit(t => t.AddToQueue(queue, id));

        using var connection = Connect();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var fetched = connection.FetchNextJob(new[] { queue }, cts.Token);

        using (var failing = (JobStorageTransaction)connection.CreateWriteTransaction())
        {
            failing.RemoveFromQueue(fetched);
            failing.AddJobState("999999999999", new EnqueuedState());
            Assert.Throws<OracleException>(() => failing.Commit());
        }

        Assert.Equal(1, OracleTestDatabase.Count(P, "JOB_QUEUE", "QUEUE = :pQueue", new { pQueue = queue }));

        using (var transaction = (JobStorageTransaction)connection.CreateWriteTransaction())
        {
            transaction.RemoveFromQueue(fetched);
            transaction.SetJobState(id, new SucceededState(null, 1, 1));
            transaction.Commit();
        }

        fetched.Dispose(); // must not requeue a job the transaction removed
        Assert.Equal(0, OracleTestDatabase.Count(P, "JOB_QUEUE", "QUEUE = :pQueue", new { pQueue = queue }));
        Assert.Equal(SucceededState.StateName, connection.GetJobData(id)!.State);
    }

    [OracleFact]
    public void RemoveFromQueue_after_a_transactional_acknowledge_is_a_quiet_no_op()
    {
        // Hangfire 1.8's worker: the state change acknowledges the job in its transaction, then the worker still calls
        // RemoveFromQueue() and Dispose() on the fetch (README bug 27).
        var id = NewJob();
        var queue = "ack2-" + Guid.NewGuid().ToString("N")[..8];
        Commit(t => t.AddToQueue(queue, id));

        using var connection = Connect();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var fetched = (FetchedJobContext)connection.FetchNextJob(new[] { queue }, cts.Token);
        using (var transaction = (JobStorageTransaction)connection.CreateWriteTransaction())
        {
            transaction.RemoveFromQueue(fetched);
            transaction.SetJobState(id, new SucceededState(null, 1, 1));
            transaction.Commit();
        }

        fetched.RemoveFromQueue();
        fetched.Dispose();

        Assert.False(fetched.LostOnRemove);
        Assert.Equal(0, OracleTestDatabase.Count(P, "JOB_QUEUE", "QUEUE = :pQueue", new { pQueue = queue }));
        Assert.Equal(SucceededState.StateName, connection.GetJobData(id)!.State);

        // A fetch that really lost its row (another fetch took it) is still reported.
        var other = NewJob();
        Commit(t => t.AddToQueue(queue, other));
        var lost = (FetchedJobContext)connection.FetchNextJob(new[] { queue }, cts.Token);
        using (var db = OracleTestDatabase.Open())
        {
            db.Execute($"UPDATE {P}JOB_QUEUE SET FETCH_TOKEN = 'someone-else' WHERE ID = :pId", new { pId = lost.QueueId });
        }

        lost.RemoveFromQueue();
        lost.Dispose();
        Assert.True(lost.LostOnRemove);
    }

    [OracleFact]
    public void A_commit_chosen_as_deadlock_victim_is_rolled_back_and_run_again()
    {
        var key = Key("deadlock");
        Commit(t =>
        {
            t.AddToSet(key, "x", 0);
            t.AddToSet(key, "y", 0);
        });

        // Another session holds row x.
        using var other = OracleTestDatabase.Open();
        using var otherTransaction = other.BeginTransaction();
        other.Execute($"UPDATE {P}SET SET SCORE = 5 WHERE KEY_NAME = :pKey AND VALUE = 'x'", new { pKey = key }, otherTransaction);

        // Our commit locks y, then waits for x.
        var commit = Task.Run(() => Commit(t =>
        {
            t.AddToSet(key, "y", 1);
            t.AddToSet(key, "x", 1);
        }));
        Thread.Sleep(1000);

        // The other session now waits for y: a cycle. Our commit waited first, so Oracle makes it the victim
        // (ORA-00060) after about 3 seconds; it must roll back, which lets the other session go on, and run again.
        var otherUpdate = Task.Run(() => other.Execute(
            $"UPDATE {P}SET SET SCORE = 5 WHERE KEY_NAME = :pKey AND VALUE = 'y'", new { pKey = key }, otherTransaction));
        Assert.True(otherUpdate.Wait(TimeSpan.FromSeconds(30)), "The other session never got row y.");
        otherTransaction.Commit();

        Assert.True(commit.Wait(TimeSpan.FromSeconds(30)), "The commit did not finish.");
        Assert.Null(commit.Exception);
        using var connection = Connect();
        Assert.Equal(new[] { "x", "y" }, connection.GetFirstByLowestScoreFromSet(key, 1, 1, 10).OrderBy(x => x));
    }

    [OracleFact]
    public void AddCommand_runs_in_the_commit_with_the_job_row_locked_and_commits_or_rolls_back_with_it()
    {
        var id = NewJob();
        var set = Key("command");

        // The command sees Hangfire's own writes of the commit, writes in the same transaction, adds a set item from
        // inside, and the job's row is locked while it runs.
        bool? lockedWhileRunning = null;
        Commit(t =>
        {
            t.SetJobState(id, new EnqueuedState("default"));
            ((OracleWriteOnlyTransaction)t).AddCommand(id, "test command", commit =>
            {
                Assert.Equal("Enqueued", commit.Connection.ExecuteScalar<string>(
                    $"SELECT STATE_NAME FROM {P}JOB WHERE ID = :pId", new { pId = long.Parse(id) }, commit.Transaction));
                commit.AddToSet(set, "from-command", 7);
                lockedWhileRunning = IsJobRowLocked(id);
            });
        });

        Assert.True(lockedWhileRunning);
        using (var connection = Connect())
        {
            Assert.Equal("Enqueued", connection.GetJobData(id)!.State);
            Assert.Equal("from-command", connection.GetFirstByLowestScoreFromSet(set, 7, 7));
        }

        // A command that throws rolls back the whole commit, Hangfire's writes included.
        var failed = Assert.Throws<InvalidOperationException>(() => Commit(t =>
        {
            t.SetJobState(id, new SucceededState(null, 1, 1));
            ((OracleWriteOnlyTransaction)t).AddCommand(id, "failing command", commit =>
            {
                commit.AddToSet(set, "rolled-back");
                throw new InvalidOperationException("the command failed");
            });
            t.AddToSet(set, "after-the-command");
        }));
        Assert.Equal("the command failed", failed.Message);
        using var check = Connect();
        Assert.Equal("Enqueued", check.GetJobData(id)!.State);
        Assert.Equal(["from-command"], check.GetAllItemsFromSet(set));
    }

    /// <summary>Whether another session finds the job's row locked (NOWAIT).</summary>
    private bool IsJobRowLocked(string id)
    {
        using var other = OracleTestDatabase.Open();
        using var transaction = other.BeginTransaction();
        try
        {
            other.Query<long>($"SELECT ID FROM {P}JOB WHERE ID = :pId FOR UPDATE NOWAIT", new { pId = long.Parse(id) }, transaction).AsList();
            return false;
        }
        catch (OracleException ex) when (ex.Number == 54)
        {
            return true;
        }
    }

    [OracleFact]
    public void Commit_twice_is_rejected()
    {
        using var connection = Connect();
        using var transaction = connection.CreateWriteTransaction();
        transaction.AddToSet(Key("twice"), "x");
        transaction.Commit();
        Assert.Throws<InvalidOperationException>(() => transaction.Commit());
    }
}
