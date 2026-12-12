using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Workflow.Application.Cases;

public static class WorkflowMeasurements
{
    public static readonly Meter Meter = new("Company.Workflow");
    public static readonly Counter<long> CommandRetries = Meter.CreateCounter<long>("workflow.command.retries");
    public static readonly Counter<long> RefusedStarts = Meter.CreateCounter<long>("workflow.start.refused");
    public static readonly Counter<long> ExpiredMessages = Meter.CreateCounter<long>("workflow.messages.expired");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("workflow.trigger.duration", "s");

    public static IDisposable MeasureTrigger() => new Timer();

    private sealed class Timer : IDisposable
    {
        private readonly long _started = Stopwatch.GetTimestamp();
        public void Dispose() => Duration.Record(Stopwatch.GetElapsedTime(_started).TotalSeconds);
    }
}
