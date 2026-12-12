using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Elastic.Channels;
using Elastic.CommonSchema.Serilog;
using Elastic.Ingest.Elasticsearch;
using Elastic.Ingest.Elasticsearch.DataStreams;
using Elastic.Serilog.Sinks;
using Elastic.Transport;
using Microsoft.AspNetCore.Http;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;

namespace BB.Observability.Logging;

/// <summary>Builds the one Serilog logger of a service from <see cref="ObservabilityOptions"/> (docs/plans/LOGGING-PLAN.md §5).</summary>
internal static partial class PlatformLoggerFactory
{
    private const string TextTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    private static int _selfLogEnabled;

    public static Logger Create(
        ObservabilityOptions options,
        ServiceInfo service,
        IHttpContextAccessor httpContextAccessor,
        ElasticsearchSinkDiagnostics diagnostics,
        Action<LoggerConfiguration>? configure = null)
    {
        // Serilog's own problems (and the sink's drop counts) go to stderr. Global, so enabled once per process.
        if (Interlocked.Exchange(ref _selfLogEnabled, 1) == 0)
        {
            var error = TextWriter.Synchronized(Console.Error);
            SelfLog.Enable(message =>
            {
                if (!IsCountedSinkFailure(message))
                {
                    error.WriteLine(message);
                    error.Flush();
                }
            });
        }

        // Filtering is Logging:LogLevel's job (Microsoft.Extensions.Logging, before Serilog), so Serilog takes everything.
        var configuration = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Enrich.With(new ServiceEnricher(service), new TraceEnricher(), new UserEnricher(httpContextAccessor));

        if (options.Console.Format == ConsoleLogFormat.Ecs)
        {
            configuration.WriteTo.Console(new EcsTextFormatter<PlatformLogDocument>(EcsFormatting.Configuration()));
        }
        else
        {
            configuration.WriteTo.Console(outputTemplate: TextTemplate, formatProvider: CultureInfo.InvariantCulture);
        }

        if (options.Elasticsearch.Enabled)
        {
            AddElasticsearch(configuration, options.Elasticsearch, service, diagnostics);
        }

        configure?.Invoke(configuration);
        return configuration.CreateLogger();
    }

    /// <summary>
    /// The Elasticsearch sink writes a line of its own for every lost batch and every dropped event (two lines a second
    /// under load with Elasticsearch down). Both are counted by <see cref="ElasticsearchSinkDiagnostics"/>, which writes
    /// one summary a minute instead, so they are kept off the console.
    /// </summary>
    internal static bool IsCountedSinkFailure(string message) =>
        message.Contains("Failure to export events over to Elasticsearch", StringComparison.Ordinal)
        || message.Contains("Failure to push event over the channel", StringComparison.Ordinal);

    /// <summary><c>logs-company.&lt;service&gt;-&lt;namespace&gt;</c>; a hyphen is not allowed inside the data set or namespace.</summary>
    internal static DataStreamName DataStream(ServiceInfo service, ElasticsearchLogOptions options)
    {
        var @namespace = string.IsNullOrWhiteSpace(options.Namespace) ? service.Environment : options.Namespace;
        return new DataStreamName("logs", "company." + DataStreamPart(service.Name), DataStreamPart(@namespace));
    }

    private static string DataStreamPart(string value) => InvalidDataStreamCharacters().Replace(value.Trim().ToLowerInvariant(), "_");

    [GeneratedRegex("[^a-z0-9_.]")]
    private static partial Regex InvalidDataStreamCharacters();

    private static void AddElasticsearch(
        LoggerConfiguration configuration,
        ElasticsearchLogOptions options,
        ServiceInfo service,
        ElasticsearchSinkDiagnostics diagnostics)
    {
        var nodes = options.Endpoints.Select(endpoint => new Uri(endpoint)).ToList();

        configuration.WriteTo.Elasticsearch<PlatformLogDocument>(
            nodes,
            sink =>
            {
                sink.DataStream = DataStream(service, options);
                // The index template belongs to the setup job (§8): the writer account may only create documents.
                sink.BootstrapMethod = BootstrapMethod.None;
                sink.TextFormatting = EcsFormatting.Configuration();
                sink.ConfigureChannel = channel =>
                {
                    channel.BufferOptions = new BufferOptions
                    {
                        InboundBufferMaxSize = options.BufferSize,
                        // Never wait for Elasticsearch: when the buffer is full, the new event is dropped and counted.
                        BoundedChannelFullMode = BoundedChannelFullMode.DropWrite,
                        OutboundBufferMaxSize = 500,
                        OutboundBufferMaxLifetime = TimeSpan.FromSeconds(2),
                        ExportMaxRetries = 1,
                    };
                    channel.BufferItemDropped = _ => diagnostics.OnDropped();
                    channel.PublishToInboundChannelFailureCallback = diagnostics.OnDropped;
                    // Called once per attempt (a batch is tried 1 + ExportMaxRetries times): keeps the reason only.
                    channel.ExportResponseCallback = (response, _) =>
                    {
                        if (!response.ApiCallDetails.HasSuccessfulStatusCode)
                        {
                            diagnostics.OnAttemptFailed(response.ApiCallDetails.HttpStatusCode is { } status
                                ? $"HTTP {status} from Elasticsearch"
                                : response.ApiCallDetails.OriginalException?.Message ?? "no answer from Elasticsearch");
                        }
                    };
                    // Called once when a batch is given up after its last attempt: counts the batch and its events.
                    channel.ExportMaxRetriesCallback = events => diagnostics.OnBatchLost(events.Count);
                    // The export itself threw (not a failed answer): the batch is lost, its size unknown.
                    channel.ExportExceptionCallback = exception => diagnostics.OnBatchLost(0, exception.Message);
                    // Documents Elasticsearch refused one by one (mapping conflict, missing privilege) in a 200 answer.
                    channel.ServerRejectionCallback = rejected =>
                    {
                        foreach (var (_, item) in rejected)
                        {
                            diagnostics.OnRejected($"document rejected ({item.Status}): {item.Error?.Type} {item.Error?.Reason}");
                        }
                    };
                };
            },
            transport =>
            {
                transport.Authentication(string.IsNullOrWhiteSpace(options.ApiKey)
                    ? new BasicAuthentication(options.Username!, options.Password!)
                    : new ApiKey(options.ApiKey));
                transport.RequestTimeout(TimeSpan.FromSeconds(10));
                // No ping (HEAD /) before the first request: it needs the cluster privilege "monitor", and the writer
                // account may only create documents (§11).
                transport.DisablePing();
            });
    }
}
