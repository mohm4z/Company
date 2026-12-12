using Audit.Application.Abstractions;
using Audit.Domain.AuditRecords.Enums;
using BB.Domain;

namespace Audit.Application.Features.AuditRecords.Queries.SearchAuditTrail;

/// <summary>
/// Handles <see cref="SearchAuditTrailQuery"/>: checks the input, limits the categories to what the caller may see, and
/// reads one row more than the page to know whether there is a next page (keyset paging, see <see cref="AuditCursor"/>).
/// </summary>
public sealed class SearchAuditTrailQueryHandler(IAuditRecordReadStore store, IClock clock)
{
    public const int DefaultPageSize = 25;
    public const int DefaultDays = 7;

    public async Task<Result<AuditPage>> Handle(SearchAuditTrailQuery query, CancellationToken cancellationToken)
    {
        if (query.PageSize is < 1 or > AuditErrors.MaxPageSize)
        {
            return AuditErrors.PageSize;
        }

        var from = query.From.HasValue ? AsUtc(query.From.Value) : (DateTime?)null;
        var to = query.To.HasValue ? AsUtc(query.To.Value) : (DateTime?)null;
        if (from > to)
        {
            return AuditErrors.Range;
        }

        if (from is null && to is null && Clean(query.CorrelationId) is null)
        {
            from = clock.UtcNow.AddDays(-DefaultDays);
        }

        IReadOnlyList<AuditCategory> categories = query.Access.Categories;
        if (Clean(query.Category) is { } requested)
        {
            if (!Enum.TryParse<AuditCategory>(requested, ignoreCase: true, out var category) || !Enum.IsDefined(category))
            {
                return AuditErrors.Category;
            }

            categories = [.. categories.Where(c => c == category)];
        }

        AuditCursor? after = null;
        if (Clean(query.Cursor) is { } cursor && !AuditCursor.TryDecode(cursor, out after))
        {
            return AuditErrors.Cursor;
        }

        // Nothing the caller may see: answer without asking the database.
        if (categories.Count == 0)
        {
            return new AuditPage([], null);
        }

        var rows = await store.SearchAsync(
            new AuditSearchCriteria(
                categories,
                Clean(query.Service),
                Clean(query.EntityType),
                Clean(query.EntityId),
                Clean(query.Action),
                query.ActorId,
                Clean(query.CorrelationId),
                from,
                to,
                Clean(query.Text),
                after,
                query.PageSize + 1),
            cancellationToken);

        var page = rows.Take(query.PageSize).ToList();
        var next = rows.Count > query.PageSize ? new AuditCursor(page[^1].Record.OccurredAtUtc, page[^1].Position).Encode() : null;
        return new AuditPage([.. page.Select(r => AuditRecordDto.From(r.Record))], next);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // A time without offset is taken as UTC; one with an offset was already converted by the binder.
    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
