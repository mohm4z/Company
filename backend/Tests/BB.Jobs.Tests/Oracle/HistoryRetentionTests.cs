using System.Net;
using BB.Jobs.Definitions;
using BB.Jobs.History;
using BB.Jobs.Scheduling;
using BB.Jobs.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using static BB.Jobs.Tests.Support.JobsApiCalls;

namespace BB.Jobs.Tests.Oracle;

/// <summary>
/// PR 9 review finding 3 (docs/plans/BACKGROUND-JOBS-PLAN.md §7 "Retention"): the history purge deletes finished runs by when
/// they finished, and an unfinished run only after Hangfire confirms it has no such job. A run scheduled months ahead
/// stays visible and cancellable through the API and never runs. The worker's clock (<see cref="ShiftedTimeProvider"/>)
/// is moved past the retention; Hangfire keeps the real clock, so the far run never comes due during the test.
/// </summary>
public sealed class HistoryRetentionTests(ITestOutputHelper output)
{
    private const string Work = "test.retention.work";
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(90);
    private static readonly Guid Operator = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [OracleFact]
    public async Task A_run_scheduled_180_days_ahead_survives_the_purge_past_day_90_stays_cancellable_and_never_runs_while_old_finished_runs_go()
    {
        var clock = new ShiftedTimeProvider();
        await using var host = await JobsApiTestHost.CreateAsync(
            jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work)),
            output,
            new Dictionary<string, string?> { ["Jobs:History:Days"] = "90", ["Jobs:History:ReconcileInterval"] = "01:00:00" },
            services => services.AddSingleton<TimeProvider>(clock));
        host.Grant(Operator, JobsApiTestHost.ManagePermission);
        var day0 = clock.GetUtcNow().UtcDateTime;

        // Day 0: a run that finishes now, and one scheduled 180 days ahead, both through the API.
        var finished = await StartAsync(host, Work, Operator, new { items = 1 });
        await host.WaitForRunAsync(finished.RunId, JobRunState.Succeeded, Slow);
        var future = await StartAsync(host, Work, Operator, new { items = 1 }, clock.GetUtcNow().AddDays(180));
        await host.WaitForRunAsync(future.RunId, JobRunState.Scheduled, Slow);

        // Rows only the history has: an unfinished run Hangfire never had (an orphan, untouched for 120 days), and a run
        // created 200 days ago that finished on day 10 (kept: retention counts from the finish).
        await host.WithDbAsync(async db =>
        {
            db.Add(Row("orphan-1", JobRunState.Queued, createdAtUtc: day0.AddDays(-120), atUtc: day0.AddDays(-120)));
            db.Add(Row("long-run", JobRunState.Succeeded, createdAtUtc: day0.AddDays(-200), atUtc: day0.AddDays(10)));
            return await db.SaveChangesAsync();
        });

        // Day 91: the purge, with the default 90 days.
        clock.Offset = TimeSpan.FromDays(91);
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();
        var purgeRun = scheduler.Enqueue(PlatformJobs.HistoryPurgeId(JobsTestHost.ServiceName), new JobHistoryPurgeInput());
        var purge = await host.WaitForRunAsync(purgeRun, JobRunState.Succeeded, Slow);
        Assert.Equal(2, purge.ProgressDone);

        // The old finished run and the orphan are gone; the long run finished within the retention stays.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host, HttpMethod.Get, $"{Base}/runs/{finished.RunId}", Operator)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host, HttpMethod.Get, $"{Base}/runs/orphan-1", Operator)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, $"{Base}/runs/long-run", Operator)).StatusCode);

        // The far run is still there, scheduled, counted, and cancellable.
        var details = await RunDetailsAsync(host, future.RunId, Operator);
        Assert.Equal((JobRunState.Scheduled, new Management.JobRunActionsDto(false, true)), (details.State, details.Actions));
        Assert.InRange(details.ScheduledForUtc!.Value, day0.AddDays(179), day0.AddDays(181));
        Assert.Equal(1, (await SummaryAsync(host, Operator)).Scheduled);
        Assert.Equal("Scheduled", HangfireState(host.Services, future.RunId));

        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(host, $"{Base}/runs/{future.RunId}/cancel", Operator)).StatusCode);
        var cancelled = await host.WaitForRunAsync(future.RunId, JobRunState.Cancelled, Slow);
        Assert.Equal(0, cancelled.Attempt);
        Assert.Equal("Deleted", HangfireState(host.Services, future.RunId));

        // It never ran.
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.DoesNotContain(host.Recorder.Started, s => s.RunId == future.RunId);
        Assert.DoesNotContain(await EventsAsync(host, future.RunId), e => e.State == JobRunState.Running);
    }

    private static JobRun Row(string runId, JobRunState state, DateTime createdAtUtc, DateTime atUtc)
    {
        var change = new JobStateChange(runId, Work, JobTrigger.Manual, Guid.NewGuid(), "{}", null, createdAtUtc, state, atUtc, null, 0);
        var run = JobRun.Create(change);
        run.Apply(change, atUtc);
        return run;
    }

    private static Task<List<JobRunEvent>> EventsAsync(JobsApiTestHost host, string runId) =>
        host.WithDbAsync(db => db.Set<JobRunEvent>().AsNoTracking().Where(e => e.RunId == runId).ToListAsync());
}
