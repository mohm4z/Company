using BB.Application.Paging;
using BB.Domain;

namespace Integration.Application.Features.Calls.Queries.ListCalls;

/// <summary>The calls log (docs/plans/INTEGRATION-PLAN.md §11 <c>GET /integration/calls</c>), keyset-paged, newest first.</summary>
public sealed class ListCallsQueryHandler(ICallReadStore store)
{
    public const int MaxPageSize = 200;

    public async Task<Result<CursorPage<CallDto>>> Handle(ListCallsQuery query, CancellationToken cancellationToken)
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

        if (query.Filter.FromUtc is { } from && query.Filter.ToUtc is { } to && from >= to)
        {
            return CallErrors.RangeInvalid;
        }

        var size = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var rows = await store.ListAsync(query.Filter, after, size + 1, cancellationToken);
        var page = rows.Take(size).ToList();
        var next = rows.Count > size ? new CallCursor(page[^1].AtUtc, page[^1].CallId).Encode() : null;
        return new CursorPage<CallDto>(page, next, null);
    }
}
