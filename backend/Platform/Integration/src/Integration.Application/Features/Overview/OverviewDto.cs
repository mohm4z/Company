using Integration.Domain.Calls.Enums;

namespace Integration.Application.Features.Overview;

/// <summary>
/// <c>GET /integration/overview</c> (docs/plans/INTEGRATION-PLAN.md §11, §13 Overview): one card per connection, and the totals
/// of the async and inbound queues (requests not yet attempted have no connection, partners' messages may not map to one).
/// </summary>
public sealed record OverviewDto(DateTime GeneratedAtUtc, IReadOnlyList<ConnectionOverviewDto> Connections, OverviewTotalsDto Totals);

/// <summary>
/// One connection at a glance. Counts cover the last 24 hours (<see cref="OverviewDto.GeneratedAtUtc"/> minus 24 h);
/// a failure is an <c>Unavailable</c> or <c>Timeout</c> outcome (business answers such as <c>Rejected</c> are not).
/// <see cref="CircuitOpen"/> comes from the calls log of every pod: a call refused by an open circuit after the last
/// success and within the connection's longest break time. <see cref="Badges"/>: <c>disabled</c>, <c>circuitOpen</c>,
/// <c>notBound</c>. <see cref="Actions"/>: <c>enable</c> / <c>disable</c>, <c>test</c>.
/// </summary>
public sealed record ConnectionOverviewDto(
    string Id,
    string Name,
    string ConnectorId,
    string? ConnectorName,
    bool Enabled,
    IReadOnlyList<string> BoundCapabilities,
    ConnectionHealth Health,
    LastTestDto? LastTest,
    DateTime? LastCallAtUtc,
    CallOutcome? LastCallOutcome,
    bool CircuitOpen,
    DateTime? LastCircuitOpenAtUtc,
    int Calls24h,
    int Failures24h,
    int AsyncWaitingRetry,
    int AsyncPaused,
    int AsyncFailed,
    int InboundFailed,
    IReadOnlyList<string> Badges,
    IReadOnlyList<string> Actions);

/// <summary>The last connection test (<c>POST …/test</c>): its outcome, when, its calls-log row and error id.</summary>
public sealed record LastTestDto(CallOutcome Outcome, DateTime AtUtc, Guid CallId, string? ErrorId);

/// <summary>Every async request and inbound message waiting or failed, with or without a connection.</summary>
public sealed record OverviewTotalsDto(int AsyncPending, int AsyncWaitingRetry, int AsyncPaused, int AsyncFailed, int InboundReceived, int InboundFailed);

/// <summary>
/// <c>Disabled</c>: switched off. <c>Unknown</c>: no call and no test yet. <c>Failing</c>: the circuit is open or the last
/// call (or test) failed. <c>Degraded</c>: failures in the last 24 hours, but the last call worked. <c>Healthy</c>: none.
/// </summary>
public enum ConnectionHealth
{
    Healthy = 1,
    Degraded = 2,
    Failing = 3,
    Unknown = 4,
    Disabled = 5,
}

/// <summary>Names of <see cref="ConnectionOverviewDto.Badges"/>.</summary>
public static class OverviewBadges
{
    public const string Disabled = "disabled";
    public const string CircuitOpen = "circuitOpen";
    public const string NotBound = "notBound";
}

/// <summary>What the calls log, the async requests and the inbound messages say about one connection.</summary>
public sealed record ConnectionActivity(
    int Calls24h,
    int Failures24h,
    DateTime? LastCallAtUtc,
    CallOutcome? LastCallOutcome,
    LastTestDto? LastTest,
    DateTime? LastSuccessAtUtc,
    DateTime? LastCircuitOpenAtUtc,
    int AsyncWaitingRetry,
    int AsyncPaused,
    int AsyncFailed)
{
    public static ConnectionActivity None { get; } = new(0, 0, null, null, null, null, null, 0, 0, 0);
}

public interface IOverviewReadStore
{
    /// <summary>Per connection id, from <paramref name="sinceUtc"/> for the counts.</summary>
    Task<IReadOnlyDictionary<string, ConnectionActivity>> ConnectionActivityAsync(
        IReadOnlyCollection<string> connectionIds, DateTime sinceUtc, CancellationToken cancellationToken);

    /// <summary>Failed inbound messages per connector id (through each message's partner).</summary>
    Task<IReadOnlyDictionary<string, int>> InboundFailedByConnectorAsync(CancellationToken cancellationToken);

    Task<OverviewTotalsDto> TotalsAsync(CancellationToken cancellationToken);
}
