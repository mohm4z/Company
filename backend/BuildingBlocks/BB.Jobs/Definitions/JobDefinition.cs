using System.Text.Json.Serialization;

namespace BB.Jobs.Definitions;

/// <summary>
/// What a job is (docs/plans/BACKGROUND-JOBS-PLAN.md §7 "Definition", D8): a stable id, names for the UI and default
/// settings. The UI and the management API speak in definitions, never in Hangfire method names. A service keeps its
/// definitions as constants (<c>SalesJobs.PurgeMessages</c>) and registers each with its job class through
/// <see cref="JobsBuilder.Add{TJob, TInput}"/>.
/// </summary>
public sealed record JobDefinition
{
    /// <summary>Queue of ordinary jobs.</summary>
    public const string DefaultQueue = "default";

    /// <summary>Reserved for jobs that must not wait behind ordinary ones; every worker takes it first.</summary>
    public const string CriticalQueue = "critical";

    /// <summary>Longest definition id (the JOB_LOCK name and the DEFINITION_ID columns).</summary>
    public const int MaxIdLength = 100;

    /// <summary>
    /// <c>&lt;service&gt;.&lt;area&gt;.&lt;action&gt;</c>, lower case, e.g. <c>sales.messaging.purge</c>. Stored in runs,
    /// schedules and queued jobs: <b>never renamed</b> once released.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>English name shown in the UI.</summary>
    public required string Name { get; init; }

    /// <summary>Arabic name shown in the UI.</summary>
    public required string NameAr { get; init; }

    public string Description { get; init; } = string.Empty;

    public string DescriptionAr { get; init; } = string.Empty;

    public JobKind Kind { get; init; } = JobKind.OnDemand;

    /// <summary>
    /// Default schedule of a <see cref="JobKind.Recurring"/> definition: 5 fields (minute precision), or 6 with seconds.
    /// Overridable per environment in <c>Jobs:Definitions:&lt;id&gt;:Cron</c>.
    /// </summary>
    public string? Cron { get; init; }

    /// <summary>
    /// Time zone of <see cref="Cron"/> (IANA or Windows id). Null: <c>Jobs:TimeZone</c> (UTC). Overridable in
    /// <c>Jobs:Definitions:&lt;id&gt;:TimeZone</c>.
    /// </summary>
    public string? TimeZone { get; init; }

    /// <summary>Automatic retries after a failed attempt (0–10); after the last one the run stays Failed.</summary>
    public int Retries { get; init; } = 3;

    /// <summary>
    /// Waits before the retries, in seconds (the last one repeats). Null: Hangfire's growing back-off (about 20 s,
    /// 1 min, 2 min, ...).
    /// </summary>
    public IReadOnlyList<int>? RetryDelaysSeconds { get; init; }

    /// <summary>
    /// When false (the default), a run goes through <c>IJobLock</c> with the definition id and ends as <b>Skipped</b>
    /// while another run of the same definition holds it, on any pod. The service's JOB_LOCK table needs a row for the
    /// id (<see cref="PlatformJobs.LockNames"/>).
    /// </summary>
    public bool AllowConcurrent { get; init; }

    /// <summary>The run's token is cancelled after this; the run fails with a timeout reason.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary><see cref="DefaultQueue"/> or <see cref="CriticalQueue"/>.</summary>
    public string Queue { get; init; } = DefaultQueue;

    /// <summary>Whether operators may run it now or at a time (the management API checks it).</summary>
    public bool ManualRun { get; init; } = true;
}

/// <summary>How a definition is started. Serialized by name in the management API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JobKind>))]
public enum JobKind
{
    /// <summary>Only when an operator (or, later, the API) asks for a run.</summary>
    OnDemand,

    /// <summary>On its cron schedule; can also be run on demand.</summary>
    Recurring,
}
