using BB.Jobs.Execution;
using Hangfire.States;

namespace BB.Jobs.History;

/// <summary>Hangfire's states → <see cref="JobRunState"/> (docs/plans/BACKGROUND-JOBS-PLAN.md §7 table).</summary>
public static class JobStateMapper
{
    /// <summary>
    /// The run state for a Hangfire state name; <paramref name="succeededResult"/> is the job's return value (a
    /// Succeeded run whose dispatcher returned <see cref="JobDispatcher.SkippedResult"/> is Skipped). Null for a
    /// state of no interest to the history (a custom state).
    /// </summary>
    public static JobRunState? Map(string? hangfireState, object? succeededResult = null) => hangfireState switch
    {
        HangfireStates.Scheduled => JobRunState.Scheduled,
        HangfireStates.Enqueued or HangfireStates.Awaiting => JobRunState.Queued,
        HangfireStates.Processing => JobRunState.Running,
        HangfireStates.Succeeded => IsSkipped(succeededResult) ? JobRunState.Skipped : JobRunState.Succeeded,
        HangfireStates.Failed => JobRunState.Failed,
        HangfireStates.Deleted => JobRunState.Cancelled,
        _ => null,
    };

    /// <summary>The run state for a state Hangfire is applying.</summary>
    public static JobRunState? Map(IState state) =>
        Map(state?.Name, state is SucceededState succeeded ? succeeded.Result : null);

    /// <summary>
    /// A skipped marker (lock held, or definition paused), as the dispatcher returns it or as Hangfire stores it (the
    /// JSON string in the state data).
    /// </summary>
    private static bool IsSkipped(object? result) => result is string text
        && (text is JobDispatcher.SkippedResult or JobDispatcher.PausedResult
            || text == "\"" + JobDispatcher.SkippedResult + "\"" || text == "\"" + JobDispatcher.PausedResult + "\"");
}

/// <summary>Hangfire's state names as constants (Hangfire's own <c>StateName</c> fields are not constants).</summary>
internal static class HangfireStates
{
    public const string Scheduled = "Scheduled";
    public const string Enqueued = "Enqueued";
    public const string Awaiting = "Awaiting";
    public const string Processing = "Processing";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Deleted = "Deleted";
}
