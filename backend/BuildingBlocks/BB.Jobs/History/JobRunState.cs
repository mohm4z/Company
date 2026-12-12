using System.Text.Json.Serialization;

namespace BB.Jobs.History;

/// <summary>
/// The state of a run as the UI and the API see it (docs/plans/BACKGROUND-JOBS-PLAN.md §7 "Run identity and states"), mapped
/// from Hangfire's states by <see cref="JobStateMapper"/>. Stored by name in JOB_RUNS.STATE and JOB_RUN_EVENTS.STATE.
/// Serialized by name in the management API.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<JobRunState>))]
public enum JobRunState
{
    /// <summary>Waits for its time (run at, or a retry after a failure).</summary>
    Scheduled,

    /// <summary>Waits for a free worker.</summary>
    Queued,

    Running,

    Succeeded,

    /// <summary>Did not run: another run of the same definition held its lock (<c>AllowConcurrent = false</c>).</summary>
    Skipped,

    /// <summary>The last attempt failed and no retry is left; an operator may retry it.</summary>
    Failed,

    /// <summary>Deleted by an operator (or before it ever ran).</summary>
    Cancelled,
}

/// <summary>What created a run (JOB_RUNS.TRIGGER). Serialized by name in the management API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JobTrigger>))]
public enum JobTrigger
{
    /// <summary>The definition's cron schedule.</summary>
    Recurring,

    /// <summary>An operator's "run now".</summary>
    Manual,

    /// <summary>An operator's "run at" a later time.</summary>
    Scheduled,

    /// <summary>The service's API, through JOB_REQUESTS (D14, later).</summary>
    Requested,

    /// <summary>An operator's retry of a failed or cancelled run.</summary>
    Retry,
}
