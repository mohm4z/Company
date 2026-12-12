using System.Linq.Expressions;
using Integration.Application.Features.Calls;
using Integration.Application.Features.Calls.Queries;
using Integration.Domain.Calls;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.ReadModels;

internal sealed class CallReadStore(IntegrationDbContext db) : ICallReadStore
{
    private static readonly Expression<Func<Call, CallDto>> ToDto = c => new CallDto(
        c.Id, c.Direction, c.Operation, c.ConnectionId, c.Caller, c.Outcome, c.VendorStatus, c.DurationMs, c.Attempt,
        c.RequestId, c.CorrelationId, c.ErrorId, c.TraceId, c.Detail, c.AtUtc);

    public async Task<IReadOnlyList<CallDto>> ListAsync(CallFilter filter, CallCursor? after, int take, CancellationToken cancellationToken)
    {
        var calls = db.Calls.AsNoTracking();
        if (filter.ConnectionId is { Length: > 0 } connection)
        {
            calls = calls.Where(c => c.ConnectionId == connection);
        }

        if (filter.Operation is { Length: > 0 } operation)
        {
            calls = calls.Where(c => c.Operation == operation);
        }

        if (filter.Direction is { } direction)
        {
            calls = calls.Where(c => c.Direction == direction);
        }

        if (filter.Outcome is { } outcome)
        {
            calls = calls.Where(c => c.Outcome == outcome);
        }

        if (filter.Caller is { Length: > 0 } caller)
        {
            calls = calls.Where(c => c.Caller == caller);
        }

        if (filter.CorrelationId is { Length: > 0 } correlation)
        {
            calls = calls.Where(c => c.CorrelationId == correlation);
        }

        if (filter.FromUtc is { } from)
        {
            calls = calls.Where(c => c.AtUtc >= from);
        }

        if (filter.ToUtc is { } to)
        {
            calls = calls.Where(c => c.AtUtc < to);
        }

        if (after is not null)
        {
            var at = after.AtUtc;
            var id = after.CallId;
            calls = calls.Where(c => c.AtUtc < at || (c.AtUtc == at && c.Id.CompareTo(id) < 0));
        }

        return await calls.OrderByDescending(c => c.AtUtc).ThenByDescending(c => c.Id).Take(take).Select(ToDto).ToListAsync(cancellationToken);
    }

    public async Task<(CallDto Call, string? RequestPayload, string? ResponsePayload)?> GetAsync(Guid callId, CancellationToken cancellationToken)
    {
        var row = await db.Calls.AsNoTracking().Where(c => c.Id == callId)
            .Select(c => new { Call = new CallDto(
                c.Id, c.Direction, c.Operation, c.ConnectionId, c.Caller, c.Outcome, c.VendorStatus, c.DurationMs, c.Attempt,
                c.RequestId, c.CorrelationId, c.ErrorId, c.TraceId, c.Detail, c.AtUtc), c.RequestPayload, c.ResponsePayload })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.Call, row.RequestPayload, row.ResponsePayload);
    }
}
