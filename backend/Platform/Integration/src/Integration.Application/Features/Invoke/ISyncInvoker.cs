using Google.Protobuf;

namespace Integration.Application.Features.Invoke;

/// <summary>
/// The shared invoke pipeline behind every capability gRPC service (docs/plans/INTEGRATION-PLAN.md §7 "Inside Integration"):
/// caller allowed for the capability → binding and connection from the config cache → request validation → deadline
/// budget → the connector's sync handler inside the connection's sync resilience (timeout, circuit breaker, one retry
/// for idempotent operations, concurrency and rate limits) → idempotency of writes → calls-log row, metrics, one log line.
/// </summary>
public interface ISyncInvoker
{
    /// <param name="cancellationToken">The caller's cancellation (<c>ServerCallContext.CancellationToken</c>): the vendor call stops with it.</param>
    Task<SyncResult<TResult>> InvokeAsync<TRequest, TResult>(SyncCall call, TRequest request, CancellationToken cancellationToken)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult>, new();
}
