namespace BB.Domain;

/// <summary>Kind of failure, used by the API layer to choose the HTTP status code.</summary>
public enum ErrorType
{
    Validation,
    NotFound,
    Conflict,

    /// <summary>
    /// The input is well-formed but was refused on its merits, typically by a third party (a tax number the registry
    /// does not know): 422.
    /// </summary>
    Unprocessable,

    /// <summary>
    /// A dependency the use case cannot continue without did not answer (a third party through Integration, its
    /// circuit open, a timeout): 503 with the <see cref="Error.ErrorId"/>, nothing was changed; the user may try later.
    /// </summary>
    Unavailable,
}

/// <summary>Domain/application error. <paramref name="Field"/> names the input the error belongs to, if any.</summary>
public sealed record Error(string Code, string Message, ErrorType Type = ErrorType.Validation, string? Field = null)
{
    /// <summary>
    /// The error id (docs/plans/LOGGING-PLAN.md) of an <see cref="ErrorType.Unavailable"/> failure, as logged where it
    /// happened, so the user's message and the operator's log meet.
    /// </summary>
    public string? ErrorId { get; init; }

    public static Error Validation(string code, string message, string? field = null) => new(code, message, ErrorType.Validation, field);

    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);

    public static Error Conflict(string code, string message, string? field = null) => new(code, message, ErrorType.Conflict, field);

    public static Error Unprocessable(string code, string message, string? field = null) => new(code, message, ErrorType.Unprocessable, field);

    public static Error Unavailable(string code, string message, string? errorId) => new(code, message, ErrorType.Unavailable) { ErrorId = errorId };
}
