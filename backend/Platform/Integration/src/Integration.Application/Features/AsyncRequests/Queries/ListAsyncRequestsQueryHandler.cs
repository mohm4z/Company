using BB.Application.Paging;
using BB.Domain;
using Integration.Application.Features.Calls;

namespace Integration.Application.Features.AsyncRequests.Queries;

public sealed record ListAsyncRequestsQuery(AsyncRequestFilter Filter, string? Cursor, int PageSize);

/// <summary><c>GET /integration/async-requests</c> (docs/plans/INTEGRATION-PLAN.md §11), keyset-paged, newest first.</summary>
public sealed class ListAsyncRequestsQueryHandler(IAsyncRequestReadStore store)
{
    public const int MaxPageSize = 200;

    public async Task<Result<CursorPage<AsyncRequestDto>>> Handle(ListAsyncRequestsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        CallCursor? after = null;
        if (!string.IsNullOrEmpty(query.Cursor))
        {
            after = CallCursor.TryDecode(query.Cursor);
            if (after is null)
            {
                return CallErrors.CursorInvalid;
            }
        }

        var size = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var rows = await store.ListAsync(query.Filter, after, size + 1, cancellationToken);
        var page = rows.Take(size).ToList();
        var next = rows.Count > size ? new CallCursor(page[^1].CreatedAtUtc, page[^1].RequestId).Encode() : null;
        return new CursorPage<AsyncRequestDto>(page, next, null);
    }
}

/// <summary><c>GET /integration/async-requests/{id}</c>: bodies only for <c>Integration.Payloads.View</c>.</summary>
public sealed class GetAsyncRequestQueryHandler(IAsyncRequestReadStore store)
{
    public async Task<Result<AsyncRequestDetailsDto>> Handle(Guid requestId, bool payloadsVisible, CancellationToken cancellationToken)
    {
        var found = await store.GetAsync(requestId, cancellationToken);
        if (found is not { } row)
        {
            return Result.Failure<AsyncRequestDetailsDto>(Domain.AsyncRequests.AsyncRequestErrors.NotFound(requestId));
        }

        return new AsyncRequestDetailsDto(
            row.Request, payloadsVisible, payloadsVisible ? row.Payload : null, payloadsVisible ? row.Result : null, row.Attempts);
    }
}
