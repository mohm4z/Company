using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Serilog.Core;
using Serilog.Events;

namespace BB.Observability.Logging;

/// <summary><c>service.name</c>, <c>service.version</c>, <c>service.environment</c> and <c>host.name</c> on every line.</summary>
internal sealed class ServiceEnricher(ServiceInfo service) : ILogEventEnricher
{
    private readonly LogEventProperty[] _properties =
    [
        new(LogFields.ServiceName, new ScalarValue(service.Name)),
        new(LogFields.ServiceVersion, new ScalarValue(service.Version)),
        new(LogFields.ServiceEnvironment, new ScalarValue(service.Environment)),
        new(LogFields.HostName, new ScalarValue(service.HostName)),
    ];

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var property in _properties)
        {
            logEvent.AddPropertyIfAbsent(property);
        }
    }
}

/// <summary><c>trace.id</c> and <c>span.id</c> from <see cref="Activity.Current"/> (W3C trace context).</summary>
internal sealed class TraceEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var activity = Activity.Current;
        if (activity is null || activity.IdFormat != ActivityIdFormat.W3C)
        {
            return;
        }

        logEvent.AddPropertyIfAbsent(new LogEventProperty(LogFields.TraceId, new ScalarValue(activity.TraceId.ToHexString())));
        logEvent.AddPropertyIfAbsent(new LogEventProperty(LogFields.SpanId, new ScalarValue(activity.SpanId.ToHexString())));
    }
}

/// <summary>
/// <c>user.id</c>: the <c>sub</c> claim of the signed-in user of the current request. Nothing for anonymous calls and
/// work outside a request. Never the user's name or email (docs/plans/LOGGING-PLAN.md §11).
/// </summary>
internal sealed class UserEnricher(IHttpContextAccessor accessor) : ILogEventEnricher
{
    internal const string SubjectClaim = "sub";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var user = accessor.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var subject = user.FindFirst(SubjectClaim)?.Value;
        if (!string.IsNullOrEmpty(subject))
        {
            logEvent.AddPropertyIfAbsent(new LogEventProperty(LogFields.UserId, new ScalarValue(subject)));
        }
    }
}
