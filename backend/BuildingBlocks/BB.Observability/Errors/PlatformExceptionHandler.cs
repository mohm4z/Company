using BB.Domain;
using BB.Domain.Errors;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace BB.Observability.Errors;

/// <summary>
/// The HTTP boundary's one handler of exceptions (docs/plans/LOGGING-PLAN.md §6, docs/plans/ERROR-HANDLING-PLAN.md §7):
/// <list type="bullet">
/// <item>An unexpected exception: a new <see cref="ErrorId"/>, logged once at <c>Error</c> with the exception and
/// <c>error.id</c>, kept in the request (so the request line carries it at <c>Warning</c>), and a 500 problem with
/// <c>SYS-PLT-0001</c>, <c>errorId</c> and <c>traceId</c>: never the exception's message, type or stack trace, in any
/// environment.</item>
/// <item>A lost race at save time (EF's concurrency token): 409 <c>SYS-PLT-0002</c>, the code a stale version gets from
/// <c>BB.Domain.Concurrency.Check</c>; a unique index another request filled first: 409 <c>SYS-PLT-0008</c>.</item>
/// <item>A request ASP.NET Core or Kestrel could not read (<see cref="BadHttpRequestException"/>: malformed JSON, a value
/// that does not bind, a body over the limit): its own status, 400 <c>SYS-PLT-0009</c> or 413 <c>SYS-PLT-0011</c>. A
/// client error, not logged as an error.</item>
/// </list>
/// <para>
/// A request the client cancelled never reaches this handler: ASP.NET Core's exception handler middleware answers
/// it with 499 and logs it at <c>Debug</c>, so it is not an error.
/// </para>
/// </summary>
internal sealed partial class PlatformExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<PlatformExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var path = (httpContext.Request.PathBase + httpContext.Request.Path).Value ?? "/";

        // Round-2 B-01: two saves of the same row raced and this one lost (EF's concurrency token), or a unique index
        // refused a value another request saved first. Not a bug: 409, as for the use cases' own checks.
        if (ConflictOf(exception) is { } conflict)
        {
            LostRace(logger, httpContext.Request.Method, path, conflict.Code);
            await WriteAsync(httpContext, ErrorProblems.Create(conflict));
            return true;
        }

        // The request could not be read or bound: the client's error, with the status ASP.NET Core chose.
        if (exception is BadHttpRequestException badRequest)
        {
            BadRequest(logger, httpContext.Request.Method, path, badRequest.StatusCode);
            await WriteAsync(httpContext, BadRequestProblem(badRequest.StatusCode));
            return true;
        }

        var errorId = ErrorId.New();
        httpContext.SetErrorId(errorId);

        // The middleware has cleared the endpoint by now; its feature keeps the one that failed.
        var endpoint = httpContext.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? httpContext.GetEndpoint();
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? path;

        using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId.Value }))
        {
            UnhandledException(logger, exception, httpContext.Request.Method, route ?? "/");
        }

        // The exception is not passed on: nothing about it goes into the answer. errorId and traceId are added by
        // the problem details customization (ObservabilityExtensions).
        await WriteAsync(httpContext, ErrorProblems.Create(PlatformErrorCodes.Unexpected.ToError()));
        return true;
    }

    /// <summary>
    /// EF Core's <c>DbUpdateConcurrencyException</c>, or a <c>DbUpdateException</c> over a unique-constraint violation
    /// (Oracle ORA-00001). Matched by type name: this building block does not reference EF Core.
    /// </summary>
    internal static Error? ConflictOf(Exception exception)
    {
        for (var type = exception.GetType(); type is not null; type = type.BaseType)
        {
            if (type.FullName == "Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException")
            {
                return PlatformErrorCodes.Concurrency.Conflict.ToError();
            }
        }

        if (exception.GetType().FullName == "Microsoft.EntityFrameworkCore.DbUpdateException"
            && exception.InnerException?.Message.Contains("ORA-00001", StringComparison.Ordinal) == true)
        {
            return PlatformErrorCodes.Record.Duplicate.ToError();
        }

        return null;
    }

    /// <summary>
    /// 400 <c>SYS-PLT-0009</c> and 413 <c>SYS-PLT-0011</c> from their definitions; any other status Kestrel gives (408,
    /// 431 …) keeps that status and gets its platform code from the status-code table.
    /// </summary>
    private static ProblemDetails BadRequestProblem(int status) => status switch
    {
        StatusCodes.Status400BadRequest => ErrorProblems.Create(PlatformErrorCodes.Request.Malformed.ToError()),
        StatusCodes.Status413PayloadTooLarge => ErrorProblems.Create(PlatformErrorCodes.Request.PayloadTooLarge.ToError()),
        _ => new ProblemDetails { Status = status },
    };

    private Task WriteAsync(HttpContext httpContext, ProblemDetails problem)
    {
        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        return problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem }).AsTask();
    }

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Lost a concurrent save for {Method} {Route}: 409 {Code}")]
    private static partial void LostRace(ILogger logger, string method, string route, string code);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Could not read the request {Method} {Route}: {Status}")]
    private static partial void BadRequest(ILogger logger, string method, string route, int status);

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Unhandled exception for {Method} {Route}")]
    private static partial void UnhandledException(ILogger logger, Exception exception, string method, string route);
}
