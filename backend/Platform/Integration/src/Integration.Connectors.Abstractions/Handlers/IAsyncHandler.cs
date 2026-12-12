namespace Integration.Connectors.Abstractions.Handlers;

/// <summary>
/// Runs one attempt of an async operation (docs/plans/INTEGRATION-PLAN.md §8). Integration.Worker calls it with retries;
/// <see cref="ConnectorContext.IdempotencyKey"/> is the request id, the same on every attempt (at-least-once to the
/// vendor), so forward it when the vendor supports it.
/// </summary>
public interface IAsyncHandler<in TRequest, TResult>
{
    Task<ConnectorResult<TResult>> HandleAsync(TRequest request, ConnectorContext context, CancellationToken cancellationToken);
}
