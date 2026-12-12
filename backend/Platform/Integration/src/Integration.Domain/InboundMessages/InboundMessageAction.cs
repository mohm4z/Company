namespace Integration.Domain.InboundMessages;

/// <summary>An operator's action on an inbound message (INT_INBOUND_MESSAGE_ACTIONS), audited: who replayed what, when.</summary>
public sealed class InboundMessageAction
{
    public const string Replay = "Replay";

    private InboundMessageAction(Guid id, Guid receiptId, string action, string fromState, DateTime atUtc)
    {
        Id = id;
        ReceiptId = receiptId;
        Action = action;
        FromState = fromState;
        AtUtc = atUtc;
    }

    public Guid Id { get; private init; }

    public Guid ReceiptId { get; private init; }

    public string Action { get; private init; }

    public string FromState { get; private init; }

    public DateTime AtUtc { get; private init; }

    public static InboundMessageAction Record(Guid receiptId, string action, string fromState, DateTime atUtc) =>
        new(Guid.NewGuid(), receiptId, action, fromState, atUtc);

#pragma warning disable CS8618 // Used by EF Core only.
    private InboundMessageAction()
    {
    }
#pragma warning restore CS8618
}
