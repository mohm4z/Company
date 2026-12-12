using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Domain.Errors;

namespace Integration.Application.Features.Maintenance;

/// <summary>
/// Command: delete finished async requests and handled inbound messages older than <paramref name="OlderThanDays"/>
/// days (§10: 90), <paramref name="BatchSize"/> rows per commit, each with its operator actions. Requests still to be
/// sent (Pending, WaitingRetry, Paused) and webhooks not mapped yet (Received) are never deleted. Run by the
/// <c>integration.history.purge</c> job.
/// </summary>
public sealed record PurgeHistoryCommand(int OlderThanDays = PurgeHistoryCommand.DefaultOlderThanDays, int BatchSize = PurgeHistoryCommand.DefaultBatchSize)
{
    public const int DefaultOlderThanDays = 90;

    /// <summary>Smaller than the calls' batch: each row also deletes its actions (two statements per batch).</summary>
    public const int DefaultBatchSize = 500;

    public const string AsyncRequestsStep = "async-requests";
    public const string InboundMessagesStep = "inbound-messages";
}

/// <summary>Handles <see cref="PurgeHistoryCommand"/> through <see cref="IIntegrationRetention"/>: async requests, then inbound messages.</summary>
public sealed class PurgeHistoryCommandHandler(IIntegrationRetention retention, IClock clock)
{
    public async Task<Result<RetentionResult>> Handle(
        PurgeHistoryCommand command, Func<RetentionProgress, CancellationToken, Task>? onProgress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var valid = RetentionLimits.Validate(
            IntegrationErrorCodes.PurgeHistory.OlderThanDays.OutOfRange, IntegrationErrorCodes.PurgeHistory.BatchSize.OutOfRange, command.OlderThanDays, command.BatchSize);
        if (valid.IsFailure)
        {
            return Result.Failure<RetentionResult>([.. valid.Errors]);
        }

        var cutoff = clock.UtcNow.AddDays(-command.OlderThanDays);
        var requests = await BatchPurge.RunAsync(
            PurgeHistoryCommand.AsyncRequestsStep, retention.DeleteFinishedAsyncRequestsAsync, cutoff, command.BatchSize, onProgress, cancellationToken);
        var inbound = await BatchPurge.RunAsync(
            PurgeHistoryCommand.InboundMessagesStep, retention.DeleteHandledInboundMessagesAsync, cutoff, command.BatchSize, onProgress, cancellationToken);
        return new RetentionResult(cutoff, new Dictionary<string, long>
        {
            [PurgeHistoryCommand.AsyncRequestsStep] = requests,
            [PurgeHistoryCommand.InboundMessagesStep] = inbound,
        });
    }
}
