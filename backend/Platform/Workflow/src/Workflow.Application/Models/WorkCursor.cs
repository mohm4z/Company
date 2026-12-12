using System.Buffers.Text;
using System.Globalization;
using System.Text;
using BB.Application.Paging;
using BB.Domain;
using Workflow.Domain;

namespace Workflow.Application.Models;

/// <summary>Last visible row in a dated work list. Tasks also sort by priority before time.</summary>
public sealed record WorkCursor(DateTime At, Guid Id, int Priority = 0)
{
    public static Error Invalid => WorkflowErrors.Page.ListInvalid;

    public static bool TryRead(string? token, string view, int size, out WorkCursor? after)
    {
        after = null;
        if (size is < WorkflowErrors.Page.MinSize or > WorkflowErrors.Page.MaxSize || token?.Length > 160) return false;
        if (token is null) return true;
        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(token)).Split('|');
            if (parts.Length != 4 || parts[0] != view
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTime.MaxValue.Ticks || !Guid.TryParseExact(parts[2], "N", out var id)
                || !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority)) return false;
            after = new WorkCursor(new DateTime(ticks, DateTimeKind.Utc), id, priority);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static CursorPage<T> Page<T>(IReadOnlyList<T> rows, int size, string view, Func<T, WorkCursor> position)
    {
        if (rows.Count <= size) return new CursorPage<T>(rows, null, null);
        var last = position(rows[size - 1]);
        var key = FormattableString.Invariant($"{view}|{last.At.Ticks}|{last.Id:N}|{last.Priority}");
        return new CursorPage<T>([.. rows.Take(size)], Base64Url.EncodeToString(Encoding.UTF8.GetBytes(key)), null);
    }
}
