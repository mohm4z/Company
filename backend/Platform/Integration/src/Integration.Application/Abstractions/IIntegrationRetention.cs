namespace Integration.Application.Abstractions;

/// <summary>
/// Batched deletes of Integration's own history (docs/plans/INTEGRATION-PLAN.md §10 "Retention", phase I9). Every method
/// deletes at most <c>batchSize</c> rows, oldest first, in one commit, and returns how many it deleted; the purge use
/// cases call it until a batch comes back short. Implemented in Integration.Infrastructure on the INTEGRATION schema.
/// </summary>
public interface IIntegrationRetention
{
    /// <summary><c>INT_CALLS</c> rows logged before <paramref name="beforeUtc"/>.</summary>
    Task<int> DeleteCallsAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken);

    /// <summary>
    /// Finished <c>INT_ASYNC_REQUESTS</c> rows (Succeeded, Failed, Cancelled: their result has been sent) completed
    /// before <paramref name="beforeUtc"/>, with their <c>INT_ASYNC_REQUEST_ACTIONS</c>. Pending, WaitingRetry and Paused
    /// rows are never deleted, whatever their age.
    /// </summary>
    Task<int> DeleteFinishedAsyncRequestsAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken);

    /// <summary>
    /// Handled <c>INT_INBOUND_MESSAGES</c> rows (Processed or Failed) last changed before <paramref name="beforeUtc"/>,
    /// with their <c>INT_INBOUND_MESSAGE_ACTIONS</c>. A Received row (not mapped yet) is never deleted.
    /// </summary>
    Task<int> DeleteHandledInboundMessagesAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken);
}
