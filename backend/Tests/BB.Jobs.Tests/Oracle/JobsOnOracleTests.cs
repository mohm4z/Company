using System.Text.RegularExpressions;
using BB.Jobs.Errors;
using BB.Domain.Errors;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Hosting;
using BB.Jobs.Scheduling;
using BB.Jobs.Tests.Support;
using Hangfire;
using Hangfire.Oracle.Core.Schema;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace BB.Jobs.Tests.Oracle;

/// <summary>
/// A worker of the test service on Oracle (<c>COMPANY_ORACLE_TEST_CONNECTION</c>): Hangfire on the hardened storage,
/// the dispatcher, the filters, the lock, the registrar and the history in JOB_RUNS / JOB_RUN_EVENTS, end to end.
/// Each test has its own table prefix and drops it.
/// </summary>
public sealed partial class JobsOnOracleTests(ITestOutputHelper output)
{
    private const string Work = "test.e2e.work";
    private const string Recurring = "test.e2e.recurring";
    private const string Wait = "test.e2e.wait";
    private const string Single = "test.e2e.single";

    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(90);

    /// <summary>The J3 "done when": a recurring, a delayed and a fire-and-forget job, with their states and progress.</summary>
    [OracleFact]
    public async Task A_worker_runs_recurring_delayed_and_fire_and_forget_jobs_and_records_their_history()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs =>
        {
            jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work));
            jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Recurring, allowConcurrent: false) with
            {
                Kind = JobKind.Recurring,
                Cron = "*/2 * * * * *",
            });
        }, output: output);
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();
        var operation = Guid.NewGuid();

        var now = scheduler.Enqueue(Work, new WorkInput(Items: 5), new JobRunRequest(RequestedBy: "tester", OperationId: operation));
        var later = scheduler.Schedule(Work, DateTimeOffset.UtcNow.AddSeconds(3), new WorkInput(Items: 4));

        // Fire and forget.
        var run = await host.WaitForRunAsync(now, JobRunState.Succeeded, Slow);
        Assert.Equal(Work, run.DefinitionId);
        Assert.Equal(JobTrigger.Manual, run.Trigger);
        Assert.Equal(operation, run.OperationId);
        Assert.Equal("tester", run.RequestedBy);
        Assert.Contains("\"items\":5", run.InputJson, StringComparison.Ordinal);
        Assert.Equal(1, run.Attempt);
        AssertProgress(run, 5);
        AssertFinished(run);
        Assert.Equal([JobRunState.Queued, JobRunState.Running, JobRunState.Succeeded], await StatesAsync(host, now));
        Assert.Contains(host.Recorder.Finished, s => s.RunId == now && s.OperationId == operation && s.RequestedBy == "tester");

        // Delayed.
        var delayed = await host.WaitForRunAsync(later, JobRunState.Succeeded, Slow);
        Assert.Equal(JobTrigger.Scheduled, delayed.Trigger);
        Assert.NotNull(delayed.ScheduledForUtc);
        Assert.True(delayed.StartedAtUtc >= delayed.ScheduledForUtc!.Value.AddSeconds(-1), "A delayed run starts at its time, not before.");
        Assert.True(delayed.ScheduledForUtc > delayed.CreatedAtUtc.AddSeconds(2));
        AssertProgress(delayed, 4);
        AssertFinished(delayed);
        Assert.Equal([JobRunState.Scheduled, JobRunState.Running, JobRunState.Succeeded], await StatesAsync(host, later));

        // Recurring (registered at start, every 2 s, through the real JOB_LOCK as it is not concurrent).
        JobRun? recurring = null;
        await Eventually.WaitAsync(
            async () => (recurring = (await host.RunsAsync(Recurring)).FirstOrDefault(r => r.State == JobRunState.Succeeded)) is not null,
            Slow,
            () => "a succeeded run of the recurring definition");
        Assert.Equal(JobTrigger.Recurring, recurring!.Trigger);
        Assert.Equal("{}", recurring.InputJson);
        AssertProgress(recurring, 3);
        AssertFinished(recurring);
        Assert.Equal([JobRunState.Queued, JobRunState.Running, JobRunState.Succeeded], await StatesAsync(host, recurring.RunId));

        Assert.Empty(host.Logs.At(LogLevel.Error));
    }

    [OracleFact]
    public async Task A_failed_attempt_is_retried_with_an_error_id_and_no_detail_in_the_history()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work, retries: 2)), output: output);
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        var runId = scheduler.Enqueue(Work, new WorkInput(FailTimes: 1));

        var run = await host.WaitForRunAsync(runId, JobRunState.Succeeded, Slow);
        Assert.Equal(2, run.Attempt);
        Assert.Null(run.ErrorId);
        Assert.Null(run.ErrorMessage);
        AssertProgress(run, 3);

        var events = await host.EventsAsync(runId);
        Assert.Equal(
            [JobRunState.Queued, JobRunState.Running, JobRunState.Scheduled, JobRunState.Running, JobRunState.Succeeded],
            WithoutQueuedAfterScheduled(events.Select(e => e.State)));
        var retry = events.Single(e => e.State == JobRunState.Scheduled);
        Assert.StartsWith("Retry attempt 1 of 2: ", retry.Reason, StringComparison.Ordinal);
        Assert.Matches(ErrorIdPattern(), retry.ErrorId!);
        Assert.Equal(1, retry.Attempt);
        Assert.Equal(2, events[^1].Attempt);
        Assert.DoesNotContain(events, e => e.Reason?.Contains("hunter2", StringComparison.Ordinal) == true);

        // The log line of the failure carries the same error id, and the detail.
        var failure = Assert.Single(host.Logs.At(LogLevel.Error));
        Assert.Equal(retry.ErrorId, failure.Properties["error.id"]);
        Assert.Contains("hunter2", failure.Exception?.Message, StringComparison.Ordinal);
    }

    [OracleFact]
    public async Task A_run_out_of_retries_is_failed_and_an_operator_retry_runs_it_again()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work, retries: 0)), output: output);
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        var runId = scheduler.Enqueue(Work, new WorkInput(FailTimes: 1, SafeFailure: true));

        var failed = await host.WaitForRunAsync(runId, JobRunState.Failed, Slow);
        Assert.Equal(WorkJob.SafeMessage, failed.ErrorMessage);
        Assert.Matches(ErrorIdPattern(), failed.ErrorId!);
        // A JobFailedException without a use case's errors records the platform's code (docs/plans/ERROR-HANDLING-PLAN.md E5).
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, failed.ErrorCode);
        Assert.NotNull(failed.FinishedAtUtc);
        Assert.False(scheduler.Cancel(runId, "tester"), "A failed run cannot be cancelled.");

        Assert.True(scheduler.Retry(runId, "tester"));

        var retried = await host.WaitForRunAsync(runId, JobRunState.Succeeded, Slow);
        Assert.Equal(2, retried.Attempt);
        Assert.Null(retried.ErrorId);
        Assert.Null(retried.ErrorCode);
        var events = await host.EventsAsync(runId);
        Assert.Equal(
            [JobRunState.Queued, JobRunState.Running, JobRunState.Failed, JobRunState.Queued, JobRunState.Running, JobRunState.Succeeded],
            events.Select(e => e.State));
        Assert.Equal(failed.ErrorId, events[2].ErrorId);
        Assert.Equal("Retried by tester", events[3].Reason);
        Assert.False(scheduler.Retry(runId, "tester"), "A succeeded run cannot be retried.");
    }

    [OracleFact]
    public async Task An_unknown_definition_or_bad_input_fails_at_once_without_retries()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work, retries: 3)), output: output);
        var client = host.Services.GetRequiredService<IBackgroundJobClient>();

        // As a job left in the storage by an older version of the worker would be.
        var unknown = client.Create(DispatcherJob.Create("test.e2e.removed", "{}", JobDefinition.DefaultQueue), new EnqueuedState());
        var badInput = client.Create(DispatcherJob.Create(Work, "{\"items\":5000}", JobDefinition.DefaultQueue), new EnqueuedState());

        var unknownRun = await host.WaitForRunAsync(unknown, JobRunState.Failed, Slow);
        Assert.Contains("test.e2e.removed", unknownRun.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(1, unknownRun.Attempt);
        Assert.Equal(JobErrorCodes.Definition.NotFound.Code, unknownRun.ErrorCode);
        var badRun = await host.WaitForRunAsync(badInput, JobRunState.Failed, Slow);
        Assert.Equal(1, badRun.Attempt);
        Assert.NotNull(badRun.ErrorId);
        Assert.Equal(JobErrorCodes.Run.Input.Invalid.Code, badRun.ErrorCode);

        // Give a retry the time it would need (1 s delay, 1 s polling): none comes.
        await Task.Delay(TimeSpan.FromSeconds(4));
        Assert.DoesNotContain(await host.EventsAsync(badInput), e => e.State == JobRunState.Scheduled);
        Assert.Equal(JobRunState.Failed, (await host.RunAsync(badInput))!.State);
        Assert.DoesNotContain(host.Recorder.Started, s => s.RunId == badInput);
    }

    [OracleFact]
    public async Task A_second_run_of_a_non_concurrent_definition_is_skipped_through_JOB_LOCK()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs => jobs.Add<WaitJob, WaitInput>(TestDefinitions.Wait(Single, allowConcurrent: false)), output: output);
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        var first = scheduler.Enqueue(Single, new WaitInput(Ms: 5000));
        await host.WaitForRunAsync(first, JobRunState.Running, Slow);
        await Eventually.WaitAsync(() => host.Recorder.Started.Any(s => s.RunId == first), Slow, () => "the first run to hold the lock");
        var second = scheduler.Enqueue(Single, new WaitInput(Ms: 10));

        var skipped = await host.WaitForRunAsync(second, JobRunState.Skipped, Slow);
        Assert.NotNull(skipped.FinishedAtUtc);
        Assert.DoesNotContain(host.Recorder.Started, s => s.RunId == second);
        await host.WaitForRunAsync(first, JobRunState.Succeeded, Slow);
        Assert.Equal([JobRunState.Queued, JobRunState.Running, JobRunState.Skipped], await StatesAsync(host, second));
    }

    [OracleFact]
    public async Task A_run_past_its_timeout_is_cancelled_and_failed()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs => jobs.Add<WaitJob, WaitInput>(TestDefinitions.Wait(Wait, timeout: TimeSpan.FromSeconds(2))), output: output);
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        var runId = scheduler.Enqueue(Wait, new WaitInput(Ms: 60_000));

        var run = await host.WaitForRunAsync(runId, JobRunState.Failed, Slow);
        Assert.Equal($"The run of '{Wait}' did not finish within its timeout of 2 s.", run.ErrorMessage);
        Assert.Contains(host.Recorder.Cancelled, s => s.RunId == runId);
        Assert.True(run.FinishedAtUtc - run.StartedAtUtc < TimeSpan.FromSeconds(20));
    }

    [OracleFact]
    public async Task An_operator_cancel_stops_a_running_job()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs => jobs.Add<WaitJob, WaitInput>(TestDefinitions.Wait(Wait)), output: output);
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        var runId = scheduler.Enqueue(Wait, new WaitInput(Ms: 120_000));
        await host.WaitForRunAsync(runId, JobRunState.Running, Slow);
        await Eventually.WaitAsync(() => host.Recorder.Started.Any(s => s.RunId == runId), Slow, () => "the job to start");

        Assert.True(scheduler.Cancel(runId, "tester"));

        var run = await host.WaitForRunAsync(runId, JobRunState.Cancelled, Slow);
        Assert.NotNull(run.FinishedAtUtc);
        Assert.Null(run.ErrorId);
        await Eventually.WaitAsync(() => host.Recorder.Cancelled.Any(s => s.RunId == runId), Slow, () => "the job's token to be cancelled");
        Assert.Equal("Cancelled by tester", (await host.EventsAsync(runId))[^1].Reason);
        Assert.Empty(host.Logs.At(LogLevel.Error));
    }

    [OracleFact]
    public async Task A_paused_recurring_definition_is_not_registered()
    {
        await using var host = await JobsTestHost.CreateAsync(
            jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Recurring) with { Kind = JobKind.Recurring, Cron = "*/2 * * * * *" }),
            start: false, output: output);
        await host.WithDbAsync(async db =>
        {
            db.Add(new JobSchedule(Recurring, paused: true, "tester", DateTime.UtcNow));
            return await db.SaveChangesAsync();
        });

        await host.StartAsync();

        var purge = PlatformJobs.HistoryPurgeId(JobsTestHost.ServiceName);
        var storage = host.Services.GetRequiredService<JobStorage>();
        HashSet<string> registered = [];
        await Eventually.WaitAsync(
            () =>
            {
                using var connection = storage.GetConnection();
                registered = connection.GetAllItemsFromSet("recurring-jobs");
                return registered.Contains(purge);
            },
            Slow,
            () => "the registrar to register the purge job");
        Assert.DoesNotContain(Recurring, registered);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Empty(await host.RunsAsync(Recurring));
    }

    [OracleFact]
    public async Task The_history_purge_deletes_old_runs_and_their_events_in_batches()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work)), output: output);
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();
        var old = DateTime.UtcNow.AddDays(-120);
        await host.WithDbAsync(async db =>
        {
            for (var index = 0; index < 5; index++)
            {
                var change = new JobStateChange($"old-{index}", Work, JobTrigger.Manual, Guid.NewGuid(), "{}", null, old, JobRunState.Succeeded, old, null, 1);
                db.Add(Run(change));
                db.Add(new JobRunEvent(change.RunId, old, JobRunState.Succeeded, 1, null, null));
            }

            // Old but still running: kept until its last update is old too.
            var running = new JobStateChange("old-running", Work, JobTrigger.Manual, Guid.NewGuid(), "{}", null, old, JobRunState.Running, DateTime.UtcNow, null, 1);
            db.Add(Run(running));
            return await db.SaveChangesAsync();
        });
        var recent = scheduler.Enqueue(Work, new WorkInput(Items: 1));
        await host.WaitForRunAsync(recent, JobRunState.Succeeded, Slow);

        var purgeRun = scheduler.Enqueue(PlatformJobs.HistoryPurgeId(JobsTestHost.ServiceName), new JobHistoryPurgeInput(BatchSize: 2));

        var purge = await host.WaitForRunAsync(purgeRun, JobRunState.Succeeded, Slow);
        Assert.Equal("runs", purge.ProgressStep);
        Assert.Equal(5, purge.ProgressDone);
        var left = await host.WithDbAsync(db => db.Set<JobRun>().AsNoTracking().Select(r => r.RunId).ToListAsync());
        Assert.DoesNotContain(left, id => id.StartsWith("old-", StringComparison.Ordinal) && id != "old-running");
        Assert.Contains("old-running", left);
        Assert.Contains(recent, left);
        Assert.Empty(await host.EventsAsync("old-0"));
        Assert.NotEmpty(await host.EventsAsync(recent));
    }

    [OracleFact]
    public async Task Migrate_creates_the_storage_objects_once_and_readiness_follows_the_schema_version()
    {
        string prefix;
        await using (var host = await JobsTestHost.CreateAsync(jobs => { }, migrate: false, start: false, output: output))
        {
            prefix = host.Prefix;
            var health = host.Services.GetRequiredService<HealthCheckService>();

            var before = await health.CheckHealthAsync(c => c.Tags.Contains("ready"));
            Assert.Equal(HealthStatus.Unhealthy, before.Status);
            Assert.Contains("--migrate", before.Entries["jobs-storage"].Description, StringComparison.Ordinal);

            await host.MigrateAsync();
            await host.Services.MigrateJobStorageAsync(CancellationToken.None);

            var after = await health.CheckHealthAsync(c => c.Tags.Contains("ready"));
            Assert.Equal(HealthStatus.Healthy, after.Status);
            Assert.Contains(prefix + "JOB", OracleJobsDatabase.Objects(prefix));
            Assert.Contains(prefix + JobRunConfiguration.TableName, OracleJobsDatabase.Objects(prefix));
        }

        Assert.Empty(OracleJobsDatabase.Objects(prefix));
    }

    /// <summary>
    /// PR 9 review finding 9: an older build pointed at a schema a newer build migrated neither restamps it through
    /// --migrate nor becomes ready, and its readiness message does not suggest --migrate.
    /// </summary>
    [OracleFact]
    public async Task Migrate_and_readiness_refuse_a_job_storage_schema_newer_than_this_build()
    {
        await using var host = await JobsTestHost.CreateAsync(jobs => { }, migrate: true, start: false, output: output);
        var newer = OracleSchemaManager.CurrentSchemaVersion + 1;
        using (var db = OracleJobsDatabase.Open())
        using (var command = db.CreateCommand())
        {
            command.CommandText = $"UPDATE {host.Prefix}HASH SET VALUE = :pValue WHERE KEY_NAME = 'schema:version' AND FIELD = 'Version'";
            command.Parameters.Add(new global::Oracle.ManagedDataAccess.Client.OracleParameter("pValue", newer.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        var objects = OracleJobsDatabase.Objects(host.Prefix);
        var health = host.Services.GetRequiredService<HealthCheckService>();
        var ready = await health.CheckHealthAsync(c => c.Tags.Contains("ready"));
        Assert.Equal(HealthStatus.Unhealthy, ready.Status);
        var description = ready.Entries["jobs-storage"].Description!;
        Assert.Contains($"schema version {newer}, newer than this build supports", description, StringComparison.Ordinal);
        Assert.DoesNotContain("--migrate", description, StringComparison.Ordinal);

        var error = await Assert.ThrowsAsync<SchemaVersionNotSupportedException>(() => host.Services.MigrateJobStorageAsync(CancellationToken.None));
        Assert.Equal(newer, error.InstalledVersion);

        using (var db = OracleJobsDatabase.Open())
        {
            Assert.Equal(newer, OracleSchemaManager.GetSchemaVersion(db, host.Prefix));
        }

        Assert.Equal(objects, OracleJobsDatabase.Objects(host.Prefix));
    }

    private static JobRun Run(JobStateChange change)
    {
        var run = JobRun.Create(change);
        run.Apply(change, change.AtUtc);
        return run;
    }

    private static async Task<JobRunState[]> StatesAsync(JobsTestHost host, string runId) =>
        WithoutQueuedAfterScheduled((await host.EventsAsync(runId)).Select(e => e.State));

    /// <summary>
    /// Hangfire 1.8's delayed scheduler moves a due Scheduled job straight into its queue on this storage
    /// (<c>JobQueueProperty</c>), without an Enqueued state, so the history goes Scheduled → Running. Should it ever go
    /// through the state machine instead, a Queued event appears in between; both are right.
    /// </summary>
    private static JobRunState[] WithoutQueuedAfterScheduled(IEnumerable<JobRunState> states)
    {
        var list = states.ToList();
        return [.. list.Where((state, index) => !(state == JobRunState.Queued && index > 0 && list[index - 1] == JobRunState.Scheduled))];
    }

    private static void AssertProgress(JobRun run, int items)
    {
        Assert.Equal("items", run.ProgressStep);
        Assert.Equal(items, run.ProgressDone);
        Assert.Equal(items, run.ProgressTotal);
        Assert.NotNull(run.ProgressAtUtc);
    }

    private static void AssertFinished(JobRun run)
    {
        Assert.NotNull(run.StartedAtUtc);
        Assert.NotNull(run.FinishedAtUtc);
        Assert.True(run.FinishedAtUtc >= run.StartedAtUtc);
        Assert.False(string.IsNullOrEmpty(run.ServerName));
        Assert.Matches("^[0-9a-f]{32}$", run.TraceId!);
        Assert.Null(run.ErrorId);
    }

    [GeneratedRegex("^[0-9A-Z]{4}-[0-9A-Z]{4}$")]
    private static partial Regex ErrorIdPattern();
}
