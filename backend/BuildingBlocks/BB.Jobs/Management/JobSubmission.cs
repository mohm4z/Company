using BB.Jobs.Definitions;
using BB.Jobs.History;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BB.Jobs.Management;

/// <summary>The operator actions that are recorded as <see cref="JobSubmission"/>s.</summary>
public enum JobSubmissionAction
{
    /// <summary>Run now or run at (<c>POST /definitions/{id}/runs</c>).</summary>
    StartRun,

    /// <summary><c>POST /runs/{runId}/retry</c>.</summary>
    Retry,

    /// <summary><c>POST /runs/{runId}/cancel</c>.</summary>
    Cancel,
}

/// <summary>Where a submission stands.</summary>
public enum JobSubmissionState
{
    /// <summary>Recorded, not finished: its request (or the reconciler) is dispatching it, or stopped half way.</summary>
    Pending,

    /// <summary>The job engine took the action: <see cref="JobSubmission.RunId"/> is the run, and the audit entry is written.</summary>
    Accepted,

    /// <summary>The action was refused (the run's state did not allow it); the audit entry is written.</summary>
    Rejected,
}

/// <summary>
/// One operator action of the management API (JOB_SUBMISSIONS, docs/plans/BACKGROUND-JOBS-PLAN.md §8, §11), written and
/// committed before anything is handed to Hangfire. It is both
/// <list type="bullet">
/// <item>the durable idempotency record of the action: one row per caller, action and <c>Idempotency-Key</c>, with the
/// request's fingerprint and the operation id chosen before dispatch, so a replay after a lost response finds the run
/// that was already created instead of creating a second one (PR 9 review finding 2); and</item>
/// <item>the audit intent: actor, action, target and correlation id are stored before dispatch, and the audit entry is
/// written in the same transaction that moves the row to <see cref="JobSubmissionState.Accepted"/> or
/// <see cref="JobSubmissionState.Rejected"/>, under the row's own id, so there is exactly one per action (finding 8).</item>
/// </list>
/// </summary>
public sealed class JobSubmission
{
    private JobSubmission(
        Guid id,
        string caller,
        string? callerName,
        JobSubmissionAction action,
        string requestKeyHash,
        string fingerprint,
        string target,
        string definitionId,
        string? requestJson,
        string? traceId,
        DateTime createdAtUtc)
    {
        Id = id;
        Caller = caller;
        CallerName = callerName;
        Action = action;
        RequestKeyHash = requestKeyHash;
        Fingerprint = fingerprint;
        Target = target;
        DefinitionId = definitionId;
        OperationId = Guid.NewGuid();
        RequestJson = requestJson;
        TraceId = traceId;
        State = JobSubmissionState.Pending;
        CreatedAtUtc = createdAtUtc;
    }

    /// <summary>The submission id: the key of its Hangfire marker and the id of its audit entry.</summary>
    public Guid Id { get; private set; }

    /// <summary>The operator's user id (<c>sub</c>).</summary>
    public string Caller { get; private set; }

    /// <summary>The operator's display name when the action was submitted (for the audit entry).</summary>
    public string? CallerName { get; private set; }

    public JobSubmissionAction Action { get; private set; }

    /// <summary>SHA-256 (hex) of the request's <c>Idempotency-Key</c>; the key itself is never stored.</summary>
    public string RequestKeyHash { get; private set; }

    /// <summary>SHA-256 (hex) of the action, its target and its body: the same key with another request is refused (422).</summary>
    public string Fingerprint { get; private set; }

    /// <summary>What the action is on: the definition id (<see cref="JobSubmissionAction.StartRun"/>) or the run id.</summary>
    public string Target { get; private set; }

    public string DefinitionId { get; private set; }

    /// <summary>
    /// Chosen when the submission is recorded, before dispatch: a started run gets it as its operation id (the key of its
    /// business effects), whichever attempt of the dispatch creates it.
    /// </summary>
    public Guid OperationId { get; private set; }

    /// <summary>The request body a start needs to be dispatched again (input and run-at time); null for retry and cancel.</summary>
    public string? RequestJson { get; private set; }

    /// <summary>W3C trace id of the request: the audit entry's correlation id.</summary>
    public string? TraceId { get; private set; }

    public JobSubmissionState State { get; private set; }

    /// <summary>The run the action created or acted on, once accepted.</summary>
    public string? RunId { get; private set; }

    /// <summary>HTTP status of a rejection (409, 404).</summary>
    public int? ResultStatus { get; private set; }

    /// <summary>Problem code of a rejection, a <c>JOB</c> code (<c>BUS-JOB-0006</c>, <c>Run.NotRetryable</c>).</summary>
    public string? ResultCode { get; private set; }

    public string? ResultDetail { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    internal static JobSubmission Create(JobSubmissionRequest request, string requestKeyHash, string fingerprint, DateTime nowUtc) => new(
        Guid.NewGuid(),
        Cut(request.Caller, JobSubmissionConfiguration.CallerMaxLength)!,
        Cut(request.CallerName, JobSubmissionConfiguration.CallerMaxLength),
        request.Action,
        requestKeyHash,
        fingerprint,
        request.Target,
        request.DefinitionId,
        request.RequestJson,
        request.TraceId,
        nowUtc);

    internal void Accept(string runId, DateTime nowUtc)
    {
        State = JobSubmissionState.Accepted;
        RunId = runId;
        CompletedAtUtc = nowUtc;
    }

    internal void Reject(int status, string code, string detail, DateTime nowUtc)
    {
        State = JobSubmissionState.Rejected;
        RunId = Action == JobSubmissionAction.StartRun ? null : Target;
        ResultStatus = status;
        ResultCode = code;
        ResultDetail = Cut(detail, JobSubmissionConfiguration.ResultDetailMaxLength);
        CompletedAtUtc = nowUtc;
    }

    private static string? Cut(string? value, int maxLength) => JobRun.Cut(value, maxLength);

#pragma warning disable CS8618 // Used by EF Core only.
    private JobSubmission()
    {
    }
#pragma warning restore CS8618
}

/// <summary>Maps <see cref="JobSubmission"/> to JOB_SUBMISSIONS (applied by <see cref="JobHistoryModelBuilderExtensions.ApplyJobHistory"/>).</summary>
public sealed class JobSubmissionConfiguration : IEntityTypeConfiguration<JobSubmission>
{
    public const string TableName = "JOB_SUBMISSIONS";
    public const int CallerMaxLength = 200;
    public const int ResultDetailMaxLength = 1000;

    public void Configure(EntityTypeBuilder<JobSubmission> builder)
    {
        builder.ToTable(TableName);
        builder.HasKey(s => s.Id).HasName("PK_JOB_SUBMISSIONS");
        builder.Property(s => s.Id).HasColumnName("ID").ValueGeneratedNever();
        builder.Property(s => s.Caller).HasColumnName("CALLER").HasMaxLength(CallerMaxLength).IsRequired();
        builder.Property(s => s.CallerName).HasColumnName("CALLER_NAME").HasMaxLength(CallerMaxLength);
        builder.Property(s => s.Action).HasColumnName("ACTION").HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(s => s.RequestKeyHash).HasColumnName("REQUEST_KEY_HASH").HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(s => s.Fingerprint).HasColumnName("FINGERPRINT").HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(s => s.Target).HasColumnName("TARGET").HasMaxLength(JobDefinition.MaxIdLength).IsUnicode(false).IsRequired();
        builder.Property(s => s.DefinitionId).HasColumnName("DEFINITION_ID").HasMaxLength(JobDefinition.MaxIdLength).IsUnicode(false).IsRequired();
        builder.Property(s => s.OperationId).HasColumnName("OPERATION_ID");
        builder.Property(s => s.RequestJson).HasColumnName("REQUEST_JSON").HasColumnType("NCLOB");
        builder.Property(s => s.TraceId).HasColumnName("TRACE_ID").HasMaxLength(32).IsUnicode(false);
        builder.Property(s => s.State).HasColumnName("STATE").HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(s => s.RunId).HasColumnName("RUN_ID").HasMaxLength(64).IsUnicode(false);
        builder.Property(s => s.ResultStatus).HasColumnName("RESULT_STATUS");
        builder.Property(s => s.ResultCode).HasColumnName("RESULT_CODE").HasMaxLength(100).IsUnicode(false);
        builder.Property(s => s.ResultDetail).HasColumnName("RESULT_DETAIL").HasMaxLength(ResultDetailMaxLength);
        builder.Property(s => s.CreatedAtUtc).HasColumnName("CREATED_AT_UTC").HasConversion(v => v, v => JobRunConfiguration.Utc(v));
        builder.Property(s => s.CompletedAtUtc).HasColumnName("COMPLETED_AT_UTC").HasConversion(v => v, v => JobRunConfiguration.Utc(v));

        // One submission per caller, action and Idempotency-Key: a concurrent second insert fails and reads the first.
        builder.HasIndex(s => new { s.Caller, s.Action, s.RequestKeyHash }).IsUnique().HasDatabaseName("UX_JOB_SUBMISSIONS_KEY");
        // The reconciler reads the pending ones, oldest first; the purge the finished ones.
        builder.HasIndex(s => new { s.State, s.CreatedAtUtc }).HasDatabaseName("IX_JOB_SUBMISSIONS_STATE");
    }
}
