using BB.Domain;

namespace ErrorCatalog;

/// <summary>
/// The closed tables of Constitution Article 5 (docs/plans/ERROR-HANDLING-PLAN.md §3.2, §5): the five categories, the
/// kinds each one allows, and the HTTP status of each kind. The tool checks catalogs and writes the reference page from
/// these tables; <c>BB.Web</c> maps kinds to statuses with the same table (phase E2).
/// </summary>
public static class Rules
{
    public sealed record Category(string Code, string Meaning, string UserAction, IReadOnlyList<ErrorType> Kinds);

    public static IReadOnlyList<Category> Categories { get; } =
    [
        new("VAL", "The input is wrong: missing, too long, bad format, out of range.", "Correct the input", [ErrorType.Validation]),
        new("BUS", "A business rule refuses well-formed input: not found, already used, wrong state, not allowed for this record.", "Follow the rule, pick another record",
            [ErrorType.NotFound, ErrorType.Conflict, ErrorType.Forbidden, ErrorType.Unprocessable]),
        new("SEC", "Authentication and authorization: not signed in, no permission, locked account, too many attempts.", "Sign in, ask for access, wait",
            [ErrorType.Unauthenticated, ErrorType.Forbidden, ErrorType.TooManyRequests]),
        new("INT", "A dependency or third party: unavailable, timed out, refused by the partner, not configured.", "Try later; or the partner refused",
            [ErrorType.Unavailable, ErrorType.Unprocessable, ErrorType.Conflict]),
        new("SYS", "System and protocol: unexpected failure, stale version, idempotency key, precondition header, payload or URI too large, malformed request, rate limit, no route.", "Reload or retry; for an unexpected failure give the error id to support",
            [ErrorType.Validation, ErrorType.Conflict, ErrorType.Unprocessable, ErrorType.PreconditionFailed, ErrorType.PreconditionRequired,
             ErrorType.PayloadTooLarge, ErrorType.UriTooLong, ErrorType.TooManyRequests, ErrorType.Unexpected, ErrorType.NotFound]),
    ];

    /// <summary>Kind → HTTP status (plan §5). Every <see cref="ErrorType"/> has exactly one row.</summary>
    public static IReadOnlyDictionary<ErrorType, int> HttpStatus { get; } = new Dictionary<ErrorType, int>
    {
        [ErrorType.Validation] = 400,
        [ErrorType.Unauthenticated] = 401,
        [ErrorType.Forbidden] = 403,
        [ErrorType.NotFound] = 404,
        [ErrorType.Conflict] = 409,
        [ErrorType.PreconditionFailed] = 412,
        [ErrorType.PayloadTooLarge] = 413,
        [ErrorType.UriTooLong] = 414,
        [ErrorType.Unprocessable] = 422,
        [ErrorType.PreconditionRequired] = 428,
        [ErrorType.TooManyRequests] = 429,
        [ErrorType.Unexpected] = 500,
        [ErrorType.Unavailable] = 503,
    };

    public static Category? FindCategory(string code) => Categories.FirstOrDefault(c => c.Code == code);

    /// <summary>The kind named <paramref name="name"/> exactly (case-sensitive, no numbers), or null.</summary>
    public static ErrorType? ParseKind(string name) =>
        Enum.GetNames<ErrorType>().Contains(name, StringComparer.Ordinal) ? Enum.Parse<ErrorType>(name) : null;
}
