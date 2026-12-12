using System.Globalization;
using BB.Domain;
using BB.Domain.Errors;
using BB.Observability.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace BB.Web;

/// <summary>
/// The answers of the request pipeline (Constitution 5.6, docs/plans/ERROR-HANDLING-PLAN.md §6): idempotency key,
/// precondition header, rate limit and authentication refusals, each with its platform code (<c>PLT</c>,
/// <see cref="PlatformErrorCodes"/>) and the one Problem Details shape. A filter, a guard or an endpoint of a building
/// block returns one of these; it never writes a problem by hand. A use case's failure goes through
/// <see cref="ResultHttpExtensions.ToProblem"/> instead.
/// </summary>
public static class PlatformProblems
{
    /// <summary>Seconds of the <c>Retry-After</c> of <see cref="IdempotencyInProgress"/>.</summary>
    public const int IdempotencyRetryAfterSeconds = 1;

    /// <summary>The problem of <paramref name="error"/> (any platform code, a field or params of its own).</summary>
    public static ProblemHttpResult Of(Error error) => TypedResults.Problem(ErrorProblems.Create(error));

    /// <summary>The problem of <paramref name="code"/> on its default field.</summary>
    public static ProblemHttpResult Of(ErrorCode code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Of(code.ToError());
    }

    /// <summary>400 <c>SYS-PLT-0005</c>: the endpoint requires an <c>Idempotency-Key</c> and the request has none.</summary>
    public static ProblemHttpResult IdempotencyKeyRequired() => Of(PlatformErrorCodes.Idempotency.KeyRequired);

    /// <summary>400 <c>SYS-PLT-0006</c>: the <c>Idempotency-Key</c> is not one value of 1-128 visible ASCII characters.</summary>
    public static ProblemHttpResult IdempotencyKeyInvalid() => Of(PlatformErrorCodes.Idempotency.KeyInvalid);

    /// <summary>422 <c>SYS-PLT-0007</c>: the key was used with a different request. Use a new key for a new request.</summary>
    public static ProblemHttpResult IdempotencyKeyReused() => Of(PlatformErrorCodes.Idempotency.KeyReused);

    /// <summary>
    /// 409 <c>SYS-PLT-0004</c>: a request with the key is still running. Sets <c>Retry-After</c> on
    /// <paramref name="response"/>: keep the key and send the request again after it.
    /// </summary>
    public static ProblemHttpResult IdempotencyInProgress(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Headers.RetryAfter = IdempotencyRetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return Of(PlatformErrorCodes.Idempotency.InProgress);
    }

    /// <summary>428 <c>SYS-PLT-0013</c>: a route that requires the version in <c>If-Match</c> got none.</summary>
    public static ProblemHttpResult PreconditionRequired() => Of(PlatformErrorCodes.Precondition.Required);

    /// <summary>412 <c>SYS-PLT-0014</c>: the <c>If-Match</c> version is no longer the record's.</summary>
    public static ProblemHttpResult PreconditionFailed() => Of(PlatformErrorCodes.Precondition.Failed);

    /// <summary>400 <c>SYS-PLT-0015</c>: the <c>If-Match</c> header is not a version.</summary>
    public static ProblemHttpResult PreconditionInvalid() => Of(PlatformErrorCodes.Precondition.Invalid);

    /// <summary>
    /// 429 <c>SYS-PLT-0012</c>; sets <c>Retry-After</c> on <paramref name="response"/> when <paramref name="retryAfter"/>
    /// is known (whole seconds, rounded up).
    /// </summary>
    public static ProblemHttpResult TooManyRequests(HttpResponse response, TimeSpan? retryAfter)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (retryAfter is { } delay)
        {
            response.Headers.RetryAfter = ((long)Math.Ceiling(Math.Max(0, delay.TotalSeconds))).ToString(CultureInfo.InvariantCulture);
        }

        return Of(PlatformErrorCodes.RateLimit.Exceeded);
    }

    /// <summary>401 <c>SEC-PLT-0001</c>: not signed in, or the session ended.</summary>
    public static ProblemHttpResult AuthenticationRequired() => Of(PlatformErrorCodes.Authentication.Required);

    /// <summary>403 <c>SEC-PLT-0002</c>: no permission for this.</summary>
    public static ProblemHttpResult PermissionDenied() => Of(PlatformErrorCodes.Permission.Denied);
}
