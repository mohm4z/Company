namespace BB.Application.Messaging;

/// <summary>
/// Deletes messaging rows that are no longer needed, one batch per call (docs/plans/BACKGROUND-JOBS-PLAN.md D17): outbox rows
/// the broker has acknowledged, and inbox rows (ids of handled messages) older than the redelivery window. Rows that are
/// still waiting to be published are never deleted, however old. Each call is its own statement and commit, so a purge
/// stopped between batches resumes where it was. Implemented for every service's DbContext by <c>BB.Messaging</c>
/// (<c>AddMessagePurge&lt;TDbContext&gt;()</c>).
/// </summary>
public interface IMessagePurge
{
    /// <summary>Deletes up to <paramref name="batchSize"/> OUTBOX_MESSAGES rows published before <paramref name="processedBeforeUtc"/>, oldest first.</summary>
    /// <returns>The rows deleted; fewer than <paramref name="batchSize"/> means none is left.</returns>
    Task<int> DeleteProcessedOutboxAsync(DateTime processedBeforeUtc, int batchSize, CancellationToken cancellationToken);

    /// <summary>Deletes up to <paramref name="batchSize"/> INBOX_MESSAGES rows handled before <paramref name="handledBeforeUtc"/>, oldest first.</summary>
    /// <returns>The rows deleted; fewer than <paramref name="batchSize"/> means none is left.</returns>
    Task<int> DeleteHandledInboxAsync(DateTime handledBeforeUtc, int batchSize, CancellationToken cancellationToken);
}
