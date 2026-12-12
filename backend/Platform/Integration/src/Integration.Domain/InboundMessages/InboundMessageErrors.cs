using BB.Domain;
using Integration.Domain.Errors;
using Integration.Domain.InboundMessages.Enums;

namespace Integration.Domain.InboundMessages;

/// <summary>Errors of inbound messages, built from the Integration catalog (<see cref="IntegrationErrorCodes"/>).</summary>
public static class InboundMessageErrors
{
    public static Error NotFound(Guid receiptId) => IntegrationErrorCodes.InboundMessage.NotFound.ToError();

    public static Error WrongState(Guid receiptId, InboundMessageState state) =>
        IntegrationErrorCodes.InboundMessage.State.Wrong.ToError() with { Message = $"The message is {state}; only Failed messages can be replayed." };
}
