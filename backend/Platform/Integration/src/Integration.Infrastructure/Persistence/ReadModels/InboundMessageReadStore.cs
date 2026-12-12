using System.Linq.Expressions;
using Integration.Application.Abstractions;
using Integration.Application.Features.Calls;
using Integration.Application.Features.Inbound;
using Integration.Domain.InboundMessages;
using Integration.Infrastructure.Invocation;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.ReadModels;

internal sealed class InboundMessageReadStore(IntegrationDbContext db, IConnectorCatalog catalog) : IInboundMessageReadStore
{
    private static readonly Expression<Func<InboundMessage, InboundMessageDto>> ToDto = m => new InboundMessageDto(
        m.Id, m.PartnerId, m.EventType, m.EventId, m.State, m.Attempts, m.CapabilityId, m.LastErrorId, m.LastDetail, m.TraceId,
        m.ReceivedAtUtc, m.UpdatedAtUtc, m.ProcessedAtUtc);

    public async Task<IReadOnlyList<InboundMessageDto>> ListAsync(InboundMessageFilter filter, CallCursor? after, int take, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var rows = db.InboundMessages.AsNoTracking();
        if (filter.PartnerId is { Length: > 0 } partner)
        {
            rows = rows.Where(m => m.PartnerId == partner);
        }

        if (filter.EventType is { Length: > 0 } eventType)
        {
            rows = rows.Where(m => m.EventType == eventType);
        }

        if (filter.State is { } state)
        {
            rows = rows.Where(m => m.State == state);
        }

        if (filter.EventId is { Length: > 0 } eventId)
        {
            rows = rows.Where(m => m.EventId == eventId);
        }

        if (after is not null)
        {
            var at = after.AtUtc;
            var id = after.CallId;
            rows = rows.Where(m => m.ReceivedAtUtc < at || (m.ReceivedAtUtc == at && m.Id.CompareTo(id) < 0));
        }

        return await rows.OrderByDescending(m => m.ReceivedAtUtc).ThenByDescending(m => m.Id).Take(take).Select(ToDto).ToListAsync(cancellationToken);
    }

    public async Task<(InboundMessageDto Message, string Body)?> GetAsync(Guid receiptId, CancellationToken cancellationToken)
    {
        var row = await db.InboundMessages.AsNoTracking().Where(m => m.Id == receiptId)
            .Select(m => new { Dto = new InboundMessageDto(
                m.Id, m.PartnerId, m.EventType, m.EventId, m.State, m.Attempts, m.CapabilityId, m.LastErrorId, m.LastDetail, m.TraceId,
                m.ReceivedAtUtc, m.UpdatedAtUtc, m.ProcessedAtUtc), m.Body })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var connectorId = await db.Partners.AsNoTracking().Where(p => p.Id == row.Dto.PartnerId).Select(p => p.ConnectorId).FirstOrDefaultAsync(cancellationToken);
        var sensitive = (connectorId is null ? null : catalog.Find(connectorId))?.SensitiveFields ?? [];
        return (row.Dto, PayloadMasker.MaskJson(row.Body, sensitive));
    }
}
