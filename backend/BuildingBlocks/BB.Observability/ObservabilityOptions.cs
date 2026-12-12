namespace BB.Observability;

/// <summary>The <c>Observability</c> section of appsettings (docs/plans/LOGGING-PLAN.md §5 "Configuration").</summary>
public sealed class ObservabilityOptions
{
    public const string SectionName = "Observability";

    public ConsoleLogOptions Console { get; set; } = new();

    public ElasticsearchLogOptions Elasticsearch { get; set; } = new();

    public RequestLoggingOptions RequestLogging { get; set; } = new();
}

public enum ConsoleLogFormat
{
    /// <summary>Readable one-line text (development).</summary>
    Text,

    /// <summary>One ECS JSON document per line (production: an Elastic Agent ships stdout).</summary>
    Ecs,
}

public sealed class ConsoleLogOptions
{
    public ConsoleLogFormat Format { get; set; } = ConsoleLogFormat.Text;
}

/// <summary>The direct Elasticsearch sink (development). Production writes ECS JSON to stdout instead (§9).</summary>
public sealed class ElasticsearchLogOptions
{
    public bool Enabled { get; set; }

    public List<string> Endpoints { get; set; } = [];

    /// <summary>The write-only account (<c>company-logs-writer</c>). Use either a user name and password or an API key.</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }

    public string? ApiKey { get; set; }

    /// <summary>Data stream namespace (<c>logs-company.&lt;service&gt;-&lt;namespace&gt;</c>). Empty: the environment name, lower case.</summary>
    public string? Namespace { get; set; }

    /// <summary>
    /// Log events held in memory while Elasticsearch is slow or down. When full, new events are dropped (never waited
    /// for) and the drop count is written to the console once a minute.
    /// </summary>
    public int BufferSize { get; set; } = 10_000;
}

public sealed class RequestLoggingOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Path prefixes (by segment) that get no request line: <c>/health</c> also covers <c>/health/ready</c>.</summary>
    public List<string> ExcludePaths { get; set; } = [];
}
