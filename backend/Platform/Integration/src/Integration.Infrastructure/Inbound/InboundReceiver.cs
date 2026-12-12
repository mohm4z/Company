using Integration.Domain.InboundMessages;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Inbound;

/// <summary>
/// Stores an authenticated webhook (docs/plans/INTEGRATION-PLAN.md D14, §9 step 3) as <c>Received</c>, once per partner and
/// event id: a resent event gets the original receipt. Two pods storing the same event at once: the unique index lets one
/// insert win; the other answers with the winner's receipt.
/// </summary>
internal sealed class InboundReceiver(IntegrationDbContext db, TimeProvider time)
{
    public async Task<(Guid ReceiptId, bool Duplicate)> ReceiveAsync(
        string partnerId, string eventType, string eventId, string body, string? traceId, CancellationToken cancellationToken)
    {
        if (await FindAsync(partnerId, eventId, cancellationToken) is { } existing)
        {
            return (existing, true);
        }

        var message = InboundMessage.Receive(Guid.CreateVersion7(), partnerId, eventType, eventId, body, traceId, time.GetUtcNow().UtcDateTime);
        db.InboundMessages.Add(message);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return (message.Id, false);
        }
        catch (DbUpdateException)
        {
            db.Entry(message).State = EntityState.Detached;
            if (await FindAsync(partnerId, eventId, cancellationToken) is { } winner)
            {
                return (winner, true);
            }

            throw;
        }
    }

    private async Task<Guid?> FindAsync(string partnerId, string eventId, CancellationToken cancellationToken)
    {
        var id = await db.InboundMessages.AsNoTracking()
            .Where(m => m.PartnerId == partnerId && m.EventId == eventId)
            .Select(m => m.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return id == Guid.Empty ? null : id;
    }
}
