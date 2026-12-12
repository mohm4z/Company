using System.Buffers.Text;
using System.Text.Json;
using BB.Application.Paging;

namespace Workflow.Application.Models;

/// <summary>Unique natural key used for definition, queue, calendar and setting catalogue pages.</summary>
public sealed record CatalogCursor(string View, string First, string Second, string Third = "", int Version = 0)
{
    public static bool TryRead(string? token, string view, int size, out CatalogCursor? after)
    {
        after = null;
        if (size is < 1 or > 200 || token?.Length > 4096) return false;
        if (token is null) return true;
        try
        {
            after = JsonSerializer.Deserialize<CatalogCursor>(Base64Url.DecodeFromChars(token));
            return after is { First: not null, Second: not null, Third: not null } && after.View == view;
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            return false;
        }
    }

    public static CursorPage<T> Page<T>(IReadOnlyList<T> rows, int size, Func<T, CatalogCursor> key)
    {
        if (rows.Count <= size) return new(rows, null, null);
        var next = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(key(rows[size - 1])));
        return new([.. rows.Take(size)], next, null);
    }
}
