using System.ComponentModel.DataAnnotations;
using BB.Domain;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using Integration.Application.Features.Maintenance;
using Microsoft.Extensions.Logging;

namespace Integration.Worker.Jobs;

/// <summary>
/// Input of <c>integration.calls.purge</c>, stored as JSON with every queued run: only add optional members once
/// released (docs/reference/EVENT-COMPATIBILITY.md). Validated by the dispatcher before the job runs.
/// </summary>
/// <param name="OlderThanDays">INT_CALLS rows older than this many days are deleted.</param>
/// <param name="BatchSize">Rows per DELETE and commit.</param>
public sealed record PurgeCallsInput(
    [property: Range(RetentionLimits.MinOlderThanDays, RetentionLimits.MaxOlderThanDays)]
    int OlderThanDays = PurgeCallsCommand.DefaultOlderThanDays,
    [property: Range(RetentionLimits.MinBatchSize, RetentionLimits.MaxBatchSize)]
    int BatchSize = RetentionLimits.DefaultBatchSize);

/// <summary>Input of <c>integration.history.purge</c> (same rules as <see cref="PurgeCallsInput"/>).</summary>
/// <param name="OlderThanDays">Finished async requests and handled inbound messages older than this many days are deleted.</param>
/// <param name="BatchSize">Rows per batch (each with its actions) and commit.</param>
public sealed record PurgeHistoryInput(
    [property: Range(RetentionLimits.MinOlderThanDays, RetentionLimits.MaxOlderThanDays)]
    int OlderThanDays = PurgeHistoryCommand.DefaultOlderThanDays,
    [property: Range(RetentionLimits.MinBatchSize, RetentionLimits.MaxBatchSize)]
    int BatchSize = PurgeHistoryCommand.DefaultBatchSize);

/// <summary>Input of <c>integration.messaging.purge</c> (same rules as <see cref="PurgeCallsInput"/>).</summary>
/// <param name="OlderThanDays">Published outbox rows and handled inbox rows older than this many days are deleted.</param>
/// <param name="BatchSize">Rows per DELETE and commit.</param>
public sealed record PurgeMessagesInput(
    [property: Range(RetentionLimits.MinOlderThanDays, RetentionLimits.MaxOlderThanDays)]
    int OlderThanDays = PurgeMessagesCommand.DefaultOlderThanDays,
    [property: Range(RetentionLimits.MinBatchSize, RetentionLimits.MaxBatchSize)]
    int BatchSize = RetentionLimits.DefaultBatchSize);

/// <summary>Runs a retention use case for a job: every batch becomes the run's progress (flushed at each step's end).</summary>
internal static partial class RetentionJob
{
    public static async Task RunAsync(
        string jobId,
        Func<Func<RetentionProgress, CancellationToken, Task>, Task<Result<RetentionResult>>> purge,
        JobContext context,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(context);
        var result = await purge((progress, token) => context.ReportProgressAsync(progress.Step, progress.Deleted, flush: progress.StepFinished, cancellationToken: token));
        if (result.IsFailure)
        {
            // The dispatcher validated the same ranges already; a failure here is a bad input, never worth a retry.
            // The run records the first code (docs/plans/ERROR-HANDLING-PLAN.md §7); the text names field, message and code.
            throw new JobInputException(result.Errors);
        }

        var purged = result.Value;
        Purged(logger, jobId, purged.Total, string.Join(", ", purged.Deleted.Select(step => $"{step.Key} {step.Value}")), purged.CutoffUtc);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{JobId} deleted {Deleted} rows ({Steps}) older than {CutoffUtc:O}")]
    private static partial void Purged(ILogger logger, string jobId, long deleted, string steps, DateTime cutoffUtc);
}

/// <summary><c>integration.calls.purge</c>: INT_CALLS older than 30 days (D19).</summary>
public sealed class PurgeCallsJob(PurgeCallsCommandHandler handler, ILogger<PurgeCallsJob> logger) : IJob<PurgeCallsInput>
{
    public Task ExecuteAsync(PurgeCallsInput input, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return RetentionJob.RunAsync(
            Integration.Infrastructure.Jobs.IntegrationJobs.PurgeCallsId,
            progress => handler.Handle(ToCommand(input), progress, cancellationToken), context, logger);
    }

    public static PurgeCallsCommand ToCommand(PurgeCallsInput input) => new(input.OlderThanDays, input.BatchSize);
}

/// <summary><c>integration.history.purge</c>: finished async requests and handled inbound messages older than 90 days.</summary>
public sealed class PurgeHistoryJob(PurgeHistoryCommandHandler handler, ILogger<PurgeHistoryJob> logger) : IJob<PurgeHistoryInput>
{
    public Task ExecuteAsync(PurgeHistoryInput input, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return RetentionJob.RunAsync(
            Integration.Infrastructure.Jobs.IntegrationJobs.PurgeHistoryId,
            progress => handler.Handle(ToCommand(input), progress, cancellationToken), context, logger);
    }

    public static PurgeHistoryCommand ToCommand(PurgeHistoryInput input) => new(input.OlderThanDays, input.BatchSize);
}

/// <summary><c>integration.messaging.purge</c>: published outbox and handled inbox rows older than 7 days.</summary>
public sealed class PurgeMessagesJob(PurgeMessagesCommandHandler handler, ILogger<PurgeMessagesJob> logger) : IJob<PurgeMessagesInput>
{
    public Task ExecuteAsync(PurgeMessagesInput input, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return RetentionJob.RunAsync(
            Integration.Infrastructure.Jobs.IntegrationJobs.PurgeMessagesId,
            progress => handler.Handle(ToCommand(input), progress, cancellationToken), context, logger);
    }

    public static PurgeMessagesCommand ToCommand(PurgeMessagesInput input) => new(input.OlderThanDays, input.BatchSize);
}
