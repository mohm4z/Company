using System.ComponentModel.DataAnnotations;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Jobs.History;

/// <summary>Input of <c>&lt;service&gt;.jobs.history-purge</c>; null values take <c>Jobs:History</c>.</summary>
/// <param name="OlderThanDays">Runs that finished longer ago are deleted (default <c>Jobs:History:Days</c>, 90).</param>
/// <param name="BatchSize">Runs per batch and transaction (default <c>Jobs:History:PurgeBatchSize</c>, 1,000).</param>
public sealed record JobHistoryPurgeInput(
    [property: Range(1, 3650)] int? OlderThanDays = null,
    [property: Range(1, 10_000)] int? BatchSize = null);

/// <summary>
/// <c>&lt;service&gt;.jobs.history-purge</c> (D17, §7 "Retention"): deletes JOB_RUNS and their JOB_RUN_EVENTS older
/// than the retention, batch by batch, each batch in its own transaction, so a stopped run resumes where it was. Every
/// worker has it; <see cref="PlatformJobs"/> builds its definition.
/// <para>
/// PR 9 review finding 3: retention counts from when a run <b>finished</b>, and only finished runs are deleted. An
/// unfinished run nobody touched for the retention period (a run scheduled months ahead, or one whose history missed a
/// state) is first reconciled with Hangfire (<see cref="JobHistoryReconciler.Repair"/>): Hangfire still has it unfinished
/// → it stays, visible and cancellable; Hangfire finished it → its row takes that state and finish time (and is purged
/// with the finished runs if that is old enough); Hangfire has no such job → it is deleted, it is not a run.
/// </para>
/// </summary>
internal sealed partial class JobHistoryPurgeJob(
    IJobHistoryStore store,
    JobHistoryReconciler reconciler,
    IOptions<JobsOptions> options,
    TimeProvider timeProvider,
    ILogger<JobHistoryPurgeJob> logger) : IJob<JobHistoryPurgeInput>
{
    public async Task ExecuteAsync(JobHistoryPurgeInput input, JobContext context, CancellationToken cancellationToken)
    {
        var settings = options.Value.History;
        var days = input.OlderThanDays ?? settings.Days;
        var batchSize = input.BatchSize ?? settings.PurgeBatchSize;
        var cutoff = timeProvider.GetUtcNow().UtcDateTime.AddDays(-days);

        // First the unfinished runs untouched since the cutoff, through Hangfire (one batch of ids at a time).
        long deleted = 0;
        string? after = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stale = await store.StaleRunsAsync(cutoff, after, batchSize, cancellationToken);
            foreach (var runId in stale)
            {
                var repair = reconciler.Repair(runId);
                if (repair == JobRunRepair.Deleted)
                {
                    deleted++;
                }
                else if (repair == JobRunRepair.Repaired)
                {
                    Reconciled(logger, runId);
                }
            }

            if (stale.Count < batchSize)
            {
                break;
            }

            after = stale[^1];
        }

        // Then the finished runs, by when they finished.
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await store.PurgeBatchAsync(cutoff, batchSize, cancellationToken);
            deleted += batch;
            await context.ReportProgressAsync("runs", deleted, cancellationToken: cancellationToken);
            if (batch < batchSize)
            {
                break;
            }
        }

        Purged(logger, deleted, days);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Deleted {Deleted} job runs finished more than {Days} days ago (or unknown to the job engine) with their events")]
    private static partial void Purged(ILogger logger, long deleted, int days);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Run {RunId} was untouched for the retention period; its history now follows the job engine")]
    private static partial void Reconciled(ILogger logger, string runId);
}
