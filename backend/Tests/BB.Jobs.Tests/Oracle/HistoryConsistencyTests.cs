using BB.Jobs.History;
using BB.Jobs.Management;
using BB.Jobs.Scheduling;
using BB.Jobs.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;
using static BB.Jobs.Tests.Support.JobsApiCalls;

namespace BB.Jobs.Tests.Oracle;

/// <summary>
/// PR 9 review finding 7 (docs/plans/BACKGROUND-JOBS-PLAN.md §7 "History and Hangfire"): the run history is written in
/// Hangfire's own transaction, so it never shows a state Hangfire rolled back; a history write that fails while Hangfire
/// commits leaves a repair entry in the same commit, and the reconciler brings the overview, the run details and the
/// allowed actions to the committed state without counting an attempt twice. Faults are injected with
/// <see cref="JobHistoryHooks"/>; the reconciler's own timer is off, the tests run its rounds.
/// </summary>
public sealed class HistoryConsistencyTests(ITestOutputHelper output)
{
    private const string Work = "test.consistency.work";
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(90);
    private static readonly Guid Operator = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [OracleFact]
    public async Task A_history_write_whose_Hangfire_transaction_rolls_back_is_rolled_back_with_it()
    {
        await using var host = await CreateAsync();
        var hooks = host.Services.GetRequiredService<JobHistoryHooks>();
        var scheduled = await StartAsync(host, Work, Operator, new { items = 1 }, DateTimeOffset.UtcNow.AddHours(1));
        await host.WaitForRunAsync(scheduled.RunId, JobRunState.Scheduled, Slow);

        // The cancel's history write succeeds, then Hangfire's commit fails after it.
        hooks.AfterWrite = change =>
        {
            if (change.RunId == scheduled.RunId && change.State == JobRunState.Cancelled)
            {
                throw new SimulatedRollbackException();
            }
        };
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();
        Assert.ThrowsAny<Exception>(() => scheduler.Cancel(scheduled.RunId, "tester"));
        hooks.AfterWrite = null;

        // Hangfire still has it Scheduled, and so has every view of the history.
        Assert.Equal("Scheduled", HangfireState(host.Services, scheduled.RunId));
        var run = (await host.RunAsync(scheduled.RunId))!;
        Assert.Equal((JobRunState.Scheduled, 0, (DateTime?)null), (run.State, run.Attempt, run.FinishedAtUtc));
        var details = await RunDetailsAsync(host, scheduled.RunId, Operator);
        Assert.Equal((JobRunState.Scheduled, new JobRunActionsDto(false, true)), (details.State, details.Actions));
        Assert.DoesNotContain(details.Events, e => e.State == JobRunState.Cancelled);
        var summary = await SummaryAsync(host, Operator);
        Assert.Equal((1, 0), (summary.Scheduled, summary.Failed));
        Assert.Empty(RepairSet(host.Services));
        Assert.Equal(0, host.Services.GetRequiredService<JobHistoryReconciler>().Reconcile());

        // The API acts on the committed state: the cancel goes through now, in both.
        Assert.Equal(System.Net.HttpStatusCode.Accepted, (await PostAsync(host, $"{Base}/runs/{scheduled.RunId}/cancel", Operator)).StatusCode);
        await host.WaitForRunAsync(scheduled.RunId, JobRunState.Cancelled, Slow);
        Assert.Equal("Deleted", HangfireState(host.Services, scheduled.RunId));
        Assert.Equal(new JobRunActionsDto(true, false), (await RunDetailsAsync(host, scheduled.RunId, Operator)).Actions);
    }

    [OracleFact]
    public async Task A_terminal_state_Hangfire_committed_while_the_history_write_failed_is_repaired_without_counting_an_attempt_twice()
    {
        await using var host = await CreateAsync();
        var hooks = host.Services.GetRequiredService<JobHistoryHooks>();

        // Attempt 1 fails and is retried; the history writes of attempt 2's start and of its success fail.
        hooks.BeforeWrite = change =>
        {
            if (change.DefinitionId == Work && ((change.State == JobRunState.Running && change.Attempt == 2) || change.State == JobRunState.Succeeded))
            {
                throw new InvalidOperationException("The run history is unavailable.");
            }
        };
        var accepted = await StartAsync(host, Work, Operator, new { items = 1, failTimes = 1, safeFailure = true });
        var runId = accepted.RunId;
        await Eventually.WaitAsync(() => HangfireState(host.Services, runId) == "Succeeded", Slow, () => "Hangfire to commit Succeeded");
        hooks.BeforeWrite = null;

        // Diverged: Hangfire says Succeeded after 2 attempts; the history is still waiting for attempt 2, and offers a cancel.
        var diverged = (await host.RunAsync(runId))!;
        Assert.Equal(1, diverged.Attempt);
        Assert.Contains(diverged.State, new[] { JobRunState.Scheduled, JobRunState.Queued });
        Assert.Contains(runId, RepairSet(host.Services));
        Assert.Contains(host.Logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains($"state Succeeded of job run {runId}", StringComparison.Ordinal));
        Assert.True((await RunDetailsAsync(host, runId, Operator)).Actions.Cancel);

        // One round repairs it from the committed state.
        var reconciler = host.Services.GetRequiredService<JobHistoryReconciler>();
        Assert.Equal(1, reconciler.Reconcile());
        Assert.Equal(0, reconciler.Reconcile());
        Assert.Empty(RepairSet(host.Services));

        var run = (await host.RunAsync(runId))!;
        Assert.Equal((JobRunState.Succeeded, 2), (run.State, run.Attempt));
        Assert.NotNull(run.FinishedAtUtc);
        Assert.NotNull(run.StartedAtUtc);
        Assert.NotNull(run.ServerName);
        Assert.Null(run.ErrorId);

        var details = await RunDetailsAsync(host, runId, Operator);
        Assert.Equal((JobRunState.Succeeded, 2, new JobRunActionsDto(false, false)), (details.State, details.Attempt, details.Actions));
        Assert.Equal([1, 2], details.Attempts.Select(a => a.Attempt));
        Assert.Equal([JobRunState.Failed, JobRunState.Succeeded], details.Attempts.Select(a => a.Outcome));
        // Attempt 1's safe message and error id survive the rebuild of the events.
        Assert.Equal(WorkJob.SafeMessage, details.Attempts[0].Message);
        Assert.NotNull(details.Attempts[0].ErrorId);
        Assert.Equal(2, details.Events.Count(e => e.State == JobRunState.Running));

        var summary = await SummaryAsync(host, Operator);
        Assert.Equal((0, 0, 0, 1), (summary.Running, summary.Queued, summary.Scheduled, summary.SucceededLast24Hours));

        // Repaired, not run again.
        Assert.Equal(2, host.Recorder.Started.Count(s => s.RunId == runId));
        Assert.Single(host.Recorder.Finished, s => s.RunId == runId);
    }

    private async Task<JobsApiTestHost> CreateAsync()
    {
        var host = await JobsApiTestHost.CreateAsync(
            jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work, retries: 1)),
            output,
            new Dictionary<string, string?> { ["Jobs:History:ReconcileInterval"] = "01:00:00" });
        host.Grant(Operator, JobsApiTestHost.ManagePermission);
        return host;
    }

    /// <summary>Hangfire's commit fails after the history write.</summary>
    private sealed class SimulatedRollbackException() : Exception("Simulated failure of Hangfire's commit.");
}
