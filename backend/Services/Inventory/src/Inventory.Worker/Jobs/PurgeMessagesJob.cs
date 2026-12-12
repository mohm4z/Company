using System.ComponentModel.DataAnnotations;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using Microsoft.Extensions.Logging;
using Inventory.Application.Features.Maintenance.Commands.PurgeMessages;

namespace Inventory.Worker.Jobs;

/// <summary>
/// Input of <c>inventory.messaging.purge</c>, stored as JSON with every queued run: only add optional members once released
/// (docs/reference/EVENT-COMPATIBILITY.md). Validated by the dispatcher before the job runs.
/// </summary>
/// <param name="OlderThanDays">Published outbox rows and handled inbox rows older than this many days are deleted.</param>
/// <param name="BatchSize">Rows per DELETE and commit.</param>
public sealed record PurgeMessagesInput(
    [property: Range(PurgeMessagesCommand.MinOlderThanDays, PurgeMessagesCommand.MaxOlderThanDays)]
    int OlderThanDays = PurgeMessagesCommand.DefaultOlderThanDays,
    [property: Range(PurgeMessagesCommand.MinBatchSize, PurgeMessagesCommand.MaxBatchSize)]
    int BatchSize = PurgeMessagesCommand.DefaultBatchSize);

/// <summary>
/// <c>inventory.messaging.purge</c> (docs/plans/BACKGROUND-JOBS-PLAN.md D17): maps its input to <see cref="PurgeMessagesCommand"/>
/// and runs the use case; every batch's count becomes the run's progress (step <c>outbox</c>, then <c>inbox</c>; written
/// at least at the end of each step). Batches commit one by one, so a retried or resumed run only does what is left.
/// </summary>
public sealed partial class PurgeMessagesJob(PurgeMessagesCommandHandler handler, ILogger<PurgeMessagesJob> logger) : IJob<PurgeMessagesInput>
{
    public async Task ExecuteAsync(PurgeMessagesInput input, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(context);
        var result = await handler.Handle(
            ToCommand(input),
            (progress, token) => context.ReportProgressAsync(progress.Step, progress.Deleted, flush: progress.StepFinished, cancellationToken: token),
            cancellationToken);
        if (result.IsFailure)
        {
            // The dispatcher validated the same ranges already; a failure here is a bad input, never worth a retry.
            // The run records the first code (docs/plans/ERROR-HANDLING-PLAN.md §7); the text names field, message and code.
            throw new JobInputException(result.Errors);
        }

        var purged = result.Value;
        Purged(logger, purged.OutboxDeleted, purged.InboxDeleted, purged.CutoffUtc);
    }

    /// <summary>The use case's command for <paramref name="input"/>.</summary>
    public static PurgeMessagesCommand ToCommand(PurgeMessagesInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new PurgeMessagesCommand(input.OlderThanDays, input.BatchSize);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information,
        Message = "Deleted {OutboxDeleted} published outbox messages and {InboxDeleted} inbox entries older than {CutoffUtc:O}")]
    private static partial void Purged(ILogger logger, long outboxDeleted, long inboxDeleted, DateTime cutoffUtc);
}
