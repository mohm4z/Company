namespace BB.Domain;

/// <summary>
/// Kind of failure; the HTTP status follows from it through one closed table (Constitution Article 5,
/// docs/plans/ERROR-HANDLING-PLAN.md §5). The enum keeps its historical name <c>ErrorType</c> (the plan calls it the
/// "kind"): extending it was the smaller change than renaming it (plan E1, As built). New values are appended so the
/// existing numeric values never change.
/// </summary>
public enum ErrorType
{
    /// <summary>The input is wrong (400). <c>VAL</c> codes; <c>SYS</c> codes for protocol input only.</summary>
    Validation,

    /// <summary>The resource does not exist (404). <c>BUS</c> codes; <c>SYS</c> only for "no such route".</summary>
    NotFound,

    /// <summary>Uniqueness, stale version, wrong state, idempotency key in use (409).</summary>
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

    /// <summary>The caller may not do this (403): no permission, or not allowed for this record.</summary>
    Forbidden,

    /// <summary>The caller is not signed in or the session ended (401). Produced by the pipeline only.</summary>
    Unauthenticated,

    /// <summary>A precondition header (<c>If-Match</c>) names a stale version (412). Produced by the pipeline only.</summary>
    PreconditionFailed,

    /// <summary>A route that requires a precondition header got none (428). Produced by the pipeline only.</summary>
    PreconditionRequired,

    /// <summary>The request body is larger than allowed (413). Produced by the pipeline only.</summary>
    PayloadTooLarge,

    /// <summary>The request URI or query string is longer than allowed (414). Produced by the pipeline only.</summary>
    UriTooLong,

    /// <summary>The caller sent too many requests (429, with <c>Retry-After</c>). Produced by the pipeline only.</summary>
    TooManyRequests,

    /// <summary>An unexpected failure (500, with an error id). Produced by the exception handlers only.</summary>
    Unexpected,
}

/// <summary>
/// Domain/application error, made only from a catalog definition: <c>XxxErrorCodes.Customer.Email.Taken.ToError()</c>
/// (<see cref="ErrorCode.ToError(ValueTuple{string, object}[])"/>; Constitution 5.4, docs/plans/ERROR-HANDLING-PLAN.md D8).
/// <see cref="Code"/>, <see cref="Type"/> and <see cref="Name"/> come from the definition and cannot be changed outside
/// <c>BB.Domain</c>, so a code that is not in a catalog cannot be produced; a site may give a more precise English
/// <see cref="Message"/>, another <see cref="Field"/>, the <see cref="ErrorId"/> it logged or extra <see cref="Params"/>
/// (<c>vendorCode</c>) with <c>with { ... }</c>.
/// </summary>
public sealed record Error
{
    private static readonly IReadOnlyDictionary<string, object> NoParams = new Dictionary<string, object>();

    internal Error(string code, string message, ErrorType type, string? field)
    {
        Code = code;
        Message = message;
        Type = type;
        Field = field;
    }

    /// <summary>The code on the wire, in logs and shown to the user: <c>&lt;CAT&gt;-&lt;SVC&gt;-&lt;NNNN&gt;</c>.</summary>
    public string Code { get; internal init; }

    /// <summary>The English message (the answer's <c>detail</c> and <c>errors</c>); the user sees the catalog text of the code.</summary>
    public string Message { get; init; }

    /// <summary>The kind; the HTTP status follows from it (Constitution 5.5).</summary>
    public ErrorType Type { get; internal init; }

    /// <summary>The input the error belongs to, if any (the definition's default field unless the site gave another).</summary>
    public string? Field { get; init; }

    /// <summary>
    /// The error id (docs/plans/LOGGING-PLAN.md) of an <see cref="ErrorType.Unavailable"/> failure, as logged where it
    /// happened, so the user's message and the operator's log meet.
    /// </summary>
    public string? ErrorId { get; init; }

    /// <summary>The readable name of the catalog definition the error was made from (<c>Customer.Email.Taken</c>).</summary>
    public string? Name { get; internal init; }

    /// <summary>
    /// The values of the message's placeholders (<c>{max}</c> → <c>200</c>), so the frontend can fill the Arabic and
    /// English message of the code (plan D12), plus support values such as a partner's <c>vendorCode</c> (plan §6, D15).
    /// Never personal data or secrets.
    /// </summary>
    public IReadOnlyDictionary<string, object> Params { get; init; } = NoParams;

    /// <summary>
    /// The one sanctioned path for an error that another of our services produced and sent over the wire (gRPC,
    /// docs/plans/ERROR-HANDLING-PLAN.md §7, D14): the caller keeps the server's code. Internal to <c>BB.Domain</c> and
    /// visible only to <c>BB.Grpc</c>, which decodes the <c>google.rpc.ErrorInfo</c> of an answer; it accepts only a
    /// well-formed <c>&lt;CAT&gt;-&lt;SVC&gt;-&lt;NNNN&gt;</c> code and a defined kind, so no other path can invent a code.
    /// </summary>
    /// <returns>Null when <paramref name="code"/> is not a well-formed code or <paramref name="kind"/> is not defined.</returns>
    internal static Error? Received(
        string? code, ErrorType kind, string message, string? field, IReadOnlyDictionary<string, object>? parameters, string? errorId)
    {
        if (!IsWellFormedCode(code) || !Enum.IsDefined(kind))
        {
            return null;
        }

        return new Error(code!, message, kind, string.IsNullOrEmpty(field) ? null : field)
        {
            ErrorId = string.IsNullOrEmpty(errorId) ? null : errorId,
            Params = parameters is { Count: > 0 } ? new Dictionary<string, object>(parameters, StringComparer.Ordinal) : NoParams,
        };
    }

    /// <summary>True for <c>^(VAL|BUS|SEC|INT|SYS)-[A-Z]{3}-[0-9]{4}$</c> (Constitution 5.2).</summary>
    internal static bool IsWellFormedCode(string? code) =>
        code is { Length: 12 }
        && code[..3] is "VAL" or "BUS" or "SEC" or "INT" or "SYS"
        && code[3] == '-' && code[7] == '-'
        && code[4..7].All(c => c is >= 'A' and <= 'Z')
        && code[8..].All(c => c is >= '0' and <= '9');

    /// <summary>Value equality that compares <see cref="Params"/> by content (a dictionary compares by reference).</summary>
    public bool Equals(Error? other) =>
        other is not null
        && Code == other.Code
        && Message == other.Message
        && Type == other.Type
        && Field == other.Field
        && ErrorId == other.ErrorId
        && Name == other.Name
        && Params.Count == other.Params.Count
        && Params.All(p => other.Params.TryGetValue(p.Key, out var value) && Equals(p.Value, value));

    public override int GetHashCode() => HashCode.Combine(Code, Message, Type, Field, ErrorId, Name, Params.Count);
}
