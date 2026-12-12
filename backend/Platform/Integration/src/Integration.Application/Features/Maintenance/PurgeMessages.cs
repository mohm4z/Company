using BB.Application.Messaging;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Domain.Errors;

namespace Integration.Application.Features.Maintenance;

/// <summary>
/// Command: delete Integration's published <c>OUTBOX_MESSAGES</c> rows (async results, inbound events, audit entries)
/// and handled <c>INBOX_MESSAGES</c> rows (ids of consumed async requests) older than <paramref name="OlderThanDays"/>
/// days, as every service does (docs/plans/BACKGROUND-JOBS-PLAN.md D17). Unpublished outbox rows are never deleted. Keep the
/// age at or above the Kafka topics' retention (7 days): a younger inbox row still protects against a redelivery. Run
/// by the <c>integration.messaging.purge</c> job.
/// </summary>
public sealed record PurgeMessagesCommand(int OlderThanDays = PurgeMessagesCommand.DefaultOlderThanDays, int BatchSize = RetentionLimits.DefaultBatchSize)
{
    public const int DefaultOlderThanDays = 7;
    public const string OutboxStep = "outbox";
    public const string InboxStep = "inbox";
}

/// <summary>Handles <see cref="PurgeMessagesCommand"/> through the shared <see cref="IMessagePurge"/> (BB.Messaging).</summary>
public sealed class PurgeMessagesCommandHandler(IMessagePurge purge, IClock clock)
{
    public async Task<Result<RetentionResult>> Handle(
        PurgeMessagesCommand command, Func<RetentionProgress, CancellationToken, Task>? onProgress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var valid = RetentionLimits.Validate(
            IntegrationErrorCodes.PurgeMessages.OlderThanDays.OutOfRange, IntegrationErrorCodes.PurgeMessages.BatchSize.OutOfRange, command.OlderThanDays, command.BatchSize);
        if (valid.IsFailure)
        {
            return Result.Failure<RetentionResult>([.. valid.Errors]);
        }

        var cutoff = clock.UtcNow.AddDays(-command.OlderThanDays);
        var outbox = await BatchPurge.RunAsync(PurgeMessagesCommand.OutboxStep, purge.DeleteProcessedOutboxAsync, cutoff, command.BatchSize, onProgress, cancellationToken);
        var inbox = await BatchPurge.RunAsync(PurgeMessagesCommand.InboxStep, purge.DeleteHandledInboxAsync, cutoff, command.BatchSize, onProgress, cancellationToken);
        return new RetentionResult(cutoff, new Dictionary<string, long> { [PurgeMessagesCommand.OutboxStep] = outbox, [PurgeMessagesCommand.InboxStep] = inbox });
    }
}
