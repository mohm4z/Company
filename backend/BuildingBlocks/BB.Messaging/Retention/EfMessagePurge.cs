using BB.Application.Messaging;
using BB.Messaging.Inbox;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;

namespace BB.Messaging.Retention;

/// <summary>
/// <see cref="IMessagePurge"/> on the service's DbContext: one <c>DELETE</c> per batch (EF <c>ExecuteDelete</c>, its
/// own implicit transaction), oldest rows first. OUTBOX_MESSAGES uses its pending index (PROCESSED_AT_UTC, ID) and only
/// ever deletes rows with a PROCESSED_AT_UTC. A context without the outbox or the inbox deletes nothing from it.
/// </summary>
internal sealed class EfMessagePurge<TDbContext>(TDbContext db) : IMessagePurge
    where TDbContext : DbContext
{
    public async Task<int> DeleteProcessedOutboxAsync(DateTime processedBeforeUtc, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        if (db.Model.FindEntityType(typeof(OutboxMessage)) is null)
        {
            return 0;
        }

        var cutoff = Utc(processedBeforeUtc);
        return await db.Set<OutboxMessage>()
            .Where(m => m.ProcessedAtUtc != null && m.ProcessedAtUtc < cutoff)
            .OrderBy(m => m.ProcessedAtUtc).ThenBy(m => m.Id)
            .Take(batchSize)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<int> DeleteHandledInboxAsync(DateTime handledBeforeUtc, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        if (db.Model.FindEntityType(typeof(InboxMessage)) is null)
        {
            return 0;
        }

        var cutoff = Utc(handledBeforeUtc);
        return await db.Set<InboxMessage>()
            .Where(m => m.HandledAtUtc < cutoff)
            .OrderBy(m => m.HandledAtUtc)
            .Take(batchSize)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
