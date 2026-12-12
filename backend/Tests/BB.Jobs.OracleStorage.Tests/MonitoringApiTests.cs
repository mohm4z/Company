using System.Globalization;
using BB.Jobs.OracleStorage.Tests.Support;
using Dapper;
using Hangfire;
using Hangfire.Common;
using Hangfire.Oracle.Core;
using Hangfire.Server;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.OracleStorage.Tests;

using OracleStorage = Hangfire.Oracle.Core.OracleStorage;

/// <summary>Every <see cref="Hangfire.Storage.IMonitoringApi"/> method of <see cref="OracleMonitoringApi"/> (each test on its own prefix).</summary>
public sealed class MonitoringApiTests
{
    private const string Arabic = "فشل المهمة";

    private static string CreateJob(OracleStorage storage, IState? state = null, string? queue = null, Job? job = null)
    {
        using var connection = (JobStorageConnection)storage.GetConnection();
        var id = connection.CreateExpiredJob(
            job ?? Job.FromExpression(() => TestJobs.Record("monitoring", "v")),
            new Dictionary<string, string?>(),
            DateTime.UtcNow,
            TimeSpan.FromHours(1));

        if (state != null || queue != null)
        {
            using var transaction = connection.CreateWriteTransaction();
            if (state != null)
            {
                transaction.SetJobState(id, state);
            }

            if (queue != null)
            {
                transaction.AddToQueue(queue, id);
            }

            transaction.Commit();
        }

        return id;
    }

    private static void Commit(OracleStorage storage, Action<JobStorageTransaction> action)
    {
        using var connection = storage.GetConnection();
        using var transaction = (JobStorageTransaction)connection.CreateWriteTransaction();
        action(transaction);
        transaction.Commit();
    }

    [OracleFact]
    public void GetStatistics_counts_states_counters_sets_servers_and_queues()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        CreateJob(storage, new EnqueuedState("default"), "default");
        CreateJob(storage, new EnqueuedState("critical"), "critical");
        CreateJob(storage, new FailedState(new InvalidOperationException("x")));
        CreateJob(storage, TestStates.Processing("s", "w"));
        CreateJob(storage, new ScheduledState(TimeSpan.FromHours(1)));
        var parent = CreateJob(storage);
        CreateJob(storage, new AwaitingState(parent));
        Commit(storage, t =>
        {
            t.IncrementCounter("stats:succeeded");
            t.IncrementCounter("stats:succeeded");
            t.IncrementCounter("stats:deleted");
            t.AddToSet("recurring-jobs", "a");
            t.AddToSet("recurring-jobs", "b");
            t.AddToSet("retries", "1");
        });
        using (var db = OracleTestDatabase.Open())
        {
            db.Execute($"INSERT INTO {scratch.Prefix}AGGREGATED_COUNTER (ID, KEY_NAME, VALUE) VALUES ({scratch.Prefix}AGG_COUNTER_SEQ.NEXTVAL, 'stats:succeeded', 5)");
        }

        using (var connection = storage.GetConnection())
        {
            connection.AnnounceServer("server-1", new ServerContext { Queues = new[] { "default" }, WorkerCount = 1 });
        }

        var stats = storage.Monitor().GetStatistics();

        Assert.Equal(2, stats.Enqueued);
        Assert.Equal(1, stats.Failed);
        Assert.Equal(1, stats.Processing);
        Assert.Equal(1, stats.Scheduled);
        Assert.Equal(1, stats.Awaiting);
        Assert.Equal(7, stats.Succeeded);
        Assert.Equal(1, stats.Deleted);
        Assert.Equal(2, stats.Recurring);
        Assert.Equal(1, stats.Retries);
        Assert.Equal(1, stats.Servers);
        Assert.Equal(2, stats.Queues);
    }

    [OracleFact]
    public void State_lists_page_order_and_fill_their_dtos()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        var monitoring = storage.Monitor();

        var processing = Enumerable.Range(0, 3).Select(_ => CreateJob(storage, TestStates.Processing("server-a", "worker-1"))).ToList();
        var scheduled = Enumerable.Range(0, 3).Select(_ => CreateJob(storage, new ScheduledState(TimeSpan.FromHours(2)))).ToList();
        var succeeded = Enumerable.Range(0, 3).Select(_ => CreateJob(storage, new SucceededState("result", 10, 20))).ToList();
        var failed = Enumerable.Range(0, 3).Select(_ => CreateJob(storage, new FailedState(new InvalidOperationException(Arabic)) { Reason = "because" })).ToList();
        var deleted = Enumerable.Range(0, 3).Select(_ => CreateJob(storage, new DeletedState())).ToList();

        // Processing, Scheduled: oldest first. Succeeded, Failed, Deleted: newest first. Paging from 1, two items.
        Assert.Equal(processing.Skip(1).Take(2), monitoring.ProcessingJobs(1, 2).Select(x => x.Key));
        Assert.Equal(scheduled.Skip(1).Take(2), monitoring.ScheduledJobs(1, 2).Select(x => x.Key));
        Assert.Equal(succeeded.AsEnumerable().Reverse().Skip(1).Take(2), monitoring.SucceededJobs(1, 2).Select(x => x.Key));
        Assert.Equal(failed.AsEnumerable().Reverse().Skip(1).Take(2), monitoring.FailedJobs(1, 2).Select(x => x.Key));
        Assert.Equal(deleted.AsEnumerable().Reverse().Skip(1).Take(2), monitoring.DeletedJobs(1, 2).Select(x => x.Key));

        var p = monitoring.ProcessingJobs(0, 1).Single().Value;
        Assert.True(p.InProcessingState);
        Assert.Equal("server-a", p.ServerId);
        Assert.NotNull(p.Job);
        Assert.NotNull(p.InvocationData);
        Assert.Equal(DateTimeKind.Utc, p.StartedAt!.Value.Kind);

        var s = monitoring.ScheduledJobs(0, 1).Single().Value;
        Assert.True(s.InScheduledState);
        Assert.InRange(s.EnqueueAt, DateTime.UtcNow.AddHours(1.9), DateTime.UtcNow.AddHours(2.1));
        Assert.NotNull(s.ScheduledAt);

        var ok = monitoring.SucceededJobs(0, 1).Single().Value;
        Assert.True(ok.InSucceededState);
        Assert.Equal(30, ok.TotalDuration);
        Assert.Contains("result", Convert.ToString(ok.Result, CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.NotNull(ok.SucceededAt);

        var f = monitoring.FailedJobs(0, 1).Single().Value;
        Assert.True(f.InFailedState);
        Assert.Equal("because", f.Reason);
        Assert.Equal(Arabic, f.ExceptionMessage);
        Assert.Equal(typeof(InvalidOperationException).FullName, f.ExceptionType);
        Assert.NotNull(f.FailedAt);

        var d = monitoring.DeletedJobs(0, 1).Single().Value;
        Assert.True(d.InDeletedState);
        Assert.NotNull(d.DeletedAt);

        Assert.Equal(3, monitoring.ProcessingCount());
        Assert.Equal(3, monitoring.ScheduledCount());
        Assert.Equal(3, monitoring.SucceededListCount());
        Assert.Equal(3, monitoring.FailedCount());
        Assert.Equal(3, monitoring.DeletedListCount());
        Assert.Empty(monitoring.FailedJobs(10, 5));
        Assert.Empty(monitoring.FailedJobs(0, 0));
    }

    [OracleFact]
    public void Counts_and_pages_are_capped_by_the_dashboard_limit()
    {
        using var scratch = new ScratchStorage(o => o.DashboardJobListLimit = 2);
        for (var i = 0; i < 4; i++)
        {
            CreateJob(scratch.Storage, new FailedState(new InvalidOperationException("x")));
        }

        var monitoring = scratch.Storage.Monitor();
        Assert.Equal(2, monitoring.FailedCount());
        Assert.Equal(2, monitoring.FailedJobs(0, 10).Count);
    }

    [OracleFact]
    public void Jobs_that_cannot_be_loaded_are_listed_with_their_load_exception()
    {
        using var scratch = new ScratchStorage();
        var id = CreateJob(scratch.Storage, new FailedState(new InvalidOperationException("x")));
        using (var db = OracleTestDatabase.Open())
        {
            db.Execute(
                $"UPDATE {scratch.Prefix}JOB SET INVOCATION_DATA = :pPayload WHERE ID = :pId",
                new { pPayload = "{\"t\":\"Missing.Type, Missing.Assembly\",\"m\":\"Run\",\"p\":[]}", pId = long.Parse(id, CultureInfo.InvariantCulture) });
        }

        var monitoring = scratch.Storage.Monitor();
        var listed = monitoring.FailedJobs(0, 10).Single();
        Assert.Equal(id, listed.Key);
        Assert.Null(listed.Value.Job);
        Assert.NotNull(listed.Value.LoadException);

        var details = monitoring.JobDetails(id)!;
        Assert.Null(details.Job);
        Assert.NotNull(details.LoadException);
        Assert.Equal("Missing.Type, Missing.Assembly", details.Properties["DBG_Type"]);
        Assert.True(details.Properties.ContainsKey("DBG_Exception"));
    }

    [OracleFact]
    public void Queue_lists_split_waiting_and_fetched_rows_in_queue_order()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        var monitoring = storage.Monitor();
        var waiting = Enumerable.Range(0, 7).Select(_ => CreateJob(storage, new EnqueuedState("alpha"), "alpha")).ToList();
        var notEnqueued = CreateJob(storage, TestStates.Processing("s", "w"), "alpha");
        CreateJob(storage, new EnqueuedState("beta"), "beta");

        using var connection = storage.GetConnection();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var fetched = connection.FetchNextJob(new[] { "alpha" }, cts.Token);
        Assert.Equal(waiting[0], fetched.JobId);

        Assert.Equal(7, monitoring.EnqueuedCount("alpha"));
        Assert.Equal(1, monitoring.FetchedCount("alpha"));
        Assert.Equal(1, monitoring.EnqueuedCount("beta"));
        Assert.Equal(0, monitoring.EnqueuedCount("missing"));

        var enqueued = monitoring.EnqueuedJobs("alpha", 0, 10);
        Assert.Equal(waiting.Skip(1).Append(notEnqueued), enqueued.Select(x => x.Key));
        Assert.True(enqueued[0].Value.InEnqueuedState);
        Assert.NotNull(enqueued[0].Value.EnqueuedAt);
        Assert.Equal(DateTimeKind.Utc, enqueued[0].Value.EnqueuedAt!.Value.Kind);
        Assert.False(enqueued.Last().Value.InEnqueuedState);
        Assert.Null(enqueued.Last().Value.EnqueuedAt);
        Assert.Equal(ProcessingState.StateName, enqueued.Last().Value.State);
        Assert.Equal(waiting.Skip(3).Take(2), monitoring.EnqueuedJobs("alpha", 2, 2).Select(x => x.Key));

        var fetchedList = monitoring.FetchedJobs("alpha", 0, 10);
        Assert.Equal(new[] { waiting[0] }, fetchedList.Select(x => x.Key));
        Assert.NotNull(fetchedList[0].Value.FetchedAt);
        Assert.Equal(EnqueuedState.StateName, fetchedList[0].Value.State);

        var queues = monitoring.Queues();
        Assert.Equal(new[] { "alpha", "beta" }, queues.Select(x => x.Name));
        Assert.Equal(7, queues[0].Length);
        Assert.Equal(1, queues[0].Fetched);
        Assert.Equal(waiting.Skip(1).Take(5), queues[0].FirstJobs.Select(x => x.Key));

        fetched.RemoveFromQueue();
    }

    [OracleFact]
    public void Awaiting_jobs_are_listed_with_their_parent_state()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        var parent = CreateJob(storage, new EnqueuedState("default"), "default");
        var first = CreateJob(storage, new AwaitingState(parent, new EnqueuedState(), JobContinuationOptions.OnlyOnSucceededState));
        var second = CreateJob(storage, new AwaitingState(parent));

        var monitoring = storage.Monitor();
        Assert.Equal(2, monitoring.AwaitingCount());

        var list = monitoring.AwaitingJobs(0, 10);
        Assert.Equal(new[] { first, second }, list.Select(x => x.Key));
        Assert.True(list[0].Value.InAwaitingState);
        Assert.Equal(EnqueuedState.StateName, list[0].Value.ParentStateName);
        Assert.NotNull(list[0].Value.AwaitingAt);
        Assert.Equal(parent, list[0].Value.StateData["ParentId"]);
    }

    [OracleFact]
    public void JobDetails_has_parameters_history_newest_first_and_times()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        var id = CreateJob(storage, new EnqueuedState("default"));
        Commit(storage, t =>
        {
            t.SetJobState(id, TestStates.Processing("server", "worker"));
            t.SetJobParameter(id, "tenant", "t-7");
            t.SetJobParameter(id, "label", Arabic);
        });

        var details = storage.Monitor().JobDetails(id)!;

        Assert.NotNull(details.Job);
        Assert.Equal(DateTimeKind.Utc, details.CreatedAt!.Value.Kind);
        Assert.NotNull(details.ExpireAt);
        Assert.Equal("t-7", details.Properties["tenant"]);
        Assert.Equal(Arabic, details.Properties["label"]);
        Assert.Equal(new[] { ProcessingState.StateName, EnqueuedState.StateName }, details.History.Select(x => x.StateName));
        Assert.Equal("server", details.History[0].Data["ServerId"]);
        Assert.Equal(DateTimeKind.Utc, details.History[0].CreatedAt.Kind);
        Assert.Null(storage.Monitor().JobDetails("999999999"));
        Assert.Null(storage.Monitor().JobDetails("abc"));
    }

    [OracleFact]
    public void Timelines_read_the_daily_and_hourly_stats_counters()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        var now = DateTime.UtcNow;
        var today = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var yesterday = now.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var hour = now.ToString("yyyy-MM-dd-HH", CultureInfo.InvariantCulture);

        Commit(storage, t =>
        {
            t.IncrementCounter("stats:succeeded:" + today);
            t.IncrementCounter("stats:succeeded:" + today);
            t.IncrementCounter("stats:succeeded:" + yesterday);
            t.IncrementCounter("stats:failed:" + today);
            t.IncrementCounter("stats:deleted:" + today);
            t.IncrementCounter("stats:succeeded:" + hour);
            t.IncrementCounter("stats:failed:" + hour);
            t.IncrementCounter("stats:deleted:" + hour);
        });
        using (var db = OracleTestDatabase.Open())
        {
            db.Execute(
                $"INSERT INTO {scratch.Prefix}AGGREGATED_COUNTER (ID, KEY_NAME, VALUE) VALUES ({scratch.Prefix}AGG_COUNTER_SEQ.NEXTVAL, :pKey, 10)",
                new { pKey = "stats:succeeded:" + today });
        }

        var monitoring = storage.Monitor();
        var daily = monitoring.SucceededByDatesCount();
        Assert.Equal(7, daily.Count);
        Assert.Equal(12, daily[now.Date]);
        Assert.Equal(1, daily[now.Date.AddDays(-1)]);
        Assert.Equal(1, monitoring.FailedByDatesCount()[now.Date]);
        Assert.Equal(1, monitoring.DeletedByDatesCount()[now.Date]);

        var hourly = monitoring.HourlySucceededJobs();
        Assert.Equal(24, hourly.Count);
        Assert.Equal(1, hourly.OrderByDescending(x => x.Key).First().Value);
        Assert.Equal(1, monitoring.HourlyFailedJobs().OrderByDescending(x => x.Key).First().Value);
        Assert.Equal(1, monitoring.HourlyDeletedJobs().OrderByDescending(x => x.Key).First().Value);
    }

    [OracleFact]
    public void Servers_lists_every_announced_server()
    {
        using var scratch = new ScratchStorage();
        using (var connection = scratch.Storage.GetConnection())
        {
            connection.AnnounceServer("b-server", new ServerContext { Queues = new[] { "default" }, WorkerCount = 3 });
            connection.AnnounceServer("a-server", new ServerContext { Queues = new[] { "x", "y" }, WorkerCount = 5 });
        }

        var servers = scratch.Storage.Monitor().Servers();

        Assert.Equal(new[] { "a-server", "b-server" }, servers.Select(x => x.Name));
        Assert.Equal(5, servers[0].WorkersCount);
        Assert.Equal(new[] { "x", "y" }, servers[0].Queues);
        Assert.InRange(servers[0].StartedAt, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(2));
    }
}
