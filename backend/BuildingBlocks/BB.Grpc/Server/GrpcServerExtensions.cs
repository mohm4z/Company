using BB.Security.ServiceCallers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace BB.Grpc.Server;

/// <summary>
/// A service that serves internal gRPC services (docs/plans/INTEGRATION-PLAN.md §5.2):
/// <code>
/// builder.AddPlatformGrpcServer();                                  // second Kestrel port, interceptors, drain
/// var app = builder.Build();
/// app.MapPlatformGrpcService&lt;SalesInternalService&gt;().RequireServiceCaller("sales.internal");
/// </code>
/// </summary>
public static class GrpcServerExtensions
{
    /// <summary>
    /// <list type="bullet">
    /// <item>A second Kestrel endpoint on <c>Grpc:Port</c> (8081 in containers), HTTP/2 only (h2c); the HTTP/1.1 port
    /// (<c>ASPNETCORE_HTTP_PORTS</c> / <c>urls</c>) keeps REST, health and metrics. Only gRPC requests are answered on
    /// the gRPC port, and gRPC services only there.</item>
    /// <item>Interceptors in this order: observability (labels, per-pod metrics), exception → status (<c>INTERNAL</c> +
    /// <c>error-id</c> trailer), validation (<c>INVALID_ARGUMENT</c>).</item>
    /// <item>Service tokens (<c>Authentication:ServiceAudience</c>) for <c>RequireServiceCaller(scope)</c>.</item>
    /// <item>Graceful shutdown: <c>Grpc:Shutdown:DrainDelay</c>, then GOAWAY and up to <c>CallsTimeout</c> for running calls.</item>
    /// <item>Development only: server reflection and <c>grpc.health.v1</c> for <c>grpcurl</c>.</item>
    /// </list>
    /// </summary>
    public static WebApplicationBuilder AddPlatformGrpcServer(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(GrpcServerOptions.SectionName).Get<GrpcServerOptions>() ?? new GrpcServerOptions();
        if (options.Port is <= 0 or > 65535)
        {
            throw new InvalidOperationException($"{GrpcServerOptions.SectionName}:Port must be a TCP port (8081 in containers).");
        }

        builder.Services.AddSingleton(options);
        builder.Services.AddGrpc(grpc =>
        {
            grpc.MaxReceiveMessageSize = options.MaxMessageSize;
            grpc.MaxSendMessageSize = options.MaxMessageSize;
            grpc.EnableDetailedErrors = false;
            // An unknown service gets UNIMPLEMENTED from routing's 404, not from a catch-all endpoint without a policy.
            grpc.IgnoreUnknownServices = true;
            grpc.Interceptors.Add<ServerObservabilityInterceptor>();
            grpc.Interceptors.Add<ServerExceptionInterceptor>();
            grpc.Interceptors.Add<ValidationInterceptor>();
        });
        if (builder.Environment.IsDevelopment())
        {
            builder.Services.AddGrpcReflection();
            builder.Services.AddGrpcHealthChecks();
        }

        builder.Services.AddServiceCallerAuthentication(builder.Configuration);

        AddGrpcEndpoint(builder, options);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, GrpcPortGuard>());
        builder.Services.AddHostedService<GrpcDrain>();
        builder.Services.Configure<HostOptions>(host =>
        {
            var needed = options.Shutdown.DrainDelay + options.Shutdown.CallsTimeout;
            if (host.ShutdownTimeout < needed)
            {
                host.ShutdownTimeout = needed;
            }
        });
        return builder;
    }

    /// <summary>
    /// Maps <typeparamref name="TService"/> on the gRPC port only (<c>RequireHost("*:{Grpc:Port}")</c>). Every service
    /// also needs <c>RequireServiceCaller(scope)</c> (or the attribute): <c>VerifyEveryEndpointRequiresAPermission()</c>
    /// stops the start otherwise. In Development the first call also maps reflection and the health service.
    /// </summary>
    public static GrpcServiceEndpointConventionBuilder MapPlatformGrpcService<TService>(this IEndpointRouteBuilder app)
        where TService : class
    {
        var options = app.ServiceProvider.GetRequiredService<GrpcServerOptions>();
        var host = GrpcHost(options);
        var environment = app.ServiceProvider.GetRequiredService<IHostEnvironment>();
        var tooling = app.ServiceProvider.GetRequiredService<GrpcToolingState>();
        if (environment.IsDevelopment() && tooling.TryMarkMapped())
        {
            // Local tools only (grpcurl): never in another environment, so they need no service token.
            app.MapGrpcReflectionService().RequireHost(host).AllowAnonymous();
            app.MapGrpcHealthChecksService().RequireHost(host).AllowAnonymous();
        }

        return app.MapGrpcService<TService>().RequireHost(host);
    }

    /// <summary>The host pattern of the gRPC port: <c>*:8081</c>.</summary>
    public static string GrpcHost(GrpcServerOptions options) => $"*:{options.Port}";

    private static void AddGrpcEndpoint(WebApplicationBuilder builder, GrpcServerOptions options)
    {
        builder.Services.TryAddSingleton<GrpcToolingState>();

        // Kestrel ignores urls / http_ports as soon as code adds an endpoint, so the configured ones are kept as URLs and
        // the gRPC port is added next to them; endpoint defaults then make only the gRPC port HTTP/2-only (h2c).
        var addresses = ConfiguredAddresses(builder.Configuration);
        var grpcAddress = builder.Environment.IsDevelopment() ? $"http://localhost:{options.Port}" : $"http://*:{options.Port}";
        builder.WebHost.UseUrls([.. addresses, grpcAddress]);
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureEndpointDefaults(listen =>
        {
            if (listen.IPEndPoint?.Port == options.Port)
            {
                listen.Protocols = HttpProtocols.Http2;
            }
        }));
    }

    /// <summary>The addresses Kestrel would bind without the gRPC port: <c>urls</c>, else <c>http_ports</c>/<c>https_ports</c>, else 5000.</summary>
    internal static IReadOnlyList<string> ConfiguredAddresses(IConfiguration configuration)
    {
        static IEnumerable<string> Split(string? value) =>
            (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var urls = Split(configuration[WebHostDefaults.ServerUrlsKey]).ToList();
        if (urls.Count > 0)
        {
            return urls;
        }

        var ports = Split(configuration[WebHostDefaults.HttpPortsKey]).Select(port => $"http://*:{port}")
            .Concat(Split(configuration[WebHostDefaults.HttpsPortsKey]).Select(port => $"https://*:{port}"))
            .ToList();
        return ports.Count > 0 ? ports : ["http://localhost:5000"];
    }
}

/// <summary>Reflection and health are mapped once, with the first gRPC service.</summary>
internal sealed class GrpcToolingState
{
    private int _mapped;

    public bool TryMarkMapped() => Interlocked.Exchange(ref _mapped, 1) == 0;
}
