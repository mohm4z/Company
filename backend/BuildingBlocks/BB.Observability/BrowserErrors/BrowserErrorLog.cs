using Serilog.Core;
using Serilog.Events;

namespace BB.Observability.BrowserErrors;

/// <summary>
/// The logger of forwarded browser errors (docs/plans/LOGGING-PLAN.md §10 "Browser errors", B5): a second Serilog logger in
/// Web.Bff with the same sinks as the service's own, but whose documents carry the frontend's service name
/// (<c>web-frontend</c>, data stream <c>logs-company.web_frontend-&lt;environment&gt;</c>) and the frontend's version.
/// One <c>Error</c> document per report: <c>Browser error Q4MZ-81RD (render) on /sales/customers/:id: …</c>.
/// <c>trace.id</c> is the report request's (the same as Web.Bff's request line of it) and <c>user.id</c> comes from
/// the request's token, through the same enrichers as every other line.
/// </summary>
internal sealed class BrowserErrorLog(Logger logger) : IBrowserErrorLog, IDisposable
{
    public const string ServiceName = "web-frontend";

    /// <summary><c>log.logger</c> of every document.</summary>
    public const string SourceContext = "browser";

    /// <summary>Used when the browser sent no version.</summary>
    public const string UnknownVersion = "unknown";

    // error_kind and route become labels.error_kind / labels.route; the id and message have their own ECS fields
    // (error.id, error.message), so their template copies are kept out of labels (EcsFormatting).
    private const string Template = "Browser error {" + LogFields.BrowserErrorId + "} ({" + LogFields.ErrorKind + "}) on {"
        + LogFields.Route + "}: {" + LogFields.BrowserErrorMessage + "}";

    public void Write(BrowserErrorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var message = string.IsNullOrEmpty(report.Message) ? "(no message)" : report.Message;
        var route = report.Route ?? report.UrlPath ?? "(unknown page)";
        if (!logger.BindMessageTemplate(Template, [report.ErrorId, report.Kind, route, message], out var template, out var bound))
        {
            return;
        }

        var properties = new List<LogEventProperty>(bound)
        {
            Property(Constants.SourceContextPropertyName, SourceContext),
            Property(LogFields.ServiceVersion, report.AppVersion ?? UnknownVersion),
            Property(LogFields.ErrorId, report.ErrorId),
            Property(LogFields.ErrorMessage, message),
        };
        AddIfPresent(properties, LogFields.ErrorType, report.Type);
        AddIfPresent(properties, LogFields.ErrorStackTrace, report.StackTrace);
        AddIfPresent(properties, LogFields.UrlPath, report.UrlPath);
        AddIfPresent(properties, LogFields.AppVersion, report.AppVersion);
        AddIfPresent(properties, LogFields.LastTraceId, report.LastTraceId);
        AddIfPresent(properties, LogFields.UserAgentOriginal, report.UserAgent);
        if (report.OccurredAt is { } occurredAt)
        {
            properties.Add(new LogEventProperty(LogFields.BrowserOccurredAt, new ScalarValue(occurredAt)));
        }

        logger.Write(new LogEvent(DateTimeOffset.Now, LogEventLevel.Error, exception: null, template, properties));
    }

    public void Dispose() => logger.Dispose();

    private static LogEventProperty Property(string name, string value) => new(name, new ScalarValue(value));

    private static void AddIfPresent(List<LogEventProperty> properties, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            properties.Add(Property(name, value));
        }
    }
}
