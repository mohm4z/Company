namespace Integration.Contracts.Messaging;

/// <summary>
/// An inbound partner event as Integration.Worker publishes it on <c>integration.inbound.&lt;capability&gt;.v1</c>
/// (docs/plans/INTEGRATION-PLAN.md D14, §9 step 5). <see cref="Payload"/> is the capability's event message as protobuf JSON
/// (e.g. <c>integration.v1.PartyVerificationRevoked</c>, named in <see cref="MessageType"/>); a subscriber reads it with
/// <c>Platform.Integration.Client</c>'s <c>AddIntegrationInboundHandler</c>. The receipt id is unique per event: an
/// operator's replay publishes again with the same receipt id, so subscribers de-duplicate on it.
/// </summary>
/// <param name="ReceiptId">Integration's receipt of the webhook (INT_INBOUND_MESSAGES).</param>
/// <param name="PartnerId">The partner that sent it.</param>
/// <param name="EventType">The partner's event type, e.g. <c>party-verification.revoked</c>.</param>
/// <param name="EventId">The partner's event id (<c>X-Partner-Event-Id</c>).</param>
/// <param name="CapabilityId">The capability, e.g. <c>party-verification</c>.</param>
/// <param name="MessageType">Full protobuf name of <see cref="Payload"/>.</param>
/// <param name="Payload">The event message as protobuf JSON.</param>
/// <param name="ReceivedAtUtc">When the Gateway stored the webhook.</param>
public sealed record IntegrationInboundEvent(
    Guid ReceiptId,
    string PartnerId,
    string EventType,
    string EventId,
    string CapabilityId,
    string MessageType,
    string Payload,
    DateTime ReceivedAtUtc);
