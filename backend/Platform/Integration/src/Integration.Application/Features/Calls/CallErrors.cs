using BB.Domain;

namespace Integration.Application.Features.Calls;

public static class CallErrors
{
    public static readonly Error CursorInvalid = Error.Validation("Calls.Cursor.Invalid", "The cursor is not valid. Start again from the first page.", "cursor");

    public static readonly Error RangeInvalid = Error.Validation("Calls.Range.Invalid", "'from' must be before 'to'.", "from");

    public static Error NotFound(Guid id) => Error.NotFound("Calls.NotFound", $"Call '{id}' was not found (rows are kept 30 days).");
}
