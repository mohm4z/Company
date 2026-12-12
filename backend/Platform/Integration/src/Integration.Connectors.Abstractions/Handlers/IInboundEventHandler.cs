namespace Integration.Connectors.Abstractions.Handlers;

/// <summary>
/// Validates a stored partner webhook and maps it to an internal event (docs/plans/INTEGRATION-PLAN.md §9). Runs in
/// Integration.Worker after the Gateway stored and acknowledged the message, never in the partner's request.
/// </summary>
public interface IInboundEventHandler
{
    Task<InboundMapResult> MapAsync(string eventType, ReadOnlyMemory<byte> body, ConnectorContext context, CancellationToken cancellationToken);
}

/// <summary>The internal event of a webhook (<see cref="Event"/> is a contract message of the capability), or why it failed.</summary>
public sealed record InboundMapResult(bool IsSuccess, string? CapabilityId, object? Event, string? Error)
{
    public static InboundMapResult Success(string capabilityId, object @event) => new(true, capabilityId, @event, null);

    public static InboundMapResult Failure(string error) => new(false, null, null, error);
}
