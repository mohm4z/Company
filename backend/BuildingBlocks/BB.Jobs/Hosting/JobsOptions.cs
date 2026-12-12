namespace BB.Jobs.Hosting;

/// <summary>
/// The "Jobs" configuration section of a worker (docs/plans/BACKGROUND-JOBS-PLAN.md §4, §7, §12). Every value has the plan's
/// default, so a worker needs no section at all locally.
/// </summary>
public sealed class JobsOptions
{
    public const string SectionName = "Jobs";

    /// <summary>Time zone of the recurring definitions that do not name one (IANA or Windows id).</summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary><c>Jobs:Storage</c>: the Hangfire storage on the service's own schema.</summary>
    public JobStorageSettings Storage { get; set; } = new();

    /// <summary><c>Jobs:Server</c>: the Hangfire server of this pod.</summary>
    public JobServerSettings Server { get; set; } = new();

    /// <summary><c>Jobs:History</c>: JOB_RUNS / JOB_RUN_EVENTS and progress.</summary>
    public JobHistorySettings History { get; set; } = new();

    /// <summary><c>Jobs:Diagnostics</c>: the <c>&lt;service&gt;.diagnostics.fail</c> job (never in Production).</summary>
    public JobDiagnosticsSettings Diagnostics { get; set; } = new();

    /// <summary>The operator actions of the management API (JOB_SUBMISSIONS, docs/plans/BACKGROUND-JOBS-PLAN.md §8).</summary>
    public JobSubmissionSettings Submissions { get; set; } = new();

    /// <summary>
    /// <c>Jobs:Definitions:&lt;id&gt;:Cron</c> / <c>:TimeZone</c>: per-environment schedule of a recurring definition.
    /// An id the worker does not define stops it at start.
    /// </summary>
    public Dictionary<string, JobDefinitionOverride> Definitions { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>An environment's schedule for one recurring definition.</summary>
public sealed class JobDefinitionOverride
{
    public string? Cron { get; set; }

    public string? TimeZone { get; set; }
}

/// <summary>
/// <c>Jobs:Storage</c> (docs/plans/BACKGROUND-JOBS-PLAN.md §4 "Configuration"): the <c>HF_</c> objects in the service's
/// schema, reached through their own ODP.NET pool.
/// </summary>
public sealed class JobStorageSettings
{
    /// <summary>The fixed prefix of Hangfire's objects (D4): not configurable per service.</summary>
    public const string HangfireTablePrefix = "HF_";

    /// <summary>
    /// The service's connection string (<c>ConnectionStrings:&lt;name&gt;</c>). Null: <c>&lt;Service&gt;Db</c>, e.g.
    /// <c>SalesDb</c> for the service <c>sales</c>.
    /// </summary>
    public string? ConnectionStringName { get; set; }

    /// <summary>Schema of the <c>HF_</c> objects (upper case). Null: the connection's <c>User Id</c>, the schema owner.</summary>
    public string? SchemaName { get; set; }

    /// <summary>How long Hangfire keeps a finished job (its own expiry); JOB_RUNS keeps the history longer.</summary>
    public TimeSpan JobExpiration { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How long a job fetched by a killed pod stays invisible before another pod runs it again.</summary>
    public TimeSpan InvisibilityTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Heartbeat that renews the fetch of a running job; must stay well below <see cref="InvisibilityTimeout"/>.</summary>
    public TimeSpan SlidingInvisibilityTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The <b>lease</b> of a distributed lock (renewed every third of it), not the wait.</summary>
    public TimeSpan DistributedLockTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How often each idle worker thread looks for a job.</summary>
    public TimeSpan QueuePollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Longest run of one storage SQL command.</summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// <c>Min Pool Size</c> of the storage's pool. The storage has a pool of its own (its connection string differs from
    /// EF's), so its sessions come on top of the "Database" section's budget.
    /// </summary>
    public int MinPoolSize { get; set; } = 1;

    /// <summary><c>Max Pool Size</c> of the storage's pool: workers, schedulers, heartbeats and lock renewals.</summary>
    public int MaxPoolSize { get; set; } = 20;

    /// <summary><c>Connection Lifetime</c>: pooled sessions older than this are closed when returned.</summary>
    public TimeSpan ConnectionLifetime { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Command timeout of <c>--migrate</c> (install or upgrade of the <c>HF_</c> objects).</summary>
    public TimeSpan MigrationTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Longest wait of the readiness check (connection plus schema version).</summary>
    public TimeSpan ReadinessTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// <see cref="HangfireTablePrefix"/> in every worker. Tests set another one to work on objects of their own; not
    /// bound from configuration.
    /// </summary>
    internal string TablePrefix { get; set; } = HangfireTablePrefix;
}

/// <summary><c>Jobs:Server</c> (docs/plans/BACKGROUND-JOBS-PLAN.md §4 "Server options", §12).</summary>
public sealed class JobServerSettings
{
    /// <summary>Jobs this pod runs at once.</summary>
    public int WorkerCount { get; set; } = 5;

    /// <summary>How often the delayed and recurring schedulers look for due jobs.</summary>
    public TimeSpan SchedulePollingInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How often a running job's cancellation (operator cancel) is checked.</summary>
    public TimeSpan CancellationCheckInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// After a stop signal, how long running jobs may go on before their token is cancelled (they are then requeued and
    /// resumed by another pod).
    /// </summary>
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Longest wait for the server to stop; the host's shutdown timeout is raised to cover it.</summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often a pod reads queued, failed and server counts for the metrics.</summary>
    public TimeSpan StatisticsInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Wait before the recurring-job registration is tried again after a failure (Oracle down at start).</summary>
    public TimeSpan RegistrationRetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often every pod brings Hangfire's recurring jobs in line with JOB_SCHEDULES again after its start (PR 9 review
    /// finding 6): a pause or resume whose Hangfire change was interrupted is applied by the next round.
    /// </summary>
    public TimeSpan ScheduleSyncInterval { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary><c>Jobs:History</c> (docs/plans/BACKGROUND-JOBS-PLAN.md §7).</summary>
public sealed class JobHistorySettings
{
    /// <summary>Runs that finished longer ago than this are deleted by <c>&lt;service&gt;.jobs.history-purge</c>.</summary>
    public int Days { get; set; } = 90;

    /// <summary>A run's progress is written at most this often (and always at its end).</summary>
    public TimeSpan ProgressInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Default schedule of <c>&lt;service&gt;.jobs.history-purge</c> (UTC unless overridden).</summary>
    public string PurgeCron { get; set; } = "30 2 * * *";

    /// <summary>Runs deleted per batch by the purge.</summary>
    public int PurgeBatchSize { get; set; } = 1000;

    /// <summary>
    /// How often every pod repairs the runs whose history write failed in a committed Hangfire transaction (PR 9 review
    /// finding 7, <c>JobHistoryReconciler</c>).
    /// </summary>
    public TimeSpan ReconcileInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Runs repaired per round.</summary>
    public int ReconcileBatchSize { get; set; } = 100;
}

/// <summary>
/// <c>Jobs:Submissions</c> (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §11): the reconciler that finishes an operator action whose
/// request stopped half way (the pod died after Hangfire took the job, the audit write failed), and the retention of the
/// finished JOB_SUBMISSIONS rows.
/// </summary>
public sealed class JobSubmissionSettings
{
    /// <summary>How often every worker pod looks for unfinished submissions.</summary>
    public TimeSpan ReconcileInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A submission younger than this is left to its own request (which finishes it within milliseconds).</summary>
    public TimeSpan ReconcileAfter { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Submissions finished per round.</summary>
    public int ReconcileBatchSize { get; set; } = 50;

    /// <summary>
    /// A finished submission is kept this long, so a replay of its Idempotency-Key gets its answer back (at least the
    /// 24 h of the HTTP idempotency store).
    /// </summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);
}

/// <summary>
/// <c>Jobs:Diagnostics</c> (docs/plans/BACKGROUND-JOBS-PLAN.md J8): the <c>&lt;service&gt;.diagnostics.fail</c> job, which fails on
/// purpose so the failure path (error id, retries, operator retry) can be checked end to end. See
/// <see cref="Diagnostics.JobDiagnostics.IsEnabled"/> for when it is registered.
/// </summary>
public sealed class JobDiagnosticsSettings
{
    /// <summary>
    /// Null (the default): on in Development only. <c>true</c>: also in another non-Production environment (a test
    /// stage); in Production it stops the start. <c>false</c>: off everywhere.
    /// </summary>
    public bool? Enabled { get; set; }
}
