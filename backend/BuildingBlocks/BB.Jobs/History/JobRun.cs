namespace BB.Jobs.History;

/// <summary>
/// One run of a job (JOB_RUNS, docs/plans/BACKGROUND-JOBS-PLAN.md §7 "Tables"): created at the run's first state and updated
/// by <see cref="JobHistoryStateFilter"/> on every state change and by <c>JobContext</c> for progress. The run id is the
/// Hangfire job id; retries and requeues keep it (and the operation id).
/// </summary>
public sealed class JobRun
{
    private JobRun(string runId, string definitionId, JobTrigger trigger, Guid operationId, string? inputJson, string? requestedBy, DateTime createdAtUtc)
    {
        RunId = runId;
        DefinitionId = definitionId;
        Trigger = trigger;
        OperationId = operationId;
        InputJson = inputJson;
        RequestedBy = requestedBy;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    /// <summary>The Hangfire job id (a number, as a string). Unique per service only: the UI uses (service, run id).</summary>
    public string RunId { get; private set; }

    public string DefinitionId { get; private set; }

    public JobTrigger Trigger { get; private set; }

    public JobRunState State { get; private set; }

    /// <summary>Created with the run, kept across retries and requeues: the idempotency key of the run's business effects.</summary>
    public Guid OperationId { get; private set; }

    /// <summary>The input as JSON (at most <see cref="JobRunConfiguration.InputJsonMaxLength"/> characters, never secrets).</summary>
    public string? InputJson { get; private set; }

    /// <summary>The operator who asked for the run; null for schedules.</summary>
    public string? RequestedBy { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When a scheduled run (run at, or a retry) is due.</summary>
    public DateTime? ScheduledForUtc { get; private set; }

    /// <summary>Start of the latest attempt.</summary>
    public DateTime? StartedAtUtc { get; private set; }

    /// <summary>When the run reached Succeeded, Skipped, Failed or Cancelled; cleared when it runs again.</summary>
    public DateTime? FinishedAtUtc { get; private set; }

    /// <summary>Attempts started so far (1 for the first); retries and requeues add one each.</summary>
    public int Attempt { get; private set; }

    /// <summary>The Hangfire server (pod) of the latest attempt.</summary>
    public string? ServerName { get; private set; }

    public string? ProgressStep { get; private set; }

    public long? ProgressDone { get; private set; }

    /// <summary>Null when the job does not know its total (the UI shows a counter instead of a bar).</summary>
    public long? ProgressTotal { get; private set; }

    public DateTime? ProgressAtUtc { get; private set; }

    /// <summary>Error id of the latest failure (<c>XXXX-XXXX</c>, the key to the logs); cleared when the run succeeds.</summary>
    public string? ErrorId { get; private set; }

    /// <summary>A message safe to show: never a stack trace, never an arbitrary exception text.</summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>
    /// Error code of the latest failure (docs/plans/ERROR-HANDLING-PLAN.md §7): the use case's code when the job failed with
    /// a failed result, <c>SYS-PLT-0001</c> for an unexpected one; cleared when the run succeeds.
    /// </summary>
    public string? ErrorCode { get; private set; }

    /// <summary>W3C trace id of the latest attempt (its <c>BackgroundRun</c>).</summary>
    public string? TraceId { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    internal static JobRun Create(JobStateChange change) => new(
        change.RunId,
        change.DefinitionId,
        change.Trigger,
        change.OperationId,
        Cut(change.InputJson, JobRunConfiguration.InputJsonMaxLength),
        Cut(change.RequestedBy, JobRunConfiguration.RequestedByMaxLength),
        change.CreatedAtUtc);

    /// <summary>Applies a state change of the run (one JOB_RUN_EVENTS row is written next to it).</summary>
    internal void Apply(JobStateChange change, DateTime nowUtc)
    {
        State = change.State;
        UpdatedAtUtc = nowUtc;
        if (change.Attempt is { } attempt)
        {
            Attempt = attempt;
        }

        switch (change.State)
        {
            case JobRunState.Scheduled:
                ScheduledForUtc = change.ScheduledForUtc ?? ScheduledForUtc;
                FinishedAtUtc = null;
                break;
            case JobRunState.Queued:
                FinishedAtUtc = null;
                break;
            case JobRunState.Running:
                StartedAtUtc = change.AtUtc;
                ServerName = Cut(change.ServerName, JobRunConfiguration.ServerNameMaxLength);
                FinishedAtUtc = null;
                break;
            case JobRunState.Succeeded or JobRunState.Skipped:
                FinishedAtUtc = change.AtUtc;
                ErrorId = null;
                ErrorMessage = null;
                ErrorCode = null;
                break;
            case JobRunState.Failed or JobRunState.Cancelled:
                FinishedAtUtc = change.AtUtc;
                break;
        }

        // A failed attempt: the final Failed state, or the Scheduled state of an automatic retry.
        if (change.ErrorMessage is not null)
        {
            ErrorId = change.ErrorId;
            ErrorMessage = Cut(change.ErrorMessage, JobRunConfiguration.ErrorMessageMaxLength);
            ErrorCode = Cut(change.ErrorCode, JobRunConfiguration.ErrorCodeMaxLength);
        }
    }

    /// <summary>
    /// Brings the run to the state Hangfire committed (<see cref="JobHistoryReconciler"/>): the latest committed state,
    /// the attempt count of Hangfire's <c>Jobs.Attempt</c> parameter (never counted up here), and the start and server
    /// of the latest committed attempt.
    /// </summary>
    internal void Repair(JobStateChange current, int attempt, DateTime? startedAtUtc, string? serverName, DateTime nowUtc)
    {
        Apply(current with { Attempt = attempt }, nowUtc);
        StartedAtUtc = startedAtUtc;
        ServerName = Cut(serverName, JobRunConfiguration.ServerNameMaxLength);
    }

    internal static bool IsFinished(JobRunState state) =>
        state is JobRunState.Succeeded or JobRunState.Skipped or JobRunState.Failed or JobRunState.Cancelled;

    internal static string? Cut(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;

#pragma warning disable CS8618 // Used by EF Core only.
    private JobRun()
    {
    }
#pragma warning restore CS8618
}
