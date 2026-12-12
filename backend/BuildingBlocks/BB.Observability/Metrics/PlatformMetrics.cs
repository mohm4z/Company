using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace BB.Observability.Metrics;

/// <summary>
/// Metrics (round-3 A-08, docs/reference/METRICS.md): OpenTelemetry, read by Prometheus at <see cref="ScrapePath"/>. Every service
/// and Web.Bff get them through <c>AddPlatformObservability</c> / <c>UsePlatformObservability</c>:
/// <list type="bullet">
/// <item>requests: rate, latency and errors per route (ASP.NET Core's <c>http.server.request.duration</c>);</item>
/// <item>calls to other services (<c>http.client.request.duration</c>) and the .NET runtime (<c>dotnet.*</c>);</item>
/// <item>the Oracle connection pool (ODP.NET's <c>odp.*</c>, switched on by BB.Infrastructure);</item>
/// <item>cache hits and misses (FusionCache's <c>fusioncache.*</c>);</item>
/// <item>the platform's own instruments on meters named <c>Company.*</c>: outbox backlog, Kafka consumer lag
/// (BB.Messaging), permission-cache age (Platform.Authorization.Client).</item>
/// </list>
/// </summary>
public static class PlatformMetrics
{
    /// <summary>
    /// Answered only to direct requests (Prometheus inside the cluster). A request that came through the ingress or
    /// Web.Bff's proxy carries forwarding headers and gets 404: neither Web.Bff's own metrics nor a service's
    /// (<c>/api/&lt;service&gt;/metrics</c>) are reachable from outside.
    /// </summary>
    public const string ScrapePath = "/metrics";

    private static readonly string[] ForwardingHeaders = ["X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "Forwarded", "X-Original-For"];

    /// <summary>Prefix of the platform's own meters: <c>Company.Messaging</c>, <c>Company.Authorization.Client</c>, …</summary>
    public const string MeterPrefix = "Company.";

    internal static readonly string[] Meters =
    [
        MeterPrefix + "*",
        "Microsoft.AspNetCore.Hosting",
        "Microsoft.AspNetCore.Server.Kestrel",
        "Microsoft.AspNetCore.Diagnostics",
        "System.Net.Http",
        "System.Runtime",
        "Oracle.ManagedDataAccess.Core",
        "ZiggyCreatures.Caching.Fusion",
    ];

    internal static void AddPlatformMetrics(this IServiceCollection services, ServiceInfo service)
    {
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(service.Name, serviceVersion: service.Version, serviceInstanceId: Environment.MachineName)
                .AddAttributes([new KeyValuePair<string, object>("deployment.environment.name", service.Environment)]))
            .WithMetrics(metrics => metrics
                .AddMeter(Meters)
                // ODP.NET tags each pool measurement with "Instance": the process and "User Id=…;Data Source=…". Keep no
                // tags: a service has one pool, and the database user and host stay out of the metrics.
                .AddView("odp.*", new MetricStreamConfiguration { TagKeys = [] })
                .AddPrometheusExporter());
    }

    /// <summary>
    /// <see cref="ScrapePath"/> as a branch before routing and authentication (Prometheus reads it without a token), for
    /// direct requests only; anything else goes on down the pipeline (404).
    /// </summary>
    internal static IApplicationBuilder UsePlatformMetrics(this IApplicationBuilder app) =>
        app.UseOpenTelemetryPrometheusScrapingEndpoint(context => IsScrape(context.Request));

    internal static bool IsScrape(HttpRequest request) =>
        request.Path.Equals(ScrapePath, StringComparison.OrdinalIgnoreCase)
        && !ForwardingHeaders.Any(request.Headers.ContainsKey);
}
