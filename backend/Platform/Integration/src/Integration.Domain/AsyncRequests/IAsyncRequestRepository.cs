namespace Integration.Domain.AsyncRequests;

public interface IAsyncRequestRepository
{
    Task<AsyncRequest?> GetAsync(Guid requestId, CancellationToken cancellationToken);

    void AddAction(AsyncRequestAction action);
}
