using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Audit.Contracts.Events;
using BB.Domain;
using BB.Jobs.Errors;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Scheduling;
using Hangfire;
using BB.Observability.Errors;
using Microsoft.Extensions.Logging;

namespace BB.Jobs.Management;

/// <summary>An operator action as the management API received it (already authorized and validated).</summary>
/// <param name="Target">The definition id (start) or the run id (retry, cancel).</param>
/// <param name="Caller">The operator's user id.</param>
/// <param name="CallerName">The operator's display name, for the audit entry.</param>
/// <param name="RequestKey">The request's <c>Idempotency-Key</c>.</param>
/// <param name="RequestJson">A start's body (<see cref="StartJobRunRequest"/>); null for retry and cancel.</param>
/// <param name="TraceId">The request's trace id: the audit entry's correlation id.</param>
internal sealed record JobSubmissionRequest(
    JobSubmissionAction Action,
    string Target,
    string DefinitionId,
    string Caller,
    string? CallerName,
    string RequestKey,
    string? RequestJson,
    string? TraceId);

/// <summary>What became of a submission.</summary>
internal abstract record JobSubmissionOutcome
{
    /// <summary>The job engine took it: <paramref name="RunId"/> is the run to follow.</summary>
    public sealed record Accepted(string RunId) : JobSubmissionOutcome;

    /// <summary>
    /// Refused: the answer is the problem of <paramref name="Code"/> (a <c>JOB</c> code); <paramref name="Detail"/> is the
    /// reason as the audit entry and the log say it.
    /// </summary>
    public sealed record Rejected(ErrorCode Code, string Detail) : JobSubmissionOutcome;

    /// <summary>Another request (or the reconciler) is dispatching it right now: try again shortly.</summary>
    public sealed record InProgress : JobSubmissionOutcome;

    /// <summary>The Idempotency-Key was used for another request of this caller and action.</summary>
    public sealed record KeyReused : JobSubmissionOutcome;
}

/// <summary>
/// Fault injection for tests: called at the two boundaries an interrupted request can stop at. Null in production.
/// </summary>
internal sealed class JobSubmissionHooks
{
    /// <summary>With the row locked, before the action is handed to Hangfire (a pod that dies there).</summary>
    public Func<JobSubmission, Task>? BeforeDispatch { get; set; }

    /// <summary>After Hangfire accepted the action, before the submission is completed (a pod that dies there).</summary>
    public Func<JobSubmission, string, Task>? AfterDispatch { get; set; }

    /// <summary>Inside the completion, before its commit (an audit write that fails).</summary>
    public Func<JobSubmission, Task>? BeforeComplete { get; set; }
}

/// <summary>
/// Turns an operator action into exactly one effect and one audit entry (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §11; PR 9
/// review findings 2 and 8):
/// <list type="number">
/// <item>the submission is committed (JOB_SUBMISSIONS) with the caller, action, target, fingerprint, correlation id and
/// the operation id of the run it will create, before Hangfire sees anything;</item>
/// <item>its row is locked (<c>FOR UPDATE NOWAIT</c>; busy: in progress) and, before anything is dispatched, Hangfire's
/// marker (<see cref="JobSubmissionMarker"/>, committed with the job's state) and JOB_RUNS (by operation id) are asked
/// whether an earlier attempt already got through;</item>
/// <item>only if none did, the action is handed to Hangfire (with the marker), and the submission moves to Accepted or
/// Rejected together with its audit entry, in the lock's transaction.</item>
/// </list>
/// A request that stops after step 1 or 2 leaves a pending submission: its replay, or <see cref="JobSubmissionReconciler"/>,
/// finishes it the same way and never dispatches twice.
/// </summary>
internal sealed partial class JobSubmissionProcessor(
    IJobSubmissionStore store,
    JobDefinitionRegistry registry,
    IJobScheduler scheduler,
    JobStorage storage,
    JobSubmissionHooks hooks,
    TimeProvider time,
    ILogger<JobSubmissionProcessor> logger)
{
    private const string RunEntity = "JobRun";
    private const string DefinitionEntity = "JobDefinition";

    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web);

    /// <summary>A start's body as stored in <see cref="JobSubmission.RequestJson"/>.</summary>
    public static string SerializeStart(StartJobRunRequest request) => JsonSerializer.Serialize(request, RequestJson);

    /// <summary>Records the action (or finds the one its key already recorded) and carries it out once.</summary>
    public async Task<JobSubmissionOutcome> SubmitAsync(JobSubmissionRequest request, CancellationToken cancellationToken)
    {
        var fingerprint = Sha256($"{request.Action}\n{request.Target}\n{request.RequestJson}");
        var candidate = JobSubmission.Create(request, Sha256(request.RequestKey), fingerprint, time.GetUtcNow().UtcDateTime);
        var submission = await store.RecordAsync(candidate, cancellationToken);
        if (!string.Equals(submission.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return new JobSubmissionOutcome.KeyReused();
        }

        return Finished(submission) ?? await ProcessAsync(submission.Id, cancellationToken);
    }

    /// <summary>
    /// Finishes a pending submission (the request's own, a replay's or the reconciler's). Not cancelled by the caller
    /// once the row is locked: a dispatch is completed or rolled back, never left between.
    /// </summary>
    public async Task<JobSubmissionOutcome> ProcessAsync(Guid submissionId, CancellationToken cancellationToken)
    {
        await using var locked = await store.TryLockAsync(submissionId, cancellationToken);
        if (locked is null)
        {
            return new JobSubmissionOutcome.InProgress();
        }

        var submission = locked.Submission;
        if (Finished(submission) is { } finished)
        {
            return finished;
        }

        var decision = submission.Action == JobSubmissionAction.StartRun
            ? await StartAsync(locked, CancellationToken.None)
            : await ChangeRunAsync(locked, CancellationToken.None);

        var now = time.GetUtcNow().UtcDateTime;
        if (decision.Outcome is JobSubmissionOutcome.Accepted accepted)
        {
            submission.Accept(accepted.RunId, now);
            Accepted(logger, decision.AuditAction, submission.DefinitionId, submission.Caller, accepted.RunId, submission.Id);
        }
        else if (decision.Outcome is JobSubmissionOutcome.Rejected rejected)
        {
            submission.Reject(ErrorProblems.StatusOf(rejected.Code.Kind), rejected.Code.Code, rejected.Detail, now);
            Rejected(logger, decision.AuditAction, submission.DefinitionId, submission.Caller, rejected.Detail, submission.Id);
        }

        try
        {
            if (hooks.BeforeComplete is { } beforeComplete)
            {
                await beforeComplete(submission);
            }

            await locked.CompleteAsync(decision.Audit, Actor(submission), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The action stands (Hangfire's marker records it); the submission stays pending and its replay or the
            // reconciler completes it with its audit entry, without dispatching again.
            CompletionFailed(logger, ex, submission.Id, decision.AuditAction, submission.Target);
        }

        return decision.Outcome;
    }

    private static JobSubmissionOutcome? Finished(JobSubmission submission) => submission.State switch
    {
        JobSubmissionState.Accepted => new JobSubmissionOutcome.Accepted(submission.RunId!),
        JobSubmissionState.Rejected => new JobSubmissionOutcome.Rejected(StoredRejection(submission.ResultCode), submission.ResultDetail ?? string.Empty),
        _ => null,
    };

    /// <summary>
    /// The code a rejected submission stored (RESULT_CODE), so its replay answers the same problem. A row with no code, or
    /// with one this version does not produce (a row written before the <c>JOB</c> catalog, plan E3; kept for
    /// <see cref="JobSubmissionSettings.Retention"/> only), answers <c>Submission.Rejected</c> (409).
    /// </summary>
    internal static ErrorCode StoredRejection(string? code) =>
        Rejections.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.Ordinal)) ?? JobErrorCodes.Submission.Rejected;

    /// <summary>Every code <see cref="StartAsync"/> and <see cref="ChangeRunAsync"/> reject with.</summary>
    private static readonly ErrorCode[] Rejections =
    [
        JobErrorCodes.Definition.NotFound, JobErrorCodes.Definition.ManualRunDisabled,
        JobErrorCodes.Run.NotFound, JobErrorCodes.Run.NotRetryable, JobErrorCodes.Run.NotCancellable,
    ];

    private async Task<Decision> StartAsync(ILockedJobSubmission locked, CancellationToken cancellationToken)
    {
        var submission = locked.Submission;
        var start = string.IsNullOrEmpty(submission.RequestJson)
            ? new StartJobRunRequest(null, null)
            : JsonSerializer.Deserialize<StartJobRunRequest>(submission.RequestJson, RequestJson)!;
        var action = start.RunAtUtc is null ? "RunNow" : "RunAt";
        var registration = registry.TryGetRegistration(submission.DefinitionId, out var found) ? found : null;
        var input = registration is null ? null : JobInputSchema.Read(registration.InputType, start.Input).Input;

        // An earlier attempt that got through: Hangfire's marker, or a run with the submission's operation id.
        var existing = JobSubmissionMarker.Read(storage, submission.Id)?.RunId
            ?? await AcceptedRunOfOperationAsync(locked, submission.OperationId, cancellationToken);
        if (existing is not null)
        {
            Reconciled(logger, submission.Id, existing);
            return StartAccepted(submission, action, start, registration, input, existing);
        }

        if (registration is null)
        {
            return StartRejected(submission, action, JobErrorCodes.Definition.NotFound, $"There is no job definition '{submission.DefinitionId}'.");
        }

        if (!registration.Definition.ManualRun)
        {
            return StartRejected(submission, action, JobErrorCodes.Definition.ManualRunDisabled, "This job cannot be run by hand; it runs on its schedule only.");
        }

        if (hooks.BeforeDispatch is { } beforeDispatch)
        {
            await beforeDispatch(submission);
        }

        var runRequest = new JobRunRequest(RequestedBy: submission.Caller, OperationId: submission.OperationId);
        string runId;
        using (JobSubmissionMarker.Begin(submission.Id))
        {
            runId = start.RunAtUtc is { } at
                ? scheduler.Schedule(submission.DefinitionId, at, input, runRequest)
                : scheduler.Enqueue(submission.DefinitionId, input, runRequest);
        }

        if (hooks.AfterDispatch is { } afterDispatch)
        {
            await afterDispatch(submission, runId);
        }

        return StartAccepted(submission, action, start, registration, input, runId);
    }

    private async Task<Decision> ChangeRunAsync(ILockedJobSubmission locked, CancellationToken cancellationToken)
    {
        var submission = locked.Submission;
        var retry = submission.Action == JobSubmissionAction.Retry;
        var action = retry ? "Retry" : "Cancel";
        var next = retry ? JobRunState.Queued : JobRunState.Cancelled;
        var runId = submission.Target;

        if (JobSubmissionMarker.Read(storage, submission.Id) is { } marker)
        {
            Reconciled(logger, submission.Id, marker.RunId);
            return RunAccepted(submission, action, marker.Before, next);
        }

        var run = await locked.FindRunAsync(runId, cancellationToken);
        if (run is null)
        {
            return RunRejected(submission, action, JobErrorCodes.Run.NotFound, $"There is no run '{runId}'.", null);
        }

        var state = JobRunStates.Effective(run, time.GetUtcNow().UtcDateTime);
        var (allowed, notAllowed, code) = retry
            ? (state is JobRunState.Failed or JobRunState.Cancelled, "Only Failed or Cancelled runs can be retried.", JobErrorCodes.Run.NotRetryable)
            : (state is JobRunState.Scheduled or JobRunState.Queued or JobRunState.Running, "Only Scheduled, Queued or Running runs can be cancelled.", JobErrorCodes.Run.NotCancellable);
        if (!allowed)
        {
            return RunRejected(submission, action, code, $"The run is {state}. {notAllowed}", state);
        }

        if (hooks.BeforeDispatch is { } beforeDispatch)
        {
            await beforeDispatch(submission);
        }

        bool changed;
        using (JobSubmissionMarker.Begin(submission.Id, runId, state.ToString()))
        {
            changed = retry ? scheduler.Retry(runId, submission.Caller) : scheduler.Cancel(runId, submission.Caller);
        }

        if (!changed)
        {
            // JOB_RUNS said yes, Hangfire (the source of truth) said no: the run moved on meanwhile, or Hangfire no
            // longer has it (it keeps finished jobs for Jobs:Storage:JobExpiration).
            return RunRejected(submission, action, code,
                $"The run is no longer in a state that allows this (or the job engine no longer has it). {notAllowed}", state);
        }

        if (hooks.AfterDispatch is { } afterDispatch)
        {
            await afterDispatch(submission, runId);
        }

        return RunAccepted(submission, action, state.ToString(), next);
    }

    /// <summary>
    /// A JOB_RUNS row with the operation id whose job Hangfire has (or that already ran). A row Hangfire does not know
    /// is a history write whose Hangfire transaction rolled back: not a run.
    /// </summary>
    private async Task<string?> AcceptedRunOfOperationAsync(ILockedJobSubmission locked, Guid operationId, CancellationToken cancellationToken)
    {
        var runs = await locked.RunsOfOperationAsync(operationId, cancellationToken);
        if (runs.Count == 0)
        {
            return null;
        }

        using var connection = storage.GetConnection();
        return runs.FirstOrDefault(r => r.Attempt > 0 || connection.GetStateData(r.RunId) is not null)?.RunId;
    }

    private static Decision StartAccepted(JobSubmission submission, string action, StartJobRunRequest start, JobRegistration? registration, object? input, string runId)
    {
        List<AuditPropertyChange> changes =
        [
            Fact("Action", action), Fact("Outcome", "Accepted"), Fact("Definition", submission.DefinitionId),
            Fact("Trigger", (start.RunAtUtc is null ? JobTrigger.Manual : JobTrigger.Scheduled).ToString()),
        ];
        if (start.RunAtUtc is { } runAt)
        {
            changes.Add(Fact("RunAtUtc", runAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));
        }

        var inputJson = input is null || registration is null ? "{}" : JsonSerializer.Serialize(input, registration.InputType, JobInput.SerializerOptions);
        changes.Add(Fact("Input", inputJson));
        changes.Add(Fact("Submission", submission.Id.ToString()));
        return new Decision(new JobSubmissionOutcome.Accepted(runId), action,
            new JobAuditEntry(RunEntity, runId, submission.DefinitionId, AuditOperations.Created, changes));
    }

    private static Decision StartRejected(JobSubmission submission, string action, ErrorCode code, string reason) =>
        new(new JobSubmissionOutcome.Rejected(code, reason), action, new JobAuditEntry(
            DefinitionEntity, submission.DefinitionId, submission.DefinitionId, AuditOperations.Updated,
            [Fact("Action", action), Fact("Outcome", "Rejected"), Fact("Definition", submission.DefinitionId), Fact("Reason", reason), Fact("Submission", submission.Id.ToString())]));

    private static Decision RunAccepted(JobSubmission submission, string action, string? before, JobRunState next) =>
        new(new JobSubmissionOutcome.Accepted(submission.Target), action, new JobAuditEntry(
            RunEntity, submission.Target, submission.DefinitionId, AuditOperations.Updated,
            [
                Fact("Action", action), Fact("Outcome", "Accepted"), Fact("Definition", submission.DefinitionId),
                new AuditPropertyChange("State", before, next.ToString()), Fact("Submission", submission.Id.ToString()),
            ]));

    private static Decision RunRejected(JobSubmission submission, string action, ErrorCode code, string reason, JobRunState? state)
    {
        List<AuditPropertyChange> changes = [Fact("Action", action), Fact("Outcome", "Rejected"), Fact("Definition", submission.DefinitionId), Fact("Reason", reason)];
        if (state is { } current)
        {
            changes.Add(Fact("State", current.ToString()));
        }

        changes.Add(Fact("Submission", submission.Id.ToString()));
        return new Decision(new JobSubmissionOutcome.Rejected(code, reason), action,
            new JobAuditEntry(RunEntity, submission.Target, submission.DefinitionId, AuditOperations.Updated, changes));
    }

    /// <summary>The operator as the request saw them, also when the reconciler writes the entry later.</summary>
    private static AuditActor Actor(JobSubmission submission) =>
        Guid.TryParse(submission.Caller, out var userId) ? AuditActor.ForUser(userId, submission.CallerName) : AuditActor.ForSystem(submission.CallerName ?? submission.Caller);

    private static AuditPropertyChange Fact(string property, string? value) => new(property, null, value);

    private static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "Job {Action} of {DefinitionId} accepted for user {UserId}: run {RunId} (submission {SubmissionId})")]
    private static partial void Accepted(ILogger logger, string action, string definitionId, string? userId, string runId, Guid submissionId);

    [LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "Job {Action} of {DefinitionId} rejected for user {UserId}: {Reason} (submission {SubmissionId})")]
    private static partial void Rejected(ILogger logger, string action, string definitionId, string? userId, string reason, Guid submissionId);

    [LoggerMessage(EventId = 13, Level = LogLevel.Information, Message = "Job submission {SubmissionId} was already accepted by the job engine as run {RunId}; not dispatched again")]
    private static partial void Reconciled(ILogger logger, Guid submissionId, string runId);

    [LoggerMessage(EventId = 14, Level = LogLevel.Warning, Message = "Job submission {SubmissionId} ({Action} of {Target}) took effect but could not be completed; it stays pending and is completed with its audit entry later")]
    private static partial void CompletionFailed(ILogger logger, Exception exception, Guid submissionId, string action, string target);

    private sealed record Decision(JobSubmissionOutcome Outcome, string AuditAction, JobAuditEntry Audit);
}
