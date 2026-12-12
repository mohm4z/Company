using BB.Jobs.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Jobs.Management;

/// <summary>
/// Finishes the operator actions whose request stopped half way (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §11): every
/// <c>Jobs:Submissions:ReconcileInterval</c>, on every worker pod, each pending submission older than
/// <c>ReconcileAfter</c> whose row no one holds is processed like a replay of its request. One Hangfire took gets its
/// Accepted state and audit entry; one Hangfire never saw is dispatched now (the operator asked for it, and the
/// submission says so). It never dispatches twice: the row lock and Hangfire's marker see to that. It also deletes
/// finished submissions after <c>Retention</c>.
/// </summary>
internal sealed partial class JobSubmissionReconciler(
    IJobSubmissionStore store,
    JobSubmissionProcessor processor,
    IOptions<JobsOptions> options,
    TimeProvider time,
    ILogger<JobSubmissionReconciler> logger) : BackgroundService
{
    private JobSubmissionSettings Settings => options.Value.Submissions;

    /// <summary>One round: the pending submissions created before <paramref name="createdBeforeUtc"/>. Returns how many it finished.</summary>
    public async Task<int> ReconcileAsync(DateTime createdBeforeUtc, CancellationToken cancellationToken)
    {
        var finished = 0;
        foreach (var id in await store.PendingAsync(createdBeforeUtc, Settings.ReconcileBatchSize, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var outcome = await processor.ProcessAsync(id, cancellationToken);
                if (outcome is not JobSubmissionOutcome.InProgress)
                {
                    finished++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SubmissionFailed(logger, ex, id);
            }
        }

        return finished;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Settings.ReconcileInterval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var now = time.GetUtcNow().UtcDateTime;
                var finished = await ReconcileAsync(now - Settings.ReconcileAfter, stoppingToken);
                if (finished > 0)
                {
                    RoundDone(logger, finished);
                }

                await store.PurgeAsync(now - Settings.Retention, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Oracle down, or the table not migrated yet: the next round tries again.
                RoundFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Finished {Count} interrupted job submissions")]
    private static partial void RoundDone(ILogger logger, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not finish job submission {SubmissionId}; trying again next round")]
    private static partial void SubmissionFailed(ILogger logger, Exception exception, Guid submissionId);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "The job submission reconciler could not run this round; trying again next round")]
    private static partial void RoundFailed(ILogger logger, Exception exception);
}
