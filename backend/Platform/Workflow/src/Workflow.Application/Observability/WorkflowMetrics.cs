using System.Diagnostics.Metrics;
using Workflow.Application.Models;
using Workflow.Domain.Cases;
using Workflow.Domain.Engine;

namespace Workflow.Application.Observability;

/// <summary>
/// The measures of the service, on the meter <c>Company.Workflow</c> that the platform exports with its own
/// (docs/METRICS.md). Counters and the histogram say what this pod did. Gauges say what waits in the database, as
/// the last sample of the backlog saw it: every pod reports the same value, so they are read with <c>max by</c>.
/// A green readiness probe says the pod can serve; these say whether work moves.
/// </summary>
public sealed class WorkflowMetrics : IDisposable
{
    public const string MeterName = "Company.Workflow";

    private readonly Meter _meter;
    private readonly TimeProvider _time;
    private readonly Counter<long> _started;
    private readonly Counter<long> _completed;
    private readonly Counter<long> _cancelled;
    private readonly Counter<long> _allocated;
    private readonly Counter<long> _overdue;
    private readonly Counter<long> _expired;
    private readonly Counter<long> _retries;
    private readonly Counter<long> _rounds;
    private readonly Histogram<double> _duration;
    private Backlog? _backlog;

    public WorkflowMetrics(IMeterFactory meters, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(meters);
        _time = time;
        _meter = meters.Create(MeterName);
        _started = _meter.CreateCounter<long>("company.workflow.cases.started", "{case}", "Cases started, by definition.");
        _completed = _meter.CreateCounter<long>("company.workflow.cases.completed", "{case}", "Cases completed, by definition.");
        _cancelled = _meter.CreateCounter<long>("company.workflow.cases.cancelled", "{case}", "Cases cancelled, by definition.");
        _allocated = _meter.CreateCounter<long>("company.workflow.tasks.allocated", "{task}", "Tasks a queue gave to a person, by definition and queue.");
        _overdue = _meter.CreateCounter<long>("company.workflow.tasks.overdue", "{task}", "Tasks that passed their due time, by definition.");
        _expired = _meter.CreateCounter<long>("company.workflow.messages.expired", "{message}", "Kept messages dropped because no case took them in time.");
        _retries = _meter.CreateCounter<long>("company.workflow.pipeline.retries", "{attempt}", "Commands run again because someone changed the case tree first.");
        _rounds = _meter.CreateCounter<long>("company.workflow.rounds.runs", "{run}", "Runs of a background round on this pod, by round and outcome (completed, partial, deferred, failed).");
        _duration = _meter.CreateHistogram<double>("company.workflow.trigger.duration", "s", "Time one command or fact took on a case, by outcome (applied, refused, failed).");

        _meter.CreateObservableGauge("company.workflow.timers.due", () => One(backlog => backlog.TimersDue), "{timer}", "Timers whose time has come and that are not fired yet.");
        _meter.CreateObservableGauge(
            "company.workflow.timers.oldest_due_age",
            () => _backlog is { } backlog ? [new Measurement<double>(Age(backlog.OldestTimerDueAt))] : Array.Empty<Measurement<double>>(),
            "s",
            "Timer lag: how long the oldest due timer has waited (0 when none).");
        _meter.CreateObservableGauge("company.workflow.timers.failed", () => One(backlog => backlog.TimersFailed), "{timer}", "Timers that failed too often and wait for an operator.");
        _meter.CreateObservableGauge(
            "company.workflow.jobs.open",
            () => Each(backlog => backlog.Jobs.Select(job => new Measurement<long>(job.Open, Tag("job_type", job.JobType)))),
            "{job}",
            "Open jobs, by type.");
        _meter.CreateObservableGauge(
            "company.workflow.jobs.oldest_age",
            () => Ages(backlog => backlog.Jobs.Select(job => new Measurement<double>(Age(job.OldestCreatedAt), Tag("job_type", job.JobType)))),
            "s",
            "Age of the oldest open job, by type.");
        _meter.CreateObservableGauge(
            "company.workflow.tasks.waiting",
            () => Each(backlog => backlog.Queues.Select(queue => new Measurement<long>(queue.Waiting, Tag("definition", queue.DefinitionKey), Tag("queue", queue.QueueCode)))),
            "{task}",
            "Tasks of a queue that nobody holds, by definition and queue.");
        _meter.CreateObservableGauge(
            "company.workflow.tasks.oldest_waiting_age",
            () => Ages(backlog => backlog.Queues.Select(queue => new Measurement<double>(Age(queue.OldestCreatedAt), Tag("definition", queue.DefinitionKey), Tag("queue", queue.QueueCode)))),
            "s",
            "Task wait: age of the oldest task of a queue that nobody holds, by definition and queue.");
        _meter.CreateObservableGauge("company.workflow.tasks.overdue_open", () => One(backlog => backlog.TasksOverdue), "{task}", "Open tasks past their due time.");
        _meter.CreateObservableGauge(
            "company.workflow.incidents.open",
            () => Each(backlog => backlog.Incidents.Select(incident => new Measurement<long>(incident.Open, Tag("kind", incident.Kind)))),
            "{incident}",
            "Open incidents, by kind.");
        _meter.CreateObservableGauge("company.workflow.messages.kept", () => One(backlog => backlog.KeptMessages), "{message}", "Messages kept for a case that has not taken them yet.");
        _meter.CreateObservableGauge(
            "company.workflow.backlog.sample_age",
            () => _backlog is { } backlog ? [new Measurement<double>(Age(backlog.At))] : Array.Empty<Measurement<double>>(),
            "s",
            "How old the sample behind the gauges is: it grows when this pod cannot read the backlog.");
    }

    /// <summary>The backlog as this pod last read it; the gauges answer from it.</summary>
    public void Record(Backlog backlog) => Volatile.Write(ref _backlog, backlog);

    /// <summary>Counts what a saved command did: the cases it started and ended, the tasks a queue gave out, the tasks that became overdue.</summary>
    public void Applied(CaseWork work)
    {
        ArgumentNullException.ThrowIfNull(work);
        foreach (var member in work.Root.Tree())
        {
            var definition = Tag("definition", member.Case.DefinitionKey);
            foreach (var fact in member.Facts)
            {
                switch (fact.Kind)
                {
                    case FactKind.CaseStarted:
                        _started.Add(1, definition);
                        break;
                    case FactKind.CaseCompleted:
                        _completed.Add(1, definition);
                        break;
                    case FactKind.CaseCancelled:
                        _cancelled.Add(1, definition);
                        break;
                    case FactKind.TaskOverdue:
                        _overdue.Add(1, definition);
                        break;
                    case FactKind.TaskAssigned when fact.Task is { QueueCode: { } queue } && fact.Cause is "Distributed" or "Allocated" or "Retained":
                        _allocated.Add(1, definition, Tag("queue", queue));
                        break;
                }
            }
        }
    }

    /// <summary>One command or fact on a case: how long it took and how it ended (applied, refused, failed).</summary>
    public void Trigger(TimeSpan elapsed, string outcome) => _duration.Record(elapsed.TotalSeconds, Tag("outcome", outcome));

    /// <summary>A command lost a race for its case tree and runs again.</summary>
    public void Retried() => _retries.Add(1);

    /// <summary>One run of a background round on this pod: completed, partial, deferred or failed.</summary>
    public void Round(string round, string outcome) => _rounds.Add(1, Tag("round", round), Tag("outcome", outcome));

    /// <summary>Kept messages that were dropped because their time ran out.</summary>
    public void Expired(int messages)
    {
        if (messages > 0)
        {
            _expired.Add(messages);
        }
    }

    public void Dispose() => _meter.Dispose();

    private static KeyValuePair<string, object?> Tag(string name, string value) => new(name, value);

    private double Age(DateTime? since) => since is { } moment ? Math.Max(0, (_time.GetUtcNow().UtcDateTime - moment).TotalSeconds) : 0;

    private IEnumerable<Measurement<long>> One(Func<Backlog, int> value) =>
        _backlog is { } backlog ? [new Measurement<long>(value(backlog))] : [];

    private IEnumerable<Measurement<long>> Each(Func<Backlog, IEnumerable<Measurement<long>>> values) =>
        _backlog is { } backlog ? values(backlog) : [];

    private IEnumerable<Measurement<double>> Ages(Func<Backlog, IEnumerable<Measurement<double>>> values) =>
        _backlog is { } backlog ? values(backlog) : [];
}
