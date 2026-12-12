using System.Diagnostics;
using BB.Observability.Errors;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Observability.RequestLogging;

/// <summary>
/// One summary line per request when it ends (docs/plans/LOGGING-PLAN.md §5 item 4), through <see cref="ILogger"/> so
/// <c>Logging:LogLevel</c> filters it like any other line:
/// <c>HTTP GET /customers/{id} answered 200 in 4.1 ms</c>, with <c>http.request.method</c>, <c>url.path</c>,
/// <c>http.route</c>, <c>http.response.status_code</c>, <c>event.duration</c> (ns), <c>error.id</c> (when the
/// failure has one, docs/plans/LOGGING-PLAN.md §6) and, for a Problem Details answer, <c>error.code</c> (its most severe
/// code) and <c>error_codes</c> (all of them, comma-separated, when there are several; docs/plans/ERROR-HANDLING-PLAN.md
/// E5) as fields.
/// <list type="bullet">
/// <item><c>Information</c> below 500 (also 4xx and a request the client cancelled, 499); <c>Warning</c> for 5xx (L9).</item>
/// <item>Never the query string (on any route: sign-in and token routes carry codes and tokens in it), headers or bodies.</item>
/// <item>Nothing for paths under <see cref="RequestLoggingOptions.ExcludePaths"/> (health, OpenAPI, Swagger).</item>
/// </list>
/// </summary>
internal sealed partial class RequestLoggingMiddleware(
    RequestDelegate next,
    ILogger<RequestLoggingMiddleware> logger,
    IOptionsMonitor<ObservabilityOptions> options)
{
    internal const int ClientClosedRequest = 499;

    internal static readonly string[] DefaultExcludePaths = ["/health", "/openapi", "/swagger"];

    public async Task InvokeAsync(HttpContext context)
    {
        if (!ShouldLog(context.Request.Path, options.CurrentValue.RequestLogging))
        {
            await next(context);
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var failed = false;
        try
        {
            await next(context);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            Write(context, started, failed);
        }
    }

    internal static bool ShouldLog(PathString path, RequestLoggingOptions settings)
    {
        if (!settings.Enabled)
        {
            return false;
        }

        var excluded = settings.ExcludePaths.Count > 0 ? (IEnumerable<string>)settings.ExcludePaths : DefaultExcludePaths;
        // Prometheus reads /metrics every few seconds: never a request line, whatever the configuration says.
        return !path.StartsWithSegments(Metrics.PlatformMetrics.ScrapePath, StringComparison.OrdinalIgnoreCase)
            && !excluded.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private void Write(HttpContext context, long started, bool failed)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        var status = StatusCode(context, failed);
        var level = status >= StatusCodes.Status500InternalServerError ? LogLevel.Warning : LogLevel.Information;
        if (!logger.IsEnabled(level))
        {
            return;
        }

        var request = context.Request;
        // Path only (PathBase + Path), never QueryString.
        var path = (request.PathBase + request.Path).Value ?? "/";
        // After an exception the exception handler has cleared the endpoint; its feature keeps the one that failed.
        var endpoint = context.GetEndpoint() ?? context.Features.Get<IExceptionHandlerFeature>()?.Endpoint;
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText;

        var fields = new Dictionary<string, object>(9)
        {
            [LogFields.HttpRequestMethod] = request.Method,
            [LogFields.UrlPath] = path,
            [LogFields.HttpResponseStatusCode] = (long)status,
            [LogFields.EventDuration] = elapsed.Ticks * 100L,
        };
        if (route is not null)
        {
            fields[LogFields.HttpRoute] = route;
        }

        // The same id as the one Error line of this failure (L9), so "all errors" counts each failure once.
        if (context.GetErrorId() is { } errorId)
        {
            fields[LogFields.ErrorId] = errorId.Value;
        }

        // The codes of the problem answer (docs/plans/ERROR-HANDLING-PLAN.md E5): the most severe one as error.code, all
        // of them as error_codes when there are several.
        var codes = context.GetErrorCodes();
        if (codes.Count > 0)
        {
            fields[LogFields.ErrorCode] = codes[0];
            if (codes.Count > 1)
            {
                fields[LogFields.ErrorCodes] = string.Join(',', codes);
            }
        }

        using (logger.BeginScope(fields))
        {
            RequestFinished(logger, level, request.Method, route ?? path, status, Math.Round(elapsed.TotalMilliseconds, 1));
        }
    }

    private static int StatusCode(HttpContext context, bool failed)
    {
        if (context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
        {
            return ClientClosedRequest;
        }

        // An exception that got past the exception handler: the server answers 500 unless the response had started.
        return failed && !context.Response.HasStarted ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
    }

    [LoggerMessage(EventId = 1, EventName = "RequestFinished", Message = "HTTP {Method} {Route} answered {StatusCode} in {Elapsed} ms")]
    private static partial void RequestFinished(ILogger logger, LogLevel level, string method, string route, int statusCode, double elapsed);
}
