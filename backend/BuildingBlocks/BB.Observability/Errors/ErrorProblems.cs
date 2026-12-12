using System.Text.Json.Serialization;
using BB.Domain;
using BB.Domain.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BB.Observability.Errors;

/// <summary>
/// The one Problem Details answer of every host (Constitution 5.5, 5.6; docs/plans/ERROR-HANDLING-PLAN.md §5, §6): the
/// closed kind → HTTP status table, the severity order, one fixed <c>type</c> and <c>title</c> per status, and the
/// members every non-2xx carries:
/// <code>
/// { "type", "title", "status", "detail",
///   "codes":   [ "BUS-SAL-0001" ],                                   every code of the answer
///   "details": [ { "code": "BUS-SAL-0001", "field": "Email", "params": { … } } ],
///   "errors":  { "Email": [ "…" ] },                                 400 / 409 / 422 (form answers)
///   "traceId", "errorId" }                                           errorId: 500, and 503 when one was logged
/// </code>
/// It lives here, not in <c>BB.Web</c>, because the exception handler and the status-code pages build the same answer and
/// Web.Bff, Integration.Gateway and Notification.Api use this building block without <c>BB.Web</c>; <c>BB.Web</c>'s
/// <c>ToProblem()</c> and <c>PlatformProblems</c> build on it (plan E2, As built).
/// </summary>
public static class ErrorProblems
{
    /// <summary>Problem Details extension: every code of the answer (kept for the current client).</summary>
    public const string CodesMember = "codes";

    /// <summary>Problem Details extension: one <see cref="ErrorDetail"/> per error.</summary>
    public const string DetailsMember = "details";

    /// <summary>Problem Details extension: the support reference of a logged failure.</summary>
    public const string ErrorIdMember = "errorId";

    /// <summary>The fixed <c>detail</c> of a <c>500</c> (plan §6): nothing about the exception, in any environment.</summary>
    public const string UnexpectedDetail = "An unexpected error occurred.";

    /// <summary>Kind → HTTP status (Constitution 5.5). Every <see cref="ErrorType"/> has exactly one row.</summary>
    public static IReadOnlyDictionary<ErrorType, int> HttpStatus { get; } = new Dictionary<ErrorType, int>
    {
        [ErrorType.Validation] = StatusCodes.Status400BadRequest,
        [ErrorType.Unauthenticated] = StatusCodes.Status401Unauthorized,
        [ErrorType.Forbidden] = StatusCodes.Status403Forbidden,
        [ErrorType.NotFound] = StatusCodes.Status404NotFound,
        [ErrorType.Conflict] = StatusCodes.Status409Conflict,
        [ErrorType.PreconditionFailed] = StatusCodes.Status412PreconditionFailed,
        [ErrorType.PayloadTooLarge] = StatusCodes.Status413PayloadTooLarge,
        [ErrorType.UriTooLong] = StatusCodes.Status414UriTooLong,
        [ErrorType.Unprocessable] = StatusCodes.Status422UnprocessableEntity,
        [ErrorType.PreconditionRequired] = StatusCodes.Status428PreconditionRequired,
        [ErrorType.TooManyRequests] = StatusCodes.Status429TooManyRequests,
        [ErrorType.Unexpected] = StatusCodes.Status500InternalServerError,
        [ErrorType.Unavailable] = StatusCodes.Status503ServiceUnavailable,
    };

    /// <summary>
    /// The kinds from the most severe to the least: when a result holds several errors, the first kind of this list that
    /// one of them has decides the status. Constitution 5.5 orders the kinds a use case returns (<c>Unexpected</c> &gt;
    /// <c>Unavailable</c> &gt; <c>Forbidden</c> &gt; <c>NotFound</c> &gt; <c>Conflict</c> &gt; <c>Unprocessable</c> &gt;
    /// <c>Validation</c>); the pipeline-only kinds sit where their check runs: authentication before everything, the
    /// request-level refusals (rate, size) before the resource, the precondition header before the conflict.
    /// </summary>
    public static IReadOnlyList<ErrorType> Severity { get; } =
    [
        ErrorType.Unexpected,
        ErrorType.Unavailable,
        ErrorType.Unauthenticated,
        ErrorType.Forbidden,
        ErrorType.TooManyRequests,
        ErrorType.PayloadTooLarge,
        ErrorType.UriTooLong,
        ErrorType.NotFound,
        ErrorType.PreconditionRequired,
        ErrorType.PreconditionFailed,
        ErrorType.Conflict,
        ErrorType.Unprocessable,
        ErrorType.Validation,
    ];

    /// <summary>One fixed <c>type</c> link and <c>title</c> per status (RFC 9110 / RFC 6585 reason phrases).</summary>
    private static readonly Dictionary<int, (string Type, string Title)> Statuses = new()
    {
        [400] = ("https://tools.ietf.org/html/rfc9110#section-15.5.1", "Bad Request"),
        [401] = ("https://tools.ietf.org/html/rfc9110#section-15.5.2", "Unauthorized"),
        [403] = ("https://tools.ietf.org/html/rfc9110#section-15.5.4", "Forbidden"),
        [404] = ("https://tools.ietf.org/html/rfc9110#section-15.5.5", "Not Found"),
        [405] = ("https://tools.ietf.org/html/rfc9110#section-15.5.6", "Method Not Allowed"),
        [409] = ("https://tools.ietf.org/html/rfc9110#section-15.5.10", "Conflict"),
        [412] = ("https://tools.ietf.org/html/rfc9110#section-15.5.13", "Precondition Failed"),
        [413] = ("https://tools.ietf.org/html/rfc9110#section-15.5.14", "Content Too Large"),
        [414] = ("https://tools.ietf.org/html/rfc9110#section-15.5.15", "URI Too Long"),
        [415] = ("https://tools.ietf.org/html/rfc9110#section-15.5.16", "Unsupported Media Type"),
        [422] = ("https://tools.ietf.org/html/rfc9110#section-15.5.21", "Unprocessable Content"),
        [428] = ("https://tools.ietf.org/html/rfc6585#section-3", "Precondition Required"),
        [429] = ("https://tools.ietf.org/html/rfc6585#section-4", "Too Many Requests"),
        [500] = ("https://tools.ietf.org/html/rfc9110#section-15.6.1", "Internal Server Error"),
        [502] = ("https://tools.ietf.org/html/rfc9110#section-15.6.3", "Bad Gateway"),
        [503] = ("https://tools.ietf.org/html/rfc9110#section-15.6.4", "Service Unavailable"),
        [504] = ("https://tools.ietf.org/html/rfc9110#section-15.6.5", "Gateway Timeout"),
    };

    /// <summary>
    /// The platform code an answer gets when whoever produced it gave none: an empty 401 / 403 / 404 / 405 / 413 / 429 /
    /// 5xx of the pipeline (authentication, authorization, routing, Kestrel, rate limiters) or a hand-made problem not yet
    /// migrated to a catalog (plan phases E3, E4). A status without a generic meaning (409, 422 …) has none: only an
    /// error of a catalog can say what conflicted.
    /// </summary>
    private static readonly Dictionary<int, ErrorCode> FallbackCodes = new()
    {
        [400] = PlatformErrorCodes.Request.Malformed,
        [401] = PlatformErrorCodes.Authentication.Required,
        [403] = PlatformErrorCodes.Permission.Denied,
        [404] = PlatformErrorCodes.Route.NotFound,
        // The path exists but not for this method: no route for this request.
        [405] = PlatformErrorCodes.Route.NotFound,
        [411] = PlatformErrorCodes.Request.Malformed,
        [412] = PlatformErrorCodes.Precondition.Failed,
        [413] = PlatformErrorCodes.Request.PayloadTooLarge,
        [415] = PlatformErrorCodes.Request.Malformed,
        [428] = PlatformErrorCodes.Precondition.Required,
        [429] = PlatformErrorCodes.RateLimit.Exceeded,
        [431] = PlatformErrorCodes.Request.PayloadTooLarge,
        [500] = PlatformErrorCodes.Unexpected,
        [501] = PlatformErrorCodes.Unexpected,
        // Web.Bff's proxy: the service behind it did not answer (plan §5: a dependency's failure is Unavailable).
        [502] = PlatformErrorCodes.Dependency.Unavailable,
        [503] = PlatformErrorCodes.Dependency.Unavailable,
        [504] = PlatformErrorCodes.Dependency.Unavailable,
    };

    /// <summary>The HTTP status of <paramref name="kind"/> (Constitution 5.5).</summary>
    public static int StatusOf(ErrorType kind) =>
        HttpStatus.TryGetValue(kind, out var status) ? status : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown error kind.");

    /// <summary>The fixed <c>type</c> link of <paramref name="status"/>, or null for a status outside the table.</summary>
    public static string? TypeOf(int status) => Statuses.TryGetValue(status, out var entry) ? entry.Type : null;

    /// <summary>The fixed <c>title</c> of <paramref name="status"/>, or null for a status outside the table.</summary>
    public static string? TitleOf(int status) => Statuses.TryGetValue(status, out var entry) ? entry.Title : null;

    /// <summary>The platform code of an answer with <paramref name="status"/> that has none, or null.</summary>
    public static ErrorCode? FallbackCodeOf(int status) => FallbackCodes.GetValueOrDefault(status);

    /// <summary>
    /// The answer of a failed result: the status of the most severe kind (<see cref="Severity"/>); <c>detail</c> is the
    /// first error's message of that kind. The form answers (400, 409, 422) keep every error, in <c>codes</c>,
    /// <c>details</c> and the field messages of <c>errors</c> (an error without a field under <c>""</c>, the form's general
    /// message), as the forms read them today; any other status keeps only the errors of its kind (a 503 is about the
    /// dependency, not about the fields). A 503's <c>errorId</c> is the one its error carries; a 500's is added by the
    /// exception handler.
    /// </summary>
    public static ProblemDetails Create(IReadOnlyCollection<Error> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            throw new ArgumentException("A problem needs at least one error.", nameof(errors));
        }

        var kind = Severity.First(k => errors.Any(e => e.Type == k));
        var status = StatusOf(kind);
        var isForm = status is StatusCodes.Status400BadRequest or StatusCodes.Status409Conflict or StatusCodes.Status422UnprocessableEntity;
        var shown = isForm ? errors.ToList() : errors.Where(e => e.Type == kind).ToList();
        var first = shown.First(e => e.Type == kind);

        ProblemDetails problem = isForm
            ? new ValidationProblemDetails(shown
                .GroupBy(e => e.Field ?? string.Empty)
                .ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray()))
            : new ProblemDetails();
        problem.Status = status;
        problem.Type = TypeOf(status);
        problem.Title = TitleOf(status);
        problem.Detail = kind == ErrorType.Unexpected ? UnexpectedDetail : first.Message;
        problem.Extensions[CodesMember] = shown.Select(e => e.Code).Distinct(StringComparer.Ordinal).ToArray();
        problem.Extensions[DetailsMember] = shown.Select(ErrorDetail.Of).ToArray();
        if (kind == ErrorType.Unavailable && shown.FirstOrDefault(e => e.ErrorId is not null)?.ErrorId is { } errorId)
        {
            problem.Extensions[ErrorIdMember] = errorId;
        }

        return problem;
    }

    /// <summary>The answer of one error (a pipeline refusal, a platform code).</summary>
    public static ProblemDetails Create(Error error) => Create([error]);

    /// <summary>
    /// The last step of every problem a host writes (<c>CustomizeProblemDetails</c>): an answer without codes gets the
    /// platform code of its status (<see cref="FallbackCodeOf"/>) and that code's message as <c>detail</c> when it has
    /// none; an answer with codes but no <c>details</c> gets one entry per code; <c>type</c> and <c>title</c> are filled
    /// from the fixed table when missing. Codes and titles an answer already has are kept.
    /// </summary>
    internal static void Complete(ProblemDetails problem, int status)
    {
        if (!problem.Extensions.TryGetValue(CodesMember, out var codes) || codes is null)
        {
            if (FallbackCodeOf(status) is { } code)
            {
                problem.Extensions[CodesMember] = new[] { code.Code };
                problem.Extensions[DetailsMember] = new[] { new ErrorDetail(code.Code, null, null) };
                problem.Detail ??= status == StatusCodes.Status500InternalServerError ? UnexpectedDetail : code.Message;
            }
        }
        else if (!problem.Extensions.ContainsKey(DetailsMember) && codes is IEnumerable<string> list)
        {
            problem.Extensions[DetailsMember] = list.Select(c => new ErrorDetail(c, null, null)).ToArray();
        }

        problem.Type ??= TypeOf(status);
        problem.Title ??= TitleOf(status);
    }

    /// <summary>The <c>codes</c> of a problem (most severe first), or an empty list when it has none.</summary>
    internal static IReadOnlyList<string> CodesOf(ProblemDetails problem) =>
        problem.Extensions.TryGetValue(CodesMember, out var codes) && codes is IEnumerable<string> list
            ? list.Where(code => !string.IsNullOrEmpty(code)).ToArray()
            : [];
}

/// <summary>
/// One entry of a problem's <c>details</c> (plan §6): the code, the request property it belongs to (PascalCase, as in the
/// request; absent when none) and the values of its message's placeholders (absent when it has none), so the frontend
/// can show the catalog message of the code in the user's language.
/// </summary>
public sealed record ErrorDetail(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("field"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field,
    [property: JsonPropertyName("params"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, object>? Params)
{
    public static ErrorDetail Of(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new ErrorDetail(error.Code, error.Field, error.Params.Count == 0 ? null : error.Params);
    }
}
