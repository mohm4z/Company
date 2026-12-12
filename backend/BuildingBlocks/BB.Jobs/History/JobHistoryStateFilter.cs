using BB.Jobs.Execution;
using BB.Observability;
using BB.Observability.Errors;
using Hangfire;
using Hangfire.Common;
using Hangfire.Oracle.Core;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.Extensions.Logging;

namespace BB.Jobs.History;

/// <summary>
/// Writes every state Hangfire applies to a dispatcher job into JOB_RUNS (the run row, created at its first state) and
/// JOB_RUN_EVENTS (one row per change), D9.
/// <para>
/// PR 9 review finding 7: on the Oracle storage the write is a command of Hangfire's own transaction
/// (<see cref="OracleWriteOnlyTransaction.AddCommand"/>), so the history commits exactly when Hangfire's state does: a
/// Hangfire rollback takes the history row with it, and the run's JOB row is locked while the run row is read and
/// written. The write runs behind a savepoint: if it fails, it is rolled back to the savepoint and the run id goes into
/// Hangfire's set <c>bb-jobs:history-repair</c> in the same commit, so Hangfire's state still commits (a broken history
/// never stops or repeats a job) and <see cref="JobHistoryReconciler"/> repairs the run from the committed state. On
/// another storage the write is its own transaction, tried twice, and a failure adds the same repair entry to Hangfire's
/// transaction.
/// </para>
/// <para>
/// Every change carries Hangfire's attempt count: when a run enters Processing the filter counts the attempt in the job
/// parameter <c>Jobs.Attempt</c> (inside Hangfire's transaction), which the dispatcher hands to the job; other states
/// read it back, so a repaired or late write never counts an attempt twice.
/// </para>
/// </summary>
internal sealed partial class JobHistoryStateFilter(
    IJobHistoryStore store,
    JobFailureHandoff failures,
    JobHistoryHooks hooks,
    TimeProvider timeProvider,
    ILogger<JobHistoryStateFilter> logger) : IApplyStateFilter
{
    internal const string RetryReasonPrefix = "Retry attempt";

    private const string Savepoint = "BB_JOBS_HISTORY";

    public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        var backgroundJob = context.BackgroundJob;
        if (backgroundJob is null || !DispatcherJob.TryRead(backgroundJob.Job, out var definitionId, out var inputJson))
        {
            return;
        }

        StateApplied(logger, context.NewState.Name, backgroundJob.Id, context.OldStateName);

        var handedOver = failures.Take(backgroundJob.Id);
        if (JobStateMapper.Map(context.NewState) is not { } state)
        {
            return;
        }

        // Hangfire's count (committed with each Processing state), never the history's.
        var attempt = Parameter<int?>(context, JobParameters.Attempt, allowStale: false) ?? 0;
        if (state == JobRunState.Running)
        {
            attempt++;
            SetAttempt(context, transaction, attempt);
        }

        var failure = JobFailure.Find(handedOver, context.NewState);
        var change = new JobStateChange(
            backgroundJob.Id,
            definitionId,
            TriggerOf(context),
            Guid.TryParse(Parameter<string>(context, JobParameters.OperationId), out var operationId) ? operationId : Guid.Empty,
            inputJson,
            Parameter<string>(context, JobParameters.RequestedBy),
            DateTime.SpecifyKind(backgroundJob.CreatedAt, DateTimeKind.Utc),
            state,
            timeProvider.GetUtcNow().UtcDateTime,
            ReasonOf(context.NewState, failure),
            attempt,
            context.NewState is ScheduledState scheduled ? DateTime.SpecifyKind(scheduled.EnqueueAt, DateTimeKind.Utc) : null,
            context.NewState is ProcessingState processing ? processing.ServerId : null,
            failure?.ErrorId,
            failure?.Message,
            failure?.Code);

        if (transaction is OracleWriteOnlyTransaction oracle && store.SharesHangfireDatabase)
        {
            oracle.AddCommand(backgroundJob.Id, "BB.Jobs run history", commit => WriteInCommit(change, commit));
        }
        else
        {
            WriteApart(change, transaction);
        }
    }

    public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        // The next state's OnStateApplied records the change.
    }

    /// <summary>In Hangfire's commit, behind a savepoint (see the class remarks).</summary>
    private void WriteInCommit(JobStateChange change, OracleCommitContext commit)
    {
        commit.Transaction.Save(Savepoint);
        try
        {
            hooks.BeforeWrite?.Invoke(change);
            store.RecordState(change, commit.Connection, commit.Transaction);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only the history's statements are undone (a lost connection throws here and fails the whole commit).
            commit.Transaction.Rollback(Savepoint);
            commit.AddToSet(JobHistoryReconciler.RepairSet, change.RunId, JobHistoryReconciler.Score(timeProvider));
            LogFailed(ex, change);
        }

        hooks.AfterWrite?.Invoke(change);
    }

    /// <summary>A storage without command support: the history's own transaction, tried twice.</summary>
    private void WriteApart(JobStateChange change, IWriteOnlyTransaction transaction)
    {
        try
        {
            store.RecordState(change);
            return;
        }
        catch (Exception first)
        {
            WriteRetried(logger, first, change.RunId, change.State);
        }

        try
        {
            store.RecordState(change);
        }
        catch (Exception second)
        {
            transaction.AddToSet(JobHistoryReconciler.RepairSet, change.RunId, JobHistoryReconciler.Score(timeProvider));
            LogFailed(second, change);
        }
    }

    private void LogFailed(Exception exception, JobStateChange change)
    {
        using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
        {
            WriteFailed(logger, exception, change.RunId, change.State);
        }
    }

    private static JobTrigger TriggerOf(ApplyStateContext context)
    {
        if (Enum.TryParse<JobTrigger>(Parameter<string>(context, JobParameters.Trigger), out var trigger))
        {
            return trigger;
        }

        return Parameter<string>(context, JobParameters.RecurringJobId) is not null ? JobTrigger.Recurring : JobTrigger.Manual;
    }

    /// <summary>
    /// Hangfire's reason, except after a failure: Hangfire's text then holds the raw exception message, so the safe
    /// message is used ("Retry attempt 1 of 3: &lt;safe message&gt;" for an automatic retry).
    /// </summary>
    private static string? ReasonOf(IState state, JobFailure? failure)
    {
        if (failure is null)
        {
            return state.Reason;
        }

        if (state is ScheduledState && state.Reason?.StartsWith(RetryReasonPrefix, StringComparison.Ordinal) == true)
        {
            var colon = state.Reason.IndexOf(':', StringComparison.Ordinal);
            return (colon > 0 ? state.Reason[..colon] : RetryReasonPrefix) + ": " + failure.Message;
        }

        return failure.Message;
    }

    private static void SetAttempt(ApplyStateContext context, IWriteOnlyTransaction transaction, int attempt)
    {
        var value = SerializationHelper.Serialize(attempt, SerializationOption.User);
        if (transaction is JobStorageTransaction storageTransaction && context.Storage.HasFeature(JobStorageFeatures.Transaction.SetJobParameter))
        {
            storageTransaction.SetJobParameter(context.BackgroundJob.Id, JobParameters.Attempt, value);
        }
        else
        {
            context.Connection.SetJobParameter(context.BackgroundJob.Id, JobParameters.Attempt, value);
        }
    }

    private static T? Parameter<T>(ApplyStateContext context, string name, bool allowStale = true)
    {
        try
        {
            return context.GetJobParameter<T>(name, allowStale);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A parameter BB.Jobs did not write: use the default.
            return default;
        }
    }

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Hangfire state {NewState} applied to job {RunId} (was {OldState})")]
    private static partial void StateApplied(ILogger logger, string newState, string runId, string? oldState);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not record state {State} of job run {RunId}; trying once more")]
    private static partial void WriteRetried(ILogger logger, Exception exception, string runId, JobRunState state);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Could not record state {State} of job run {RunId} in the run history; Hangfire's state is kept and the run is repaired from it by the history reconciler")]
    private static partial void WriteFailed(ILogger logger, Exception exception, string runId, JobRunState state);
}
