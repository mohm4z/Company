using Integration.Application.Features.Overview;
using Integration.Domain.AsyncRequests.Enums;
using Integration.Domain.Calls.Enums;
using Integration.Domain.InboundMessages.Enums;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.ReadModels;

/// <summary>
/// The overview's numbers (docs/plans/INTEGRATION-PLAN.md §11). Per connection a handful of small queries on the calls log
/// (index <c>IX_INT_CALLS_CONNECTION_AT</c>), and one grouped count each for async requests and inbound messages.
/// </summary>
internal sealed class OverviewReadStore(IntegrationDbContext db) : IOverviewReadStore
{
    /// <summary>The start of the detail every pod writes when an open circuit refused a call (sync and async invokers).</summary>
    internal const string CircuitOpenDetailPrefix = "The circuit of ";

    public async Task<IReadOnlyDictionary<string, ConnectionActivity>> ConnectionActivityAsync(
        IReadOnlyCollection<string> connectionIds, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connectionIds);
        var calls = db.Calls.AsNoTracking();

        var counts = await calls
            .Where(c => c.ConnectionId != null && c.AtUtc >= sinceUtc)
            .GroupBy(c => c.ConnectionId!)
            .Select(g => new
            {
                ConnectionId = g.Key,
                Calls = g.Count(),
                Failures = g.Count(c => c.Outcome == CallOutcome.Unavailable || c.Outcome == CallOutcome.Timeout),
            })
            .ToDictionaryAsync(x => x.ConnectionId, cancellationToken);

        var queues = await db.AsyncRequests.AsNoTracking()
            .Where(r => r.ConnectionId != null
                && (r.State == AsyncRequestState.WaitingRetry || r.State == AsyncRequestState.Paused || r.State == AsyncRequestState.Failed))
            .GroupBy(r => new { ConnectionId = r.ConnectionId!, r.State })
            .Select(g => new { g.Key.ConnectionId, g.Key.State, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var result = new Dictionary<string, ConnectionActivity>(StringComparer.Ordinal);
        foreach (var id in connectionIds)
        {
            var mine = calls.Where(c => c.ConnectionId == id);
            var last = await mine.OrderByDescending(c => c.AtUtc).Select(c => new { c.AtUtc, c.Outcome }).FirstOrDefaultAsync(cancellationToken);
            var test = await mine.Where(c => c.Direction == CallDirection.Test).OrderByDescending(c => c.AtUtc)
                .Select(c => new LastTestDto(c.Outcome, c.AtUtc, c.Id, c.ErrorId)).FirstOrDefaultAsync(cancellationToken);
            var lastSuccess = await mine.Where(c => c.Outcome == CallOutcome.Success).MaxAsync(c => (DateTime?)c.AtUtc, cancellationToken);
            var lastOpen = await mine.Where(c => c.Outcome == CallOutcome.Unavailable && c.Detail != null && c.Detail.StartsWith(CircuitOpenDetailPrefix))
                .MaxAsync(c => (DateTime?)c.AtUtc, cancellationToken);
            var count = counts.GetValueOrDefault(id);
            int Queue(AsyncRequestState state) => queues.Where(q => q.ConnectionId == id && q.State == state).Sum(q => q.Count);

            result[id] = new ConnectionActivity(
                count?.Calls ?? 0, count?.Failures ?? 0, last?.AtUtc, last?.Outcome, test, lastSuccess, lastOpen,
                Queue(AsyncRequestState.WaitingRetry), Queue(AsyncRequestState.Paused), Queue(AsyncRequestState.Failed));
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<string, int>> InboundFailedByConnectorAsync(CancellationToken cancellationToken) =>
        await db.InboundMessages.AsNoTracking()
            .Where(m => m.State == InboundMessageState.Failed)
            .Join(db.Partners.AsNoTracking(), m => m.PartnerId, p => p.Id, (m, p) => p.ConnectorId)
            .GroupBy(connectorId => connectorId)
            .Select(g => new { ConnectorId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ConnectorId, x => x.Count, StringComparer.Ordinal, cancellationToken);

    public async Task<OverviewTotalsDto> TotalsAsync(CancellationToken cancellationToken)
    {
        var async = await db.AsyncRequests.AsNoTracking()
            .Where(r => r.State == AsyncRequestState.Pending || r.State == AsyncRequestState.WaitingRetry
                || r.State == AsyncRequestState.Paused || r.State == AsyncRequestState.Failed)
            .GroupBy(r => r.State)
            .Select(g => new { State = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.State, x => x.Count, cancellationToken);
        var inbound = await db.InboundMessages.AsNoTracking()
            .Where(m => m.State == InboundMessageState.Received || m.State == InboundMessageState.Failed)
            .GroupBy(m => m.State)
            .Select(g => new { State = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.State, x => x.Count, cancellationToken);
        return new OverviewTotalsDto(
            async.GetValueOrDefault(AsyncRequestState.Pending), async.GetValueOrDefault(AsyncRequestState.WaitingRetry),
            async.GetValueOrDefault(AsyncRequestState.Paused), async.GetValueOrDefault(AsyncRequestState.Failed),
            inbound.GetValueOrDefault(InboundMessageState.Received), inbound.GetValueOrDefault(InboundMessageState.Failed));
    }
}
