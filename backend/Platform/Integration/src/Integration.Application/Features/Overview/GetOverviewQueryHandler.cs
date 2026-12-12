
using Integration.Application.Abstractions;
using Integration.Application.Features.Access;
using Integration.Application.Features.Connections;
using Integration.Application.Features.Connections.Queries;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Overview;

/// <summary><c>GET /integration/overview</c>: the connections with their health and queues (docs/plans/INTEGRATION-PLAN.md §11).</summary>
public sealed class GetOverviewQueryHandler(IConnectionReadStore connections, IOverviewReadStore store, IConnectorCatalog catalog, IClock clock)
{
    public async Task<OverviewDto> Handle(IntegrationAccess access, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        var now = clock.UtcNow;
        var rows = await connections.ListAsync(cancellationToken);
        var activity = await store.ConnectionActivityAsync([.. rows.Select(r => r.Id)], now.AddHours(-24), cancellationToken);
        var inbound = await store.InboundFailedByConnectorAsync(cancellationToken);
        var totals = await store.TotalsAsync(cancellationToken);
        var cards = rows.Select(row => Card(row, activity.GetValueOrDefault(row.Id) ?? ConnectionActivity.None, inbound, access, now)).ToList();
        return new OverviewDto(now, cards, totals);
    }

    private ConnectionOverviewDto Card(
        ConnectionRow row, ConnectionActivity a, IReadOnlyDictionary<string, int> inbound, IntegrationAccess access, DateTime now)
    {
        var connector = catalog.Find(row.ConnectorId);
        var breakSeconds = row.Policies.Count == 0
            ? PolicyValues.Default.BreakerBreakSeconds
            : Math.Max(PolicyValues.Default.BreakerBreakSeconds, row.Policies.Max(p => p.Values.BreakerBreakSeconds));
        var circuitOpen = row.Enabled
            && a.LastCircuitOpenAtUtc is { } openAt
            && (a.LastSuccessAtUtc is null || openAt > a.LastSuccessAtUtc)
            && openAt > now.AddSeconds(-breakSeconds);

        var badges = new List<string>(3);
        if (!row.Enabled)
        {
            badges.Add(OverviewBadges.Disabled);
        }

        if (circuitOpen)
        {
            badges.Add(OverviewBadges.CircuitOpen);
        }

        if (row.BoundCapabilities.Count == 0)
        {
            badges.Add(OverviewBadges.NotBound);
        }

        var actions = new List<string>(2);
        if (access.CanManage && connector is not null)
        {
            actions.Add(row.Enabled ? ConnectionActions.Disable : ConnectionActions.Enable);
            actions.Add(ConnectionActions.Test);
        }

        return new ConnectionOverviewDto(
            row.Id, row.Name, row.ConnectorId, connector?.NameEn, row.Enabled, row.BoundCapabilities, Health(row.Enabled, circuitOpen, a),
            a.LastTest, a.LastCallAtUtc, a.LastCallOutcome, circuitOpen, a.LastCircuitOpenAtUtc, a.Calls24h, a.Failures24h,
            a.AsyncWaitingRetry, a.AsyncPaused, a.AsyncFailed, inbound.GetValueOrDefault(row.ConnectorId), badges, actions);
    }

    public static ConnectionHealth Health(bool enabled, bool circuitOpen, ConnectionActivity a)
    {
        if (!enabled)
        {
            return ConnectionHealth.Disabled;
        }

        if (circuitOpen)
        {
            return ConnectionHealth.Failing;
        }

        // The latest of the last call and the last test decides whether it works now.
        CallOutcome? latest = (a.LastCallAtUtc, a.LastTest) switch
        {
            (null, null) => null,
            (null, { } test) => test.Outcome,
            ({ }, null) => a.LastCallOutcome,
            ({ } at, { } test) => test.AtUtc > at ? test.Outcome : a.LastCallOutcome,
        };
        if (latest is null)
        {
            return ConnectionHealth.Unknown;
        }

        if (IsFailure(latest.Value))
        {
            return ConnectionHealth.Failing;
        }

        return a.Failures24h > 0 ? ConnectionHealth.Degraded : ConnectionHealth.Healthy;
    }

    /// <summary>A technical failure: the vendor or this side could not answer (not a business answer or a refused caller).</summary>
    public static bool IsFailure(CallOutcome outcome) => outcome is CallOutcome.Unavailable or CallOutcome.Timeout;
}
