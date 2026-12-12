namespace BB.Jobs.History;

/// <summary>One state change of a run (JOB_RUN_EVENTS): the run's timeline and attempt history in the UI.</summary>
public sealed class JobRunEvent
{
    internal JobRunEvent(string runId, DateTime atUtc, JobRunState state, int attempt, string? reason, string? errorId)
    {
        RunId = runId;
        AtUtc = atUtc;
        State = state;
        Attempt = attempt;
        Reason = JobRun.Cut(reason, JobRunEventConfiguration.ReasonMaxLength);
        ErrorId = errorId;
    }

    /// <summary>Database identity: the order of the events of a run.</summary>
    public long Id { get; private set; }

    public string RunId { get; private set; }

    public DateTime AtUtc { get; private set; }

    public JobRunState State { get; private set; }

    /// <summary>The run's attempt when the change happened (0 before its first start).</summary>
    public int Attempt { get; private set; }

    /// <summary>Why: Hangfire's reason, or the safe message of a failed attempt.</summary>
    public string? Reason { get; private set; }

    /// <summary>Error id of the failed attempt that led to this state, if any.</summary>
    public string? ErrorId { get; private set; }

#pragma warning disable CS8618 // Used by EF Core only.
    private JobRunEvent()
    {
    }
#pragma warning restore CS8618
}
