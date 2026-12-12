namespace Integration.Domain.InboundMessages;

public interface IInboundMessageRepository
{
    Task<InboundMessage?> GetAsync(Guid receiptId, CancellationToken cancellationToken);

    void AddAction(InboundMessageAction action);
}
