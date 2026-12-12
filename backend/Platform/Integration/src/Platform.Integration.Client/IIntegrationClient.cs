using Integration.Contracts.V1;

namespace Platform.Integration.Client;

/// <summary>
/// Integration's capabilities for a business service (docs/plans/INTEGRATION-PLAN.md §7), one typed facade per capability.
/// Register with <c>services.AddPlatformIntegrationClient(configuration)</c>.
/// </summary>
public interface IIntegrationClient
{
    IPartyVerificationClient PartyVerification { get; }

    /// <summary>
    /// Enqueues async operation <paramref name="operationId"/> (docs/plans/INTEGRATION-PLAN.md §8): adds one
    /// <c>IntegrationRequestMessage</c> to this service's outbox, so it leaves with the business change of the same
    /// SaveChanges, or not at all. Call it before that SaveChanges. The result comes back later to the handler registered
    /// with <c>AddIntegrationResultHandler</c> for the operation.
    /// </summary>
    /// <returns>The request id: unique per call, the idempotency key at the vendor, returned with the result.</returns>
    Task<Guid> EnqueueAsync<TRequest>(string operationId, TRequest request, EnqueueOptions? options = null, CancellationToken cancellationToken = default)
        where TRequest : class, Google.Protobuf.IMessage<TRequest>;
}

/// <summary>Options of one async request.</summary>
public sealed record EnqueueOptions
{
    /// <summary>The caller's own reference (e.g. the customer id), returned with the result and shown in the dashboard.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Requests with the same key (and operation) run in the order they were enqueued, and stay in one Kafka partition.
    /// Usually the entity id. Without one, the request id is the Kafka key and the request has no order.
    /// </summary>
    public string? OrderingKey { get; init; }
}

/// <summary>Capability <c>party-verification</c>.</summary>
public interface IPartyVerificationClient
{
    /// <summary>
    /// <c>party-verification.verify</c> (sync, idempotent): waits for the registry. Continue only when
    /// <see cref="IntegrationResult{T}.IsSuccess"/>; <c>Value.IsValid = false</c> means the registry does not know the number.
    /// </summary>
    Task<IntegrationResult<VerifyPartyResult>> VerifyAsync(VerifyRequest request, CancellationToken cancellationToken);

    /// <inheritdoc cref="VerifyAsync(VerifyRequest, CancellationToken)"/>
    Task<IntegrationResult<VerifyPartyResult>> VerifyAsync(VerifyRequest request, InvokeOptions options, CancellationToken cancellationToken);
}
