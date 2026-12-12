using Audit.Application.Features.Retention.Commands.PurgeExpiredRecords;
using Audit.Domain.RetentionPolicies;
using BB.Application.Jobs;
using BB.Observability;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Audit.Infrastructure.BackgroundJobs;

/// <summary>
/// Retention (docs/plans/AUDIT-PLAN.md §11): at startup and then every <see cref="AuditRetentionOptions.Interval"/> (a day by
/// default), deletes the audit records older than <see cref="AuditRetentionOptions.Days"/>, in batches. Oracle
/// partitioning (instant deletion of a whole month) is deferred until the production edition is known; this job replaces
/// the scaffold's partition maintenance until then. A failed run is logged and tried again at the next interval.
/// Each run is a <see cref="BackgroundRun"/> (docs/plans/LOGGING-PLAN.md §7): its own trace, <c>labels.job: audit-retention</c>,
/// and a failure logged once with an error id.
/// Every pod runs the timer, but a run goes through <see cref="IJobLock"/> (round-3 A-02): one pod at a time, and a pod
/// skips the run when another one ran it less than half an interval ago, so there is one run per cycle.
/// </summary>
internal sealed class AuditRetentionJob(
    IServiceScopeFactory scopeFactory,
    IJobLock jobLock,
    IOptions<AuditRetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<AuditRetentionJob> logger) : BackgroundService
{
    internal const string JobName = "audit-retention";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("Audit retention is turned off (Audit:Retention:Enabled = false)");
            return;
        }

        var command = new PurgeExpiredRecordsCommand(RetentionPolicy.ForDays(settings.Days), settings.BatchSize);
        logger.LogInformation("Audit retention: records older than {Days} days are deleted every {Interval}", settings.Days, settings.Interval);

        using var timer = new PeriodicTimer(settings.Interval, timeProvider);
        try
        {
            do
            {
                await RunOnceAsync(command, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping.
        }
    }

    internal async Task RunOnceAsync(PurgeExpiredRecordsCommand command, CancellationToken stoppingToken)
    {
        using var run = BackgroundRun.Start(logger, JobName);
        try
        {
            var outcome = await jobLock.RunAsync(JobName, options.Value.Interval / 2, ct => PurgeAsync(command, ct), stoppingToken);
            if (outcome != JobLockOutcome.Ran)
            {
                logger.LogInformation("Audit retention skipped on this pod: {Outcome}", outcome);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            run.Fail(ex, "it runs again at the next interval");
        }
    }

    private async Task PurgeAsync(PurgeExpiredRecordsCommand command, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<PurgeExpiredRecordsCommandHandler>().Handle(command, cancellationToken);
        if (result.Deleted > 0)
        {
            logger.LogInformation("Audit retention deleted {Count} records older than {Cutoff:o} in {Batches} batches",
                result.Deleted, result.CutoffUtc, result.Batches);
        }
        else
        {
            // Information, once per run (a day by default): shows that the job ran.
            logger.LogInformation("Audit retention: no record older than {Cutoff:o}", result.CutoffUtc);
        }
    }
}
