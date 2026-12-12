using System.Diagnostics;
using BB.Observability.Errors;
using Microsoft.Extensions.Logging;

namespace BB.Observability;

/// <summary>
/// One run of a background job (docs/plans/LOGGING-PLAN.md §7): a <b>new trace</b> (its own <see cref="Activity"/>, whatever
/// was current before) and a logger scope with <c>labels.job</c>, so every line of the run, and the audit records and
/// outbox messages it causes, share one <c>trace.id</c>. A failed run is logged once, at <c>Error</c>, with an
/// <see cref="ErrorId"/>:
/// <code>
/// using var run = BackgroundRun.Start(logger, "audit-retention");
/// try { ... }
/// catch (Exception ex) { run.Fail(ex, "it runs again at the next interval"); }
/// </code>
/// Dispose it at the end of the run: the activity stops and the previous one is current again.
/// </summary>
public sealed partial class BackgroundRun : IDisposable
{
    private readonly ILogger _logger;
    private readonly Activity _activity;
    private readonly Activity? _previous;
    private readonly IDisposable? _scope;
    private ErrorId? _failure;
    private bool _disposed;

    private BackgroundRun(ILogger logger, string job)
    {
        _logger = logger;
        Job = job;
        _previous = Activity.Current;

        // No parent: a run is not part of whatever happened to be current (host start-up, an earlier run).
        Activity.Current = null;
        _activity = new Activity(job);
        _activity.SetIdFormat(ActivityIdFormat.W3C);
        _activity.Start();

        _scope = logger.BeginScope(new Dictionary<string, object> { [LogFields.Job] = job });
    }

    /// <summary>The job's name, logged as <c>labels.job</c>.</summary>
    public string Job { get; }

    /// <summary>The run's own trace id (<c>trace.id</c> of its lines).</summary>
    public ActivityTraceId TraceId => _activity.TraceId;

    /// <summary>The error id of the failure, once <see cref="Fail"/> was called.</summary>
    public ErrorId? Failure => _failure;

    /// <summary>Starts a run of <paramref name="job"/> (kebab case: <c>audit-retention</c>, <c>outbox-publisher</c>).</summary>
    public static BackgroundRun Start(ILogger logger, string job)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        return new BackgroundRun(logger, job);
    }

    /// <summary>
    /// Logs the failed run once, at <c>Error</c>, with the exception and a new <c>error.id</c>:
    /// <c>Run of {job} failed; {NextStep}</c> (<c>{job}</c> is the same field as the scope's <c>labels.job</c>). A second call logs nothing and returns the same id.
    /// </summary>
    /// <param name="nextStep">What happens now, e.g. "it runs again at the next interval".</param>
    public ErrorId Fail(Exception exception, string nextStep)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (_failure is { } logged)
        {
            return logged;
        }

        var errorId = ErrorId.New();
        _failure = errorId;
        _activity.SetStatus(ActivityStatusCode.Error);
        using (_logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId.Value }))
        {
            RunFailed(_logger, exception, Job, nextStep);
        }

        return errorId;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scope?.Dispose();
        _activity.Stop();
        Activity.Current = _previous;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Run of {job} failed; {NextStep}")]
    private static partial void RunFailed(ILogger logger, Exception exception, string job, string nextStep);
}
