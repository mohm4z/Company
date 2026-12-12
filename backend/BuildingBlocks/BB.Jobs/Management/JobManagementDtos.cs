using System.ComponentModel;
using System.Text.Json;
using BB.Jobs.Definitions;
using BB.Jobs.History;

namespace BB.Jobs.Management;

// The management API's contract (docs/plans/BACKGROUND-JOBS-PLAN.md §8). One OpenAPI document describes it for every worker,
// so one generated TS client serves every service: keep the shapes service-neutral and only add optional members.

/// <summary>Counts for the jobs overview (<c>GET /jobs/{service}/summary</c>; Web.Bff's overview reads it from every worker).</summary>
/// <param name="Service">The worker's service name (<c>sales</c>).</param>
/// <param name="Running">Runs a worker is executing now.</param>
/// <param name="Queued">Runs waiting for a free worker, including scheduled runs whose time has come.</param>
/// <param name="Scheduled">Runs waiting for a later time.</param>
/// <param name="Failed">Runs whose last attempt failed and that nobody retried yet (the current failures).</param>
/// <param name="SucceededLast24Hours">Runs that succeeded in the last 24 hours.</param>
/// <param name="FailedLast24Hours">Runs that failed for good in the last 24 hours.</param>
/// <param name="Servers">Live job servers (one per worker pod).</param>
/// <param name="ObservedAtUtc">When the counts were read.</param>
public sealed record JobsSummaryDto(
    string Service,
    int Running,
    int Queued,
    int Scheduled,
    int Failed,
    int SucceededLast24Hours,
    int FailedLast24Hours,
    int Servers,
    DateTime ObservedAtUtc);

/// <summary>A job definition as operators see it.</summary>
/// <param name="Id">Stable id <c>&lt;service&gt;.&lt;area&gt;.&lt;action&gt;</c>.</param>
/// <param name="Kind"><c>Recurring</c> (on a cron schedule, can also be run on demand) or <c>OnDemand</c>.</param>
/// <param name="Cron">The schedule of a recurring definition (5 fields, or 6 with seconds); null on demand.</param>
/// <param name="TimeZone">Time zone of the schedule (IANA or Windows id).</param>
/// <param name="ManualRun">Whether operators may run it now or at a time.</param>
/// <param name="AllowConcurrent">False: a run that finds another one of the same definition running ends as Skipped.</param>
/// <param name="Retries">Automatic retries after a failed attempt.</param>
/// <param name="TimeoutSeconds">A run is cancelled and fails after this.</param>
/// <param name="Paused">A paused recurring definition is not scheduled; manual runs still work.</param>
/// <param name="PausedBy">User id of whoever paused it (only while paused).</param>
/// <param name="PausedAtUtc">When it was paused (only while paused).</param>
/// <param name="NextRunAtUtc">The next scheduled occurrence; null on demand, paused, or not registered yet.</param>
/// <param name="LastRun">The latest run of the definition, any trigger.</param>
/// <param name="InputFields">The input's fields, to build the run form.</param>
/// <param name="Actions">What the caller may do with it now.</param>
public sealed record JobDefinitionDto(
    string Id,
    string Name,
    string NameAr,
    string Description,
    string DescriptionAr,
    JobKind Kind,
    string? Cron,
    string? TimeZone,
    bool ManualRun,
    bool AllowConcurrent,
    int Retries,
    int TimeoutSeconds,
    string Queue,
    bool Paused,
    string? PausedBy,
    DateTime? PausedAtUtc,
    DateTime? NextRunAtUtc,
    JobLastRunDto? LastRun,
    IReadOnlyList<JobInputFieldDto> InputFields,
    JobDefinitionActionsDto Actions);

/// <summary>The latest run of a definition.</summary>
public sealed record JobLastRunDto(string RunId, JobRunState State, DateTime CreatedAtUtc, DateTime? FinishedAtUtc);

/// <summary>One field of a definition's input (a JSON property of <c>input</c> in a run request).</summary>
/// <param name="Name">JSON name (camelCase).</param>
/// <param name="Type">JSON type: <c>integer</c>, <c>number</c>, <c>boolean</c>, <c>string</c>, <c>object</c> or <c>array</c>.</param>
/// <param name="Format">Detail of <paramref name="Type"/>: <c>date-time</c>, <c>date</c>, <c>uuid</c>, <c>duration</c>; null otherwise.</param>
/// <param name="Required">The request must give it.</param>
/// <param name="Nullable">It may be null (the job then uses its own default).</param>
/// <param name="Default">The value used when the field is left out (null when there is none).</param>
/// <param name="Minimum">Smallest allowed number (DataAnnotations <c>[Range]</c>).</param>
/// <param name="Maximum">Largest allowed number (DataAnnotations <c>[Range]</c>).</param>
/// <param name="MinLength">Shortest allowed text.</param>
/// <param name="MaxLength">Longest allowed text.</param>
/// <param name="AllowedValues">The allowed values of an enumeration, by name.</param>
public sealed record JobInputFieldDto(
    string Name,
    string Type,
    string? Format,
    bool Required,
    bool Nullable,
    JsonElement? Default,
    double? Minimum,
    double? Maximum,
    int? MinLength,
    int? MaxLength,
    IReadOnlyList<string>? AllowedValues);

/// <summary>What the caller may do with a definition (needs the Manage permission; the server checks again).</summary>
/// <param name="Run">Run now.</param>
/// <param name="RunAt">Run at a later time.</param>
/// <param name="Pause">Pause the schedule (recurring, not paused).</param>
/// <param name="Resume">Resume the schedule (recurring, paused).</param>
public sealed record JobDefinitionActionsDto(bool Run, bool RunAt, bool Pause, bool Resume);

/// <summary>Body of <c>POST /jobs/{service}/definitions/{id}/runs</c>.</summary>
/// <param name="Input">The input as a JSON object with the definition's input fields; omitted fields take their defaults.</param>
/// <param name="RunAtUtc">Run at this time (ISO 8601 with an offset) instead of now; at most one year ahead.</param>
public sealed record StartJobRunRequest(
    [property: Description("The input as a JSON object with the definition's input fields; omitted fields take their defaults.")] JsonElement? Input,
    [property: Description("Run at this time (ISO 8601 with an offset) instead of now; at most one year ahead.")] DateTimeOffset? RunAtUtc);

/// <summary>A run was accepted (202): follow <see cref="StatusUrl"/>.</summary>
/// <param name="RunId">The run id (unique within the service).</param>
/// <param name="StatusUrl">Where to read the run: <c>GET /jobs/{service}/runs/{runId}</c> (with the gateway's prefix).</param>
public sealed record JobRunAcceptedDto(string RunId, string StatusUrl);

/// <summary>A run's progress as the job last reported it.</summary>
/// <param name="Step">What the job is doing (<c>outbox</c>).</param>
/// <param name="Done">Items done so far.</param>
/// <param name="Total">All items, when the job knows it (the UI shows a bar), otherwise null (a counter).</param>
/// <param name="AtUtc">When it was reported.</param>
public sealed record JobProgressDto(string? Step, long Done, long? Total, DateTime AtUtc);

/// <summary>One run in the runs list.</summary>
/// <param name="State">
/// The run's state. A scheduled run whose time has come is <c>Queued</c> (Hangfire puts it straight into its queue).
/// </param>
/// <param name="OperationId">Kept across retries: the idempotency key of the run's business effects.</param>
/// <param name="RequestedBy">User id of the operator who asked for the run; null for the schedule.</param>
/// <param name="ScheduledForUtc">When a scheduled run (run at, or an automatic retry) is due.</param>
/// <param name="StartedAtUtc">Start of the latest attempt.</param>
/// <param name="FinishedAtUtc">When it reached a final state.</param>
/// <param name="Attempt">Attempts started so far.</param>
/// <param name="ErrorId">Error id of the latest failure: the key to the details in the logs.</param>
/// <param name="ErrorMessage">A message safe to show; never a stack trace.</param>
/// <param name="ErrorCode">
/// Error code of the latest failure (<c>&lt;CAT&gt;-&lt;SVC&gt;-&lt;NNNN&gt;</c>): the use case's code, or <c>SYS-PLT-0001</c>
/// for an unexpected failure; null when the run has not failed, and on runs older than the field.
/// </param>
public sealed record JobRunDto(
    string RunId,
    string DefinitionId,
    string DefinitionName,
    string DefinitionNameAr,
    JobTrigger Trigger,
    JobRunState State,
    Guid OperationId,
    string? RequestedBy,
    DateTime CreatedAtUtc,
    DateTime? ScheduledForUtc,
    DateTime? StartedAtUtc,
    DateTime? FinishedAtUtc,
    int Attempt,
    JobProgressDto? Progress,
    string? ErrorId,
    string? ErrorMessage,
    string? ErrorCode = null);

/// <summary>One run with its history (<c>GET /jobs/{service}/runs/{runId}</c>). Never holds a stack trace.</summary>
/// <param name="Input">The run's input as stored (JSON object).</param>
/// <param name="MaxAttempts">The first attempt plus the definition's automatic retries.</param>
/// <param name="ServerName">The job server (pod) of the latest attempt.</param>
/// <param name="TraceId">W3C trace id of the latest attempt, to find its logs and trace.</param>
/// <param name="Events">Every state change, oldest first.</param>
/// <param name="Attempts">The attempts, oldest first.</param>
/// <param name="Actions">What the caller may do with the run now.</param>
/// <param name="ErrorCode">Error code of the latest failure, as in <see cref="JobRunDto"/>.</param>
public sealed record JobRunDetailsDto(
    string RunId,
    string DefinitionId,
    string DefinitionName,
    string DefinitionNameAr,
    JobTrigger Trigger,
    JobRunState State,
    Guid OperationId,
    string? RequestedBy,
    DateTime CreatedAtUtc,
    DateTime? ScheduledForUtc,
    DateTime? StartedAtUtc,
    DateTime? FinishedAtUtc,
    int Attempt,
    int MaxAttempts,
    JobProgressDto? Progress,
    string? ErrorId,
    string? ErrorMessage,
    string? TraceId,
    string? ServerName,
    JsonElement? Input,
    DateTime UpdatedAtUtc,
    IReadOnlyList<JobRunEventDto> Events,
    IReadOnlyList<JobRunAttemptDto> Attempts,
    JobRunActionsDto Actions,
    string? ErrorCode = null);

/// <summary>One state change of a run.</summary>
/// <param name="Attempt">The run's attempt at that moment (0 before its first start).</param>
/// <param name="Reason">Why (e.g. "Triggered by recurring job scheduler", "Cancelled by &lt;user id&gt;", a safe failure message).</param>
/// <param name="ErrorId">Error id of the failed attempt that led to this state.</param>
public sealed record JobRunEventDto(DateTime AtUtc, JobRunState State, int Attempt, string? Reason, string? ErrorId);

/// <summary>One attempt of a run.</summary>
/// <param name="Attempt">1 for the first.</param>
/// <param name="Outcome">
/// <c>Running</c> while it runs, then <c>Succeeded</c>, <c>Skipped</c>, <c>Failed</c> or <c>Cancelled</c>; null when it
/// ended without a result (its worker stopped and another one took the run over).
/// </param>
/// <param name="ErrorId">Error id of a failed attempt.</param>
/// <param name="Message">Safe message of a failed attempt.</param>
public sealed record JobRunAttemptDto(int Attempt, DateTime StartedAtUtc, DateTime? EndedAtUtc, JobRunState? Outcome, string? ErrorId, string? Message);

/// <summary>What the caller may do with a run (needs the Manage permission; the server checks again).</summary>
/// <param name="Retry">Run a Failed or Cancelled run again (same run id and operation id).</param>
/// <param name="Cancel">Cancel a Scheduled, Queued or Running run.</param>
public sealed record JobRunActionsDto(bool Retry, bool Cancel);
