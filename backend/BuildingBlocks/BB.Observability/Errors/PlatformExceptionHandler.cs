using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace BB.Observability.Errors;

/// <summary>
/// An unhandled exception in an endpoint (docs/plans/LOGGING-PLAN.md §6): a new <see cref="ErrorId"/>, logged once at
/// <c>Error</c> with the exception and <c>error.id</c>, kept in the request (so the request line carries it at
/// <c>Warning</c>), and a 500 problem with <c>errorId</c> and <c>traceId</c> only: never the exception's message,
/// type or stack trace, in any environment.
/// <para>
/// A request the client cancelled never reaches this handler: ASP.NET Core's exception handler middleware answers
/// it with 499 and logs it at <c>Debug</c>, so it is not an error.
/// </para>
/// </summary>
internal sealed partial class PlatformExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<PlatformExceptionHandler> logger) : IExceptionHandler
{
    internal const string Title = "An unexpected error occurred.";
    internal const string Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1";

    /// <summary>Same code and text as <c>BB.Domain.Concurrency.Conflict</c>, which the use cases return for a stale version.</summary>
    internal const string ConcurrencyConflictCode = "Concurrency.Conflict";

    internal const string ConcurrencyConflictMessage =
        "Someone else changed this record after you opened it. Reload it to see their change, then make yours again.";

    /// <summary>Same code as a unique-rule error of a use case: another request saved the same value first.</summary>
    internal const string DuplicateCode = "Conflict.Duplicate";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // Round-2 B-01: two saves of the same row raced and this one lost (EF's concurrency token), or a unique index
        // refused a value another request saved first. Not a bug: 409, as for the use cases' own checks.
        if (ConflictOf(exception) is { } conflict)
        {
            LostRace(logger, httpContext.Request.Method, (httpContext.Request.PathBase + httpContext.Request.Path).Value ?? "/", conflict.Code);
            httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
            await problemDetails.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = new ValidationProblemDetails(new Dictionary<string, string[]> { [string.Empty] = [conflict.Message] })
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "Conflict",
                    Extensions = { ["codes"] = new[] { conflict.Code } },
                },
            });
            return true;
        }

        var errorId = ErrorId.New();
        httpContext.SetErrorId(errorId);

        // The middleware has cleared the endpoint by now; its feature keeps the one that failed.
        var endpoint = httpContext.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? httpContext.GetEndpoint();
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? (httpContext.Request.PathBase + httpContext.Request.Path).Value;

        using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId.Value }))
        {
            UnhandledException(logger, exception, httpContext.Request.Method, route ?? "/");
        }

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        // The exception is not passed on: nothing about it goes into the answer. errorId and traceId are added by
        // the problem details customization (ObservabilityExtensions).
        await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = Title,
                Type = Type,
            },
        });
        return true;
    }

    /// <summary>
    /// EF Core's <c>DbUpdateConcurrencyException</c>, or a <c>DbUpdateException</c> over a unique-constraint violation
    /// (Oracle ORA-00001). Matched by type name: this building block does not reference EF Core.
    /// </summary>
    internal static (string Code, string Message)? ConflictOf(Exception exception)
    {
        for (var type = exception.GetType(); type is not null; type = type.BaseType)
        {
            if (type.FullName == "Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException")
            {
                return (ConcurrencyConflictCode, ConcurrencyConflictMessage);
            }
        }

        if (exception.GetType().FullName == "Microsoft.EntityFrameworkCore.DbUpdateException"
            && exception.InnerException?.Message.Contains("ORA-00001", StringComparison.Ordinal) == true)
        {
            return (DuplicateCode, "Another change saved the same value first. Reload and try again.");
        }

        return null;
    }

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Lost a concurrent save for {Method} {Route}: 409 {Code}")]
    private static partial void LostRace(ILogger logger, string method, string route, string code);

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Unhandled exception for {Method} {Route}")]
    private static partial void UnhandledException(ILogger logger, Exception exception, string method, string route);
}
