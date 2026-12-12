namespace Integration.Contracts.Messaging;

/// <summary>
/// One async request on <see cref="Topics.Requests"/> (docs/plans/INTEGRATION-PLAN.md §8), written to the caller's outbox in its
/// business transaction by <c>IIntegrationClient.EnqueueAsync</c>. JSON with camelCase names (EVENT-COMPATIBILITY rules:
/// fields are only added). Kafka key = <see cref="OrderingKey"/> (or the request id), so requests for one entity stay in order.
/// </summary>
/// <param name="RequestId">Unique per request; the idempotency key end to end (worker inbox, vendor).</param>
/// <param name="OperationId">An async operation of the contract, e.g. <c>crm.upsert-customer</c>.</param>
/// <param name="Caller">The caller's machine client id (e.g. <c>sales-api</c>): checked against Integration:Callers; the
/// result goes to <see cref="Topics.ResultsFor"/> of <see cref="Topics.ServiceOf"/> of it.</param>
/// <param name="CorrelationId">The caller's own reference (e.g. the customer id), returned with the result.</param>
/// <param name="OrderingKey">Requests with the same key and operation run in the order they were enqueued.</param>
/// <param name="Payload">The operation's request message as protobuf JSON.</param>
/// <param name="CreatedAtUtc">When the caller enqueued it.</param>
public sealed record IntegrationRequestMessage(
    Guid RequestId,
    string OperationId,
    string Caller,
    string? CorrelationId,
    string? OrderingKey,
    string Payload,
    DateTime CreatedAtUtc);
