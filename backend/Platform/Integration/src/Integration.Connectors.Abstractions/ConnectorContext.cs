namespace Integration.Connectors.Abstractions;

/// <summary>
/// Everything a handler or tester gets for one call (docs/plans/INTEGRATION-PLAN.md §6). HTTP only through <see cref="Http"/>
/// (logging, masking and, from phase I3, the connection's resilience pipeline come with it); secrets only through
/// <see cref="Secrets"/>.
/// </summary>
public sealed class ConnectorContext
{
    public required string ConnectionId { get; init; }

    public required string ConnectorId { get; init; }

    /// <summary>The connection's settings as the connector's settings type (validated against its schema).</summary>
    public required object Settings { get; init; }

    public required ISecretReader Secrets { get; init; }

    /// <summary>A client named after the connector; its base address is not set (settings decide the URL).</summary>
    public required HttpClient Http { get; init; }

    /// <summary>Id of the calls-log row of this call (<c>INT_CALLS</c>).</summary>
    public required string CallId { get; init; }

    /// <summary>Forward to the vendor when it supports idempotency keys (sync writes, async request id).</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>When the caller gives up; the handler's cancellation token fires then too.</summary>
    public DateTimeOffset? Deadline { get; init; }

    /// <summary>The settings as <typeparamref name="TSettings"/>; throws when the connector asks for another type.</summary>
    public TSettings GetSettings<TSettings>()
        where TSettings : class =>
        Settings as TSettings
        ?? throw new InvalidOperationException($"Connector {ConnectorId} has settings of type {Settings.GetType().Name}, not {typeof(TSettings).Name}.");
}
