using BB.Domain;
using Integration.Domain.InboundMessages.Enums;

namespace Integration.Domain.InboundMessages;

public static class InboundMessageErrors
{
    public const string WrongStateCode = "InboundMessage.State.Wrong";

    public static Error NotFound(Guid receiptId) => Error.NotFound("InboundMessage.NotFound", $"Inbound message '{receiptId}' was not found.");

    public static Error WrongState(Guid receiptId, InboundMessageState state) =>
        Error.Conflict(WrongStateCode, $"Inbound message '{receiptId}' is {state}; only Failed messages can be replayed.");
}
