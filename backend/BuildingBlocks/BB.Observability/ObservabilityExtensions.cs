using System.Diagnostics;
using BB.Observability.BrowserErrors;
using BB.Observability.Errors;
using BB.Observability.Logging;
using BB.Observability.Metrics;
using BB.Observability.RequestLogging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Serilog.Extensions.Logging;
using SerilogLoggerConfiguration = Serilog.LoggerConfiguration;

namespace BB.Observability;

/// <summary>
/// Technical logging and the error shape, the same in every service and in Web.Bff (docs/plans/LOGGING-PLAN.md §5):
/// <code>
/// builder.AddPlatformObservability("sales");   // logging provider, enrichers, default levels, problem details (ErrorProblems)
/// var app = builder.Build();
/// app.UsePlatformObservability();               // first middleware: request line, exception handler, status pages, /metrics
/// </code>
/// Code logs with <c>ILogger&lt;T&gt;</c> only; Serilog and the Elastic packages stay inside this building block.
/// </summary>
public static class ObservabilityExtensions
{
    /// <summary>
    /// Levels added when <c>Logging:LogLevel</c> does not name the category (§5 item 3). They are the lowest-priority
    /// configuration source, so appsettings and environment variables override them, and a reload still applies.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> DefaultLevels = new Dictionary<string, string>
    {
        // The request line replaces ASP.NET Core's per-request logs (which would also log query strings).
        ["Microsoft.AspNetCore"] = "Warning",
        ["Microsoft.EntityFrameworkCore"] = "Warning",
        ["System.Net.Http.HttpClient"] = "Warning",
        ["Yarp"] = "Warning",
        ["Microsoft.Hosting.Lifetime"] = "Information",
    };

    public static TBuilder AddPlatformObservability<TBuilder>(this TBuilder builder, string serviceName)
        where TBuilder : IHostApplicationBuilder =>
        builder.AddPlatformObservability(serviceName, configureLogger: null);

    /// <summary>Tests add a capturing sink through <paramref name="configureLogger"/>.</summary>
    internal static TBuilder AddPlatformObservability<TBuilder>(
        this TBuilder builder,
        string serviceName,
        Action<SerilogLoggerConfiguration>? configureLogger)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        builder.Configuration.Sources.Insert(0, new MemoryConfigurationSource
        {
            InitialData = DefaultLevels.Select(level => new KeyValuePair<string, string?>($"Logging:LogLevel:{level.Key}", level.Value)),
        });

        var section = builder.Configuration.GetSection(ObservabilityOptions.SectionName);
        var options = section.Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        var validator = new ObservabilityOptionsValidator();
        // The logger is built now, so invalid settings stop the service here, before anything else starts.
        var validation = validator.Validate(Options.DefaultName, options);
        if (validation.Failed)
        {
            throw new OptionsValidationException(ObservabilityOptions.SectionName, typeof(ObservabilityOptions), validation.Failures);
        }

        builder.Services.AddSingleton<IValidateOptions<ObservabilityOptions>>(validator);
        builder.Services.AddOptions<ObservabilityOptions>().Bind(section).ValidateOnStart();

        var service = ServiceInfo.From(serviceName, builder.Environment);
        var diagnostics = new ElasticsearchSinkDiagnostics();
        var logger = PlatformLoggerFactory.Create(options, service, new HttpContextAccessor(), diagnostics, configureLogger);

        builder.Services.AddSingleton(service);
        // Metrics for Prometheus (round-3 A-08): requests, runtime, Oracle pool, cache, outbox, Kafka lag.
        builder.Services.AddPlatformMetrics(service);
        // Disposed by the container on shutdown, after the logger: its last count is written then.
        builder.Services.AddSingleton(diagnostics);
        // For loggers made later with the same sinks (AddBrowserErrorLog).
        builder.Services.AddSingleton(new PlatformLoggerSetup(options, configureLogger));
        builder.Services.AddHttpContextAccessor();

        // Serilog is the only provider. Registered by hand, not with Serilog's AddSerilog(), which also adds a
        // provider-level Trace filter that would override Logging:LogLevel. Created by the container, so the container
        // disposes it on shutdown (dispose: true disposes the logger), which flushes the Elasticsearch buffer.
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILoggerProvider>(_ => new SerilogLoggerProvider(logger, dispose: true));

        // Every problem the service returns has at least one code (the platform code of its status when whoever wrote it
        // gave none: an empty 401 / 403 / 404 / 413 / 429 / 5xx of the pipeline gets its body from the status-code
        // pages), its details, the bare trace id, and the error id when the failure has one (500 from the exception
        // handler, 502 / 503 / 504 from Web.Bff's proxy). 4xx problems never have one (L8). Constitution 5.6.
        // Its codes go on the request line (error.code, error_codes) and into company.http.server.failures
        // (docs/plans/ERROR-HANDLING-PLAN.md E5).
        builder.Services.AddProblemDetails(problem => problem.CustomizeProblemDetails = context =>
        {
            var status = context.ProblemDetails.Status ?? context.HttpContext.Response.StatusCode;
            ErrorProblems.Complete(context.ProblemDetails, status);
            var codes = ErrorProblems.CodesOf(context.ProblemDetails);
            if (codes.Count > 0)
            {
                context.HttpContext.SetErrorCodes(codes);
                FailureMetrics.Record(codes, status);
            }

            if (context.HttpContext.GetErrorId() is { } errorId)
            {
                context.ProblemDetails.Extensions[ErrorProblems.ErrorIdMember] = errorId.Value;
            }

            context.ProblemDetails.Extensions["traceId"] = TraceId(context.HttpContext);
        });
        builder.Services.AddExceptionHandler<PlatformExceptionHandler>();

        return builder;
    }

    /// <summary>
    /// <see cref="IBrowserErrorLog"/> for Web.Bff's <c>/bff/client-errors</c> (docs/plans/LOGGING-PLAN.md §10 "Browser errors"):
    /// a second logger with the service's sinks and enrichers whose documents are <c>web-frontend</c>'s (data stream
    /// <c>logs-company.web_frontend-&lt;environment&gt;</c>). Call after <see cref="AddPlatformObservability{TBuilder}(TBuilder, string)"/>.
    /// </summary>
    public static TBuilder AddBrowserErrorLog<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        if (!builder.Services.Any(descriptor => descriptor.ServiceType == typeof(PlatformLoggerSetup)))
        {
            throw new InvalidOperationException("Call AddPlatformObservability(…) before AddBrowserErrorLog().");
        }

        // Created by the container (on the first report), so the container disposes it on shutdown, which flushes it.
        builder.Services.AddSingleton<IBrowserErrorLog>(provider =>
        {
            var setup = provider.GetRequiredService<PlatformLoggerSetup>();
            var frontend = provider.GetRequiredService<ServiceInfo>() with
            {
                Name = BrowserErrorLog.ServiceName,
                Version = BrowserErrorLog.UnknownVersion,
            };
            return new BrowserErrorLog(PlatformLoggerFactory.Create(
                setup.Options,
                frontend,
                provider.GetRequiredService<IHttpContextAccessor>(),
                provider.GetRequiredService<ElasticsearchSinkDiagnostics>(),
                setup.Configure));
        });
        return builder;
    }

    /// <summary>
    /// The first middleware of the pipeline: the request summary line around everything, then the exception handler
    /// and status code pages (problem details). Also writes the startup line and, on shutdown, the stopped line.
    /// </summary>
    public static WebApplication UsePlatformObservability(this WebApplication app)
    {
        var service = app.Services.GetRequiredService<ServiceInfo>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("BB.Observability");
        // Created with the logger; resolving it makes the container own (and dispose) it.
        app.Services.GetRequiredService<ElasticsearchSinkDiagnostics>();

        LifetimeLog.Starting(logger, service.Name, service.Version, service.Environment);
        app.Lifetime.ApplicationStopped.Register(() => LifetimeLog.Stopped(logger, service.Name));

        app.UseMiddleware<RequestLoggingMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UsePlatformMetrics();
        return app;
    }

    /// <summary>The bare 32-hex W3C trace id (not the full <c>00-…-…-01</c> value), the key that joins every log line.</summary>
    internal static string TraceId(HttpContext httpContext)
    {
        var activity = httpContext.Features.Get<IHttpActivityFeature>()?.Activity ?? Activity.Current;
        return activity is { IdFormat: ActivityIdFormat.W3C } ? activity.TraceId.ToHexString() : httpContext.TraceIdentifier;
    }
}

/// <summary>The validated options and the tests' extra sinks, kept to build further loggers with the same sinks.</summary>
internal sealed record PlatformLoggerSetup(ObservabilityOptions Options, Action<SerilogLoggerConfiguration>? Configure);

internal static partial class LifetimeLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Starting {Service} {Version} in {Environment}")]
    public static partial void Starting(Microsoft.Extensions.Logging.ILogger logger, string service, string version, string environment);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Stopped {Service}")]
    public static partial void Stopped(Microsoft.Extensions.Logging.ILogger logger, string service);
}
