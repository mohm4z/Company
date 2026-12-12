using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using BB.Jobs.Hosting;
using Hangfire;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Jobs.Metrics;

/// <summary>
/// The job instruments (docs/plans/BACKGROUND-JOBS-PLAN.md §12 "Metrics"), on the <c>Company.Jobs</c> meter that
/// BB.Observability exports (Prometheus names in brackets):
/// <list type="bullet">
/// <item><c>company.jobs.runs</c> [<c>company_jobs_runs_total</c>]: finished attempts per service, definition and
/// outcome (<c>succeeded</c>, <c>skipped</c>, <c>failed</c>, <c>timeout</c>, <c>cancelled</c>);</item>
/// <item><c>company.jobs.run.duration</c> [<c>company_jobs_run_duration_seconds</c>]: attempt duration per service and
/// definition;</item>
/// <item><c>company.jobs.queued</c>, <c>company.jobs.failed.current</c>, <c>company.jobs.servers</c>
/// [<c>company_jobs_queued</c>, <c>company_jobs_failed_current</c>, <c>company_jobs_servers</c>]: Hangfire's enqueued
/// jobs, jobs in Failed state and live servers of the service's schema, read by every pod every
/// <c>Jobs:Server:StatisticsInterval</c> (read with <c>max by (service)</c>).</item>
/// </list>
/// </summary>
public static class JobsMetrics
{
    public const string MeterName = "Company.Jobs";

    private static readonly Meter Meter = new(MeterName);
    private static readonly ConcurrentDictionary<string, (long Queued, long Failed, long Servers)> Statistics = new(StringComparer.Ordinal);

    private static readonly Counter<long> Runs = Meter.CreateCounter<long>(
        "company.jobs.runs", unit: "{run}", description: "Finished job attempts by outcome.");

    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
        "company.jobs.run.duration", unit: "s", description: "Duration of job attempts.");

    static JobsMetrics()
    {
        Meter.CreateObservableGauge(
            "company.jobs.queued",
            () => Statistics.Select(s => new Measurement<long>(s.Value.Queued, Service(s.Key))),
            unit: "{job}",
            description: "Jobs waiting in the service's queues.");
        Meter.CreateObservableGauge(
            "company.jobs.failed.current",
            () => Statistics.Select(s => new Measurement<long>(s.Value.Failed, Service(s.Key))),
            unit: "{job}",
            description: "Jobs in the Failed state now (no retry left).");
        Meter.CreateObservableGauge(
            "company.jobs.servers",
            () => Statistics.Select(s => new Measurement<long>(s.Value.Servers, Service(s.Key))),
            unit: "{server}",
            description: "Live Hangfire servers of the service.");
    }

    /// <summary>The <c>outcome</c> tag values of <c>company.jobs.runs</c>.</summary>
    public static class Outcomes
    {
        public const string Succeeded = "succeeded";
        public const string Skipped = "skipped";
        public const string Failed = "failed";
        public const string Timeout = "timeout";
        public const string Cancelled = "cancelled";
    }

    internal static void RecordRun(string service, string definition, string outcome, TimeSpan duration)
    {
        Runs.Add(1, Service(service), new KeyValuePair<string, object?>("definition", definition), new KeyValuePair<string, object?>("outcome", outcome));
        Duration.Record(duration.TotalSeconds, Service(service), new KeyValuePair<string, object?>("definition", definition));
    }

    internal static void RecordStatistics(string service, long queued, long failed, long servers) =>
        Statistics[service] = (queued, failed, servers);

    private static KeyValuePair<string, object?> Service(string service) => new("service", service);
}

/// <summary>Reads Hangfire's statistics for the gauges of <see cref="JobsMetrics"/> (one query batch per interval).</summary>
internal sealed partial class JobsStatisticsSampler(
    JobStorage storage,
    Definitions.JobDefinitionRegistry registry,
    IOptions<JobsOptions> options,
    ILogger<JobsStatisticsSampler> logger) : BackgroundService
{
    private bool _failing;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.Server.StatisticsInterval);
        do
        {
            Sample();
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    internal void Sample()
    {
        try
        {
            var statistics = storage.GetMonitoringApi().GetStatistics();
            JobsMetrics.RecordStatistics(registry.ServiceName, statistics.Enqueued, statistics.Failed, statistics.Servers);
            _failing = false;
        }
        catch (Exception ex)
        {
            // Oracle down: readiness reports it; warn once per outage, not every interval.
            if (!_failing)
            {
                StatisticsUnavailable(logger, ex);
            }

            _failing = true;
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not read the job statistics for the metrics; trying again at the next interval")]
    private static partial void StatisticsUnavailable(ILogger logger, Exception exception);
}
