using Integration.Application.Abstractions;
using Integration.Domain.AsyncRequests;
using Integration.Domain.AsyncRequests.Enums;
using Integration.Domain.Calls;
using Integration.Domain.InboundMessages;
using Integration.Domain.InboundMessages.Enums;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.Retention;

/// <summary>
/// <see cref="IIntegrationRetention"/> on <see cref="IntegrationDbContext"/> (docs/plans/INTEGRATION-PLAN.md §10, phase I9).
/// Calls: one <c>DELETE … FETCH FIRST n</c> per batch on <c>IX_INT_CALLS_AT</c>. Async requests and inbound messages:
/// the batch's ids are read first, then their actions and the rows go in one transaction, so a crash never leaves
/// actions without their row (or the reverse) and a retried run simply finds fewer rows. A row replayed between the
/// read and the delete is kept; the batch then comes back short and the rest waits for the next run.
/// </summary>
internal sealed class EfIntegrationRetention(IntegrationDbContext db) : IIntegrationRetention
{
    private static readonly AsyncRequestState[] FinishedRequests = [AsyncRequestState.Succeeded, AsyncRequestState.Failed, AsyncRequestState.Cancelled];
    private static readonly InboundMessageState[] HandledMessages = [InboundMessageState.Processed, InboundMessageState.Failed];

    public async Task<int> DeleteCallsAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var cutoff = Utc(beforeUtc);
        return await db.Set<Call>()
            .Where(c => c.AtUtc < cutoff)
            .OrderBy(c => c.AtUtc)
            .Take(batchSize)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<int> DeleteFinishedAsyncRequestsAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var cutoff = Utc(beforeUtc);
        var ids = await db.Set<AsyncRequest>().AsNoTracking()
            .Where(r => FinishedRequests.Contains(r.State) && r.CompletedAtUtc != null && r.CompletedAtUtc < cutoff)
            .OrderBy(r => r.CompletedAtUtc)
            .Select(r => r.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
        if (ids.Count == 0)
        {
            return 0;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Set<AsyncRequestAction>().Where(a => ids.Contains(a.RequestId)).ExecuteDeleteAsync(cancellationToken);
        // The state is checked again: a request replayed since it was read (Failed → Pending) is kept.
        var deleted = await db.Set<AsyncRequest>()
            .Where(r => ids.Contains(r.Id) && FinishedRequests.Contains(r.State))
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    public async Task<int> DeleteHandledInboundMessagesAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var cutoff = Utc(beforeUtc);
        var ids = await db.Set<InboundMessage>().AsNoTracking()
            .Where(m => HandledMessages.Contains(m.State) && m.UpdatedAtUtc < cutoff)
            .OrderBy(m => m.UpdatedAtUtc)
            .Select(m => m.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
        if (ids.Count == 0)
        {
            return 0;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Set<InboundMessageAction>().Where(a => ids.Contains(a.ReceiptId)).ExecuteDeleteAsync(cancellationToken);
        // Checked again: a message replayed since it was read (Failed → Received) is kept.
        var deleted = await db.Set<InboundMessage>()
            .Where(m => ids.Contains(m.Id) && HandledMessages.Contains(m.State))
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
