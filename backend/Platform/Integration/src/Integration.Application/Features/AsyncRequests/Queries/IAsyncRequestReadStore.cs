using Integration.Application.Features.Calls;

namespace Integration.Application.Features.AsyncRequests.Queries;

/// <summary>Reads of INT_ASYNC_REQUESTS for the management API.</summary>
public interface IAsyncRequestReadStore
{
    /// <summary>Up to <paramref name="take"/> requests after <paramref name="after"/> (created time and id), newest first.</summary>
    Task<IReadOnlyList<AsyncRequestDto>> ListAsync(AsyncRequestFilter filter, CallCursor? after, int take, CancellationToken cancellationToken);

    /// <summary>The request, its payload and result, and its attempt rows (oldest first).</summary>
    Task<(AsyncRequestDto Request, string Payload, string? Result, IReadOnlyList<CallDto> Attempts)?> GetAsync(Guid requestId, CancellationToken cancellationToken);
}
