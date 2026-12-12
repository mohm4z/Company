using BB.Jobs.OracleStorage.Tests.Support;
using Hangfire;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.OracleStorage.Tests.EndToEnd;

/// <summary>E2E scenario 1: fire-and-forget, delayed and recurring jobs through a real Hangfire server.</summary>
public sealed class Scenario1BasicJobsTests
{
    [OracleFact]
    public void Fire_and_forget_jobs_run_once_and_succeed()
    {
        using var scratch = new ScratchStorage();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var ids = Enumerable.Range(0, 5).Select(_ => client.Enqueue(() => TestJobs.RecordJobId(key, null!))).ToList();

        using (TestServer.Start(scratch.Storage))
        {
            foreach (var id in ids)
            {
                TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName);
            }
        }

        Assert.Equal(ids.OrderBy(x => x), TestJobs.Entries(key).OrderBy(x => x));
        Assert.Equal(
            new[] { EnqueuedState.StateName, ProcessingState.StateName, SucceededState.StateName },
            TestServer.History(scratch.Storage, ids[0]));
        Assert.Equal(5, scratch.Storage.Monitor().GetStatistics().Succeeded);
    }

    [OracleFact]
    public void Delayed_jobs_wait_for_their_time_then_run()
    {
        using var scratch = new ScratchStorage();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var due = DateTime.UtcNow.AddSeconds(4);
        var id = client.Schedule(() => TestJobs.Record(key, "delayed"), due);
        var later = client.Schedule(() => TestJobs.Record(key, "much-later"), TimeSpan.FromHours(1));

        using (TestServer.Start(scratch.Storage))
        {
            Assert.Equal(ScheduledState.StateName, TestServer.StateOf(scratch.Storage, id));
            TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName, TimeSpan.FromSeconds(30));
        }

        // Hangfire scores scheduled jobs in whole seconds ((long)TotalSeconds) and compares them with the database
        // clock, so a job may be enqueued up to one second before its exact due time (as on Hangfire.SqlServer).
        Assert.True(DateTime.UtcNow >= due.AddSeconds(-1.5), $"ran at {DateTime.UtcNow:O}, due {due:O}");
        Assert.Equal(new[] { "delayed" }, TestJobs.Entries(key));
        Assert.Equal(ScheduledState.StateName, TestServer.StateOf(scratch.Storage, later));
        Assert.Equal(
            new[] { ScheduledState.StateName, EnqueuedState.StateName, ProcessingState.StateName, SucceededState.StateName },
            TestServer.History(scratch.Storage, id));
    }

    [OracleFact]
    public void Recurring_jobs_keep_their_time_zone_update_trigger_and_remove()
    {
        using var scratch = new ScratchStorage();
        var manager = new RecurringJobManager(scratch.Storage);
        var key = TestServer.NewKey();
        var riyadh = TimeZoneInfo.FindSystemTimeZoneById("Asia/Riyadh");
        var recurringId = "report-" + key;

        manager.AddOrUpdate(recurringId, () => TestJobs.Record(key, "v1"), "0 9 * * *", new RecurringJobOptions { TimeZone = riyadh });

        using (var connection = scratch.Storage.GetConnection())
        {
            var job = connection.GetRecurringJobs().Single(x => x.Id == recurringId);
            Assert.Equal("0 9 * * *", job.Cron);
            Assert.Equal(riyadh.Id, job.TimeZoneId);
            // 09:00 in Riyadh (UTC+3) is 06:00 UTC.
            Assert.Equal(6, job.NextExecution!.Value.Hour);
            Assert.Equal(0, job.NextExecution.Value.Minute);
        }

        manager.AddOrUpdate(recurringId, () => TestJobs.Record(key, "v2"), "30 10 * * *", new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });

        using (var connection = scratch.Storage.GetConnection())
        {
            var job = connection.GetRecurringJobs().Single(x => x.Id == recurringId);
            Assert.Equal("30 10 * * *", job.Cron);
            Assert.Equal("UTC", job.TimeZoneId);
            Assert.Equal(new object[] { key, "v2" }, job.Job.Args);
        }

        using (TestServer.Start(scratch.Storage))
        {
            var triggered = manager.TriggerJob(recurringId);
            Assert.NotNull(triggered);
            TestServer.WaitForState(scratch.Storage, triggered!, SucceededState.StateName);
        }

        Assert.Equal(new[] { "v2" }, TestJobs.Entries(key));
        using (var connection = scratch.Storage.GetConnection())
        {
            Assert.NotNull(connection.GetRecurringJobs().Single(x => x.Id == recurringId).LastExecution);
        }

        manager.RemoveIfExists(recurringId);
        manager.RemoveIfExists(recurringId);
        using (var connection = scratch.Storage.GetConnection())
        {
            Assert.DoesNotContain(connection.GetRecurringJobs(), x => x.Id == recurringId);
            Assert.Null(connection.GetAllEntriesFromHash("recurring-job:" + recurringId));
        }

        Assert.Equal(0, scratch.Storage.Monitor().GetStatistics().Recurring);
    }

    [OracleFact]
    public void The_recurring_scheduler_fires_a_seconds_cron_on_schedule()
    {
        using var scratch = new ScratchStorage();
        var manager = new RecurringJobManager(scratch.Storage);
        var key = TestServer.NewKey();

        manager.AddOrUpdate("every-2s-" + key, () => TestJobs.Record(key, "tick"), "*/2 * * * * *");

        using (TestServer.Start(scratch.Storage))
        {
            TestServer.WaitUntil(() => TestJobs.CountOf(key, "tick") >= 3, TimeSpan.FromSeconds(40), () => $"Only {TestJobs.CountOf(key, "tick")} ticks.");
            manager.RemoveIfExists("every-2s-" + key);
        }

        Assert.True(TestJobs.CountOf(key, "tick") >= 3);
    }
}
