using System.Net;
using BB.Jobs.Definitions;
using BB.Jobs.History;
using BB.Jobs.Management;
using BB.Jobs.Scheduling;
using BB.Jobs.Tests.Support;
using Hangfire;
using Hangfire.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using static BB.Jobs.Tests.Support.JobsApiCalls;

namespace BB.Jobs.Tests.Oracle;

/// <summary>
/// PR 9 review finding 6 (docs/plans/BACKGROUND-JOBS-PLAN.md §12 "Pause and resume"): every change of a recurring schedule,
/// a pod's sync or an operator's pause, holds the definition's JOB_SCHEDULES row lock and reads the flag under it, so a
/// replica's stale read is never applied after a pause of another replica. Two hosts on the same tables are the two
/// replicas; a hook stops the sync of one of them right after it read the flag.
/// </summary>
public sealed class ScheduleSyncAcrossPodsTests(ITestOutputHelper output)
{
    private const string Recurring = "test.schedule.hourly";
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(90);
    private static readonly Guid Operator = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Dictionary<string, string?> NoPeriodicSync = new() { ["Jobs:Server:ScheduleSyncInterval"] = "01:00:00" };

    [OracleFact]
    public async Task A_startup_sync_that_overlaps_a_pause_on_another_replica_leaves_the_definition_paused_and_resume_restores_its_next_run()
    {
        await using var replicaA = await JobsApiTestHost.CreateAsync(Configure, output, NoPeriodicSync);
        replicaA.Grant(Operator, JobsApiTestHost.ManagePermission);
        await Eventually.WaitAsync(() => RecurringIds(replicaA.Services).Contains(Recurring), Slow, () => $"{Recurring} to be registered");
        await using var replicaB = await JobsTestHost.CreateAsync(Configure, NoPeriodicSync, migrate: false, start: false, output: output, sharedPrefix: replicaA.Prefix);

        // Replica B starts: its sync locks the definition, reads "not paused", and stops there.
        var hooks = replicaB.Services.GetRequiredService<RecurringJobSyncHooks>();
        var read = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hooks.BeforeApply = async (definitionId, paused) =>
        {
            if (definitionId != Recurring)
            {
                return;
            }

            hooks.BeforeApply = null;
            read.SetResult(paused);
            await release.Task;
        };
        var startupSync = Task.Run(() => replicaB.Services.GetRequiredService<RecurringJobRegistrar>().SyncAsync(CancellationToken.None, atStart: true));
        Assert.False(await read.Task.WaitAsync(Slow));

        // An operator pauses it on replica A meanwhile: the pause waits for B's lock instead of passing B's stale read.
        var pause = PostAsync(replicaA, $"{Base}/definitions/{Recurring}/pause", Operator);
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.False(pause.IsCompleted, "The pause did not wait for the other replica's sync.");

        release.SetResult();
        await startupSync.WaitAsync(Slow);
        Assert.Equal(HttpStatusCode.NoContent, (await pause.WaitAsync(Slow)).StatusCode);

        // Both done: paused in Oracle, absent from Hangfire's active recurring jobs, and the API says so.
        Assert.True(await PausedAsync(replicaA));
        Assert.DoesNotContain(Recurring, RecurringIds(replicaA.Services));
        Assert.Empty(ActiveRecurringJobs(replicaA.Services, Recurring));
        var paused = await GetAsync<JobDefinitionDto>(replicaA, $"{Base}/definitions/{Recurring}", Operator);
        Assert.Equal((true, (DateTime?)null), (paused.Paused, paused.NextRunAtUtc));

        // Later syncs of either replica keep it so.
        await replicaB.Services.GetRequiredService<RecurringJobRegistrar>().SyncAsync(CancellationToken.None);
        await replicaA.Services.GetRequiredService<IRecurringJobSync>().SyncAsync(CancellationToken.None);
        Assert.DoesNotContain(Recurring, RecurringIds(replicaA.Services));

        // Resume restores the next occurrence.
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(replicaA, $"{Base}/definitions/{Recurring}/resume", Operator)).StatusCode);
        Assert.False(await PausedAsync(replicaA));
        var job = Assert.Single(ActiveRecurringJobs(replicaA.Services, Recurring));
        Assert.NotNull(job.NextExecution);
        Assert.InRange(job.NextExecution!.Value, DateTime.UtcNow, DateTime.UtcNow.AddHours(1).AddMinutes(1));
        var resumed = await GetAsync<JobDefinitionDto>(replicaA, $"{Base}/definitions/{Recurring}", Operator);
        Assert.Equal((false, job.NextExecution), (resumed.Paused, resumed.NextRunAtUtc));
    }

    [OracleFact]
    public async Task A_scheduled_occurrence_created_after_its_definition_was_paused_is_skipped_by_the_dispatcher()
    {
        const string EveryTwoSeconds = "test.schedule.fast";
        var definition = TestDefinitions.Work(EveryTwoSeconds) with { Kind = JobKind.Recurring, Cron = "*/2 * * * * *" };
        await using var host = await JobsTestHost.CreateAsync(jobs => jobs.Add<WorkJob, WorkInput>(definition), NoPeriodicSync, start: false, output: output);
        await host.WithDbAsync(async db =>
        {
            db.Add(new JobSchedule(EveryTwoSeconds, paused: true, "tester", DateTime.UtcNow));
            return await db.SaveChangesAsync();
        });
        await host.StartAsync();
        // The startup sync handles the definitions in id order; wait until it has handled (removed) this one.
        await Eventually.WaitAsync(
            () => host.Logs.Entries.Any(e => e.Message.Contains($"{EveryTwoSeconds} is not scheduled", StringComparison.Ordinal)),
            Slow,
            () => "the startup sync");

        // Hangfire still has the schedule (a pause not yet applied there): its new occurrences start and end as Skipped.
        var registry = host.Services.GetRequiredService<JobDefinitionRegistry>();
        host.Services.GetRequiredService<IRecurringJobStore>().AddOrUpdate(registry.Recurring.Single(d => d.Id == EveryTwoSeconds));
        await Eventually.WaitAsync(async () => (await host.RunsAsync(EveryTwoSeconds)).Any(r => r.State == JobRunState.Skipped), Slow, () => "a skipped occurrence");

        Assert.Empty(host.Recorder.Started);
        Assert.Contains(host.Logs.Entries, e => e.Message.Contains("its recurring definition was paused", StringComparison.Ordinal));
        var skipped = (await host.RunsAsync(EveryTwoSeconds)).First(r => r.State == JobRunState.Skipped);
        Assert.Equal(JobTrigger.Recurring, skipped.Trigger);
    }

    private static void Configure(JobsBuilder jobs) =>
        jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Recurring) with { Kind = JobKind.Recurring, Cron = "0 * * * *" });

    private static Task<bool> PausedAsync(JobsApiTestHost host) =>
        host.WithDbAsync(async db => (await db.Set<JobSchedule>().AsNoTracking().SingleAsync(s => s.DefinitionId == Recurring)).Paused);

    /// <summary>Hangfire's recurring jobs with this id that are not removed.</summary>
    private static List<RecurringJobDto> ActiveRecurringJobs(IServiceProvider services, string id)
    {
        using var connection = services.GetRequiredService<JobStorage>().GetConnection();
        return [.. connection.GetRecurringJobs([id]).Where(j => !j.Removed)];
    }
}
