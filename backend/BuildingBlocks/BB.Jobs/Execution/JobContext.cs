using BB.Jobs.History;

namespace BB.Jobs.Execution;

/// <summary>
/// What a running job knows about its run (docs/plans/BACKGROUND-JOBS-PLAN.md §5 <c>Execution/</c>, §7 "Progress"), and how
/// it reports progress:
/// <code>
/// await context.ReportProgressAsync("outbox", done: 4000, total: 12000, cancellationToken: ct);
/// </code>
/// Progress is written to JOB_RUNS at most every <c>Jobs:History:ProgressInterval</c> (2 s); the last report is
/// always written when the run ends. Pass <c>flush: true</c> after a batch whose count must be visible at once.
/// </summary>
public sealed class JobContext
{
    private readonly Func<JobProgress, CancellationToken, Task>? _write;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _interval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _lastWrite = DateTimeOffset.MinValue;
    private JobProgress? _pending;

    internal JobContext(
        string serviceName,
        string runId,
        string definitionId,
        JobTrigger trigger,
        int attempt,
        Guid operationId,
        string? requestedBy,
        TimeProvider timeProvider,
        TimeSpan progressInterval,
        Func<JobProgress, CancellationToken, Task>? write,
        CancellationToken cancellationToken)
    {
        ServiceName = serviceName;
        RunId = runId;
        DefinitionId = definitionId;
        Trigger = trigger;
        Attempt = attempt;
        OperationId = operationId;
        RequestedBy = requestedBy;
        CancellationToken = cancellationToken;
        _timeProvider = timeProvider;
        _interval = progressInterval;
        _write = write;
    }

    /// <summary>The worker's service (<c>sales</c>).</summary>
    public string ServiceName { get; }

    /// <summary>The run id (the Hangfire job id); with <see cref="ServiceName"/> it names the run in the UI.</summary>
    public string RunId { get; }

    public string DefinitionId { get; }

    public JobTrigger Trigger { get; }

    /// <summary>This attempt, from 1; automatic retries and operator retries add one each.</summary>
    public int Attempt { get; }

    /// <summary>
    /// Created with the run and kept across retries and requeues: the idempotency key for business effects that must
    /// happen exactly once.
    /// </summary>
    public Guid OperationId { get; }

    /// <summary>The operator who asked for the run; null for schedules. The job's writes are attributed to <c>job:&lt;definitionId&gt;</c>.</summary>
    public string? RequestedBy { get; }

    /// <summary>Cancelled on timeout, operator cancel or server stop (the same token as the job's parameter).</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>The latest progress reported, written or not.</summary>
    public JobProgress? LastProgress { get; private set; }

    /// <summary>
    /// A context outside a Hangfire run, for tests of a job and for calling a job directly: progress is kept in
    /// <see cref="LastProgress"/> only.
    /// </summary>
    public static JobContext Detached(string definitionId, CancellationToken cancellationToken = default, TimeProvider? timeProvider = null)
    {
        var service = definitionId.Split('.')[0];
        return new JobContext(service, "detached", definitionId, JobTrigger.Manual, 1, Guid.NewGuid(), null,
            timeProvider ?? TimeProvider.System, TimeSpan.Zero, null, cancellationToken);
    }

    /// <summary>Reports progress; written now when the last write is older than the interval (or <paramref name="flush"/>), else at the next report or the end.</summary>
    /// <param name="step">What the job is doing now (at most 100 characters), optional.</param>
    /// <param name="done">Items done so far.</param>
    /// <param name="total">All items, when known: the UI shows a bar, otherwise a counter.</param>
    /// <param name="flush">Write now, whatever the interval.</param>
    public async Task ReportProgressAsync(string? step, long done, long? total = null, bool flush = false, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(done);
        var now = _timeProvider.GetUtcNow();
        var progress = new JobProgress(step, done, total, now.UtcDateTime);
        LastProgress = progress;
        if (_write is null)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!flush && now - _lastWrite < _interval)
            {
                _pending = progress;
                return;
            }

            _pending = null;
            _lastWrite = now;
            await _write(progress, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Writes a report that the interval held back (called by the dispatcher when the run ends).</summary>
    internal async Task FlushProgressAsync(CancellationToken cancellationToken)
    {
        if (_write is null)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_pending is { } pending)
            {
                _pending = null;
                _lastWrite = _timeProvider.GetUtcNow();
                await _write(pending, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
