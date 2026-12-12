using BB.Observability;
using BB.Observability.Errors;
using Web.Bff.Errors;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace Web.Bff.Routes;

/// <summary>
/// A service that cannot be reached through the gateway (docs/plans/LOGGING-PLAN.md §6): down, refused, timed out, or no
/// destination at all. YARP answers 502 / 504 / 503 with an empty body; this turns that into the one answer of an
/// unavailable dependency (Constitution 5.5: no 502 / 504): <c>503</c> with <c>INT-BFF-0005</c> (<c>Service.TimedOut</c>)
/// when YARP timed out, else <c>INT-BFF-0004</c> (<c>Service.Unavailable</c>), with the <c>errorId</c> and <c>traceId</c>,
/// and logs one <c>Error</c> with the proxy error, the exception and the destination.
/// <list type="bullet">
/// <item>A service that answered (even 5xx) is not a proxy error: its problem reaches the browser unchanged.</item>
/// <item>A request the browser cancelled is not an error (no id, no problem; the request line says 499).</item>
/// </list>
/// </summary>
internal sealed partial class ProxyErrorMiddleware(
    RequestDelegate next,
    IProblemDetailsService problemDetails,
    ILogger<ProxyErrorMiddleware> logger)
{
    /// <summary>Errors caused by the client (it went away, or sent a broken body), not by the service.</summary>
    private static readonly HashSet<ForwarderError> ClientErrors =
    [
        ForwarderError.RequestCanceled,
        ForwarderError.RequestBodyCanceled,
        ForwarderError.RequestBodyClient,
        ForwarderError.ResponseBodyCanceled,
        ForwarderError.ResponseBodyClient,
        ForwarderError.UpgradeRequestCanceled,
        ForwarderError.UpgradeRequestClient,
        ForwarderError.UpgradeResponseCanceled,
        ForwarderError.UpgradeResponseClient,
    ];

    public async Task InvokeAsync(HttpContext context)
    {
        await next(context);

        var failure = context.GetForwarderErrorFeature();
        if (failure is null || failure.Error == ForwarderError.None
            || ClientErrors.Contains(failure.Error) || context.RequestAborted.IsCancellationRequested)
        {
            return;
        }

        var errorId = ErrorId.New();
        context.SetErrorId(errorId);

        var proxy = context.GetReverseProxyFeature();
        var cluster = proxy.Cluster?.Config.ClusterId ?? proxy.Route.Config.ClusterId ?? "none";
        var destination = proxy.ProxiedDestination?.Model.Config.Address ?? "none";
        using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId.Value }))
        {
            // As text: an enum would be stored as a number (metadata.ProxyError: 1).
            ProxyFailed(logger, failure.Exception, failure.Error.ToString(), context.Request.Method, proxy.Route.Config.Match.Path ?? "/", cluster, destination);
        }

        // Failed while copying the service's answer: the status line has gone, only the log is left.
        if (context.Response.HasStarted)
        {
            return;
        }

        var error = ErrorOf(context.Response.StatusCode) with { ErrorId = errorId.Value };
        var problem = ErrorProblems.Create(error);
        context.Response.StatusCode = problem.Status!.Value;
        await problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
    }

    /// <summary>
    /// The code of a proxy failure from YARP's status: 504 (the service did not answer in time) is <c>Service.TimedOut</c>;
    /// 502 (refused, reset, unreadable answer) and 503 (no healthy destination) are <c>Service.Unavailable</c>.
    /// </summary>
    internal static BB.Domain.Error ErrorOf(int yarpStatus) => yarpStatus == StatusCodes.Status504GatewayTimeout
        ? BffErrorCodes.Service.TimedOut.ToError()
        : BffErrorCodes.Service.Unavailable.ToError();

    [LoggerMessage(EventId = 1, Level = LogLevel.Error,
        Message = "Proxy error {ProxyError} for {Method} {Route}: cluster {Cluster}, destination {Destination}")]
    private static partial void ProxyFailed(
        ILogger logger, Exception? exception, string proxyError, string method, string route, string cluster, string destination);
}

/// <summary>The gateway's reverse proxy: YARP's default pipeline with the proxy error handling in front of it.</summary>
public static class GatewayProxyExtensions
{
    public static ReverseProxyConventionBuilder MapGatewayProxy(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapReverseProxy(proxy =>
        {
            proxy.UseMiddleware<ProxyErrorMiddleware>();
            // What MapReverseProxy() adds by itself.
            proxy.UseSessionAffinity();
            proxy.UseLoadBalancing();
            proxy.UsePassiveHealthChecks();
        });
}
