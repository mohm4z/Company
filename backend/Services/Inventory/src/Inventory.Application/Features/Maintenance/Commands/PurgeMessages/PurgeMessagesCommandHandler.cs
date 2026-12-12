using BB.Application.Messaging;
using BB.Domain;
using Inventory.Application.Abstractions;

namespace Inventory.Application.Features.Maintenance.Commands.PurgeMessages;

/// <summary>
/// Handles <see cref="PurgeMessagesCommand"/>: validates it, then deletes published outbox rows and then old inbox rows
/// through <see cref="IMessagePurge"/>, batch by batch, until a batch comes back short. Every batch is its own commit,
/// so a run stopped by <paramref name="cancellationToken"/> (between batches) or a crash loses nothing and the next run
/// carries on. <c>onProgress</c> is called after every batch (the job writes it to its run).
/// </summary>
public sealed class PurgeMessagesCommandHandler(IMessagePurge purge, IClock clock)
{
    public async Task<Result<PurgeMessagesResult>> Handle(
        PurgeMessagesCommand command,
        Func<PurgeMessagesProgress, CancellationToken, Task>? onProgress,
        CancellationToken cancellationToken)
    {
        var valid = PurgeMessagesCommandValidator.Validate(command);
        if (valid.IsFailure)
        {
            return Result.Failure<PurgeMessagesResult>([.. valid.Errors]);
        }

        var cutoff = clock.UtcNow.AddDays(-command.OlderThanDays);
        var outbox = await PurgeAsync(PurgeMessagesProgress.OutboxStep, purge.DeleteProcessedOutboxAsync, cutoff, command.BatchSize, onProgress, cancellationToken);
        var inbox = await PurgeAsync(PurgeMessagesProgress.InboxStep, purge.DeleteHandledInboxAsync, cutoff, command.BatchSize, onProgress, cancellationToken);
        return new PurgeMessagesResult(cutoff, outbox, inbox);
    }

    private static async Task<long> PurgeAsync(
        string step,
        Func<DateTime, int, CancellationToken, Task<int>> deleteBatch,
        DateTime cutoff,
        int batchSize,
        Func<PurgeMessagesProgress, CancellationToken, Task>? onProgress,
        CancellationToken cancellationToken)
    {
        long deleted = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await deleteBatch(cutoff, batchSize, cancellationToken);
            deleted += batch;
            var finished = batch < batchSize;
            if (onProgress is not null)
            {
                await onProgress(new PurgeMessagesProgress(step, deleted, finished), cancellationToken);
            }

            if (finished)
            {
                return deleted;
            }
        }
    }
}
