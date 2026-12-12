using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BB.Observability.Metrics;

/// <summary>
/// Failed answers by error code (docs/plans/ERROR-HANDLING-PLAN.md E5, docs/reference/METRICS.md):
/// <c>company_http_server_failures_total{error_code, http_response_status_code}</c>, one count per distinct code of every
/// Problem Details answer the service writes itself (a 4xx refusal or a 5xx failure). Web.Bff counts its own answers
/// only: a service's problem that it passes on is counted by that service.
/// <para>
/// A counter of its own rather than a code tag on <c>http.server.request.duration</c>: that histogram has a dozen buckets
/// per series, and a tag with one value per catalog code would multiply them for every route. Here a series is one
/// (code, status) pair; the codes are a closed list from the catalogs, so the label stays bounded. No route label, for the
/// same reason: the request line in Elasticsearch has the route, the code and the error id together.
/// </para>
/// </summary>
public static class FailureMetrics
{
    public const string MeterName = PlatformMetrics.MeterPrefix + "Http";

    /// <summary>The instrument; Prometheus shows it as <c>company_http_server_failures_total</c>.</summary>
    public const string InstrumentName = "company.http.server.failures";

    public const string CodeTag = "error.code";

    public const string StatusTag = "http.response.status_code";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Failures = Meter.CreateCounter<long>(
        InstrumentName, description: "Problem Details answers of this pod, once per distinct error code.");

    internal static void Record(IEnumerable<string> codes, int status)
    {
        foreach (var code in codes.Distinct(StringComparer.Ordinal))
        {
            Failures.Add(1, new TagList { { CodeTag, code }, { StatusTag, status } });
        }
    }
}
