using System.Collections.Concurrent;
using BB.Observability.Errors;
using Hangfire.States;

namespace BB.Jobs.Execution;

/// <summary>The Hangfire job parameters BB.Jobs keeps on every run (HF_JOB_PARAMETER).</summary>
internal static class JobParameters
{
    /// <summary><see cref="History.JobTrigger"/> by name.</summary>
    public const string Trigger = "Jobs.Trigger";

    /// <summary>The run's operation id (a GUID), created with the run.</summary>
    public const string OperationId = "Jobs.OperationId";

    /// <summary>The operator who asked for the run.</summary>
    public const string RequestedBy = "Jobs.RequestedBy";

    /// <summary>Attempts started so far; counted by the history filter when the run enters Processing.</summary>
    public const string Attempt = "Jobs.Attempt";

    /// <summary>Set by Hangfire's recurring scheduler on the jobs it creates.</summary>
    public const string RecurringJobId = "RecurringJobId";
}

/// <summary>
/// The error id, safe message and error code of a failed attempt, carried from the dispatcher (on the exception) through the retry
/// filter (<see cref="JobFailureHandoff"/>) to the history filter, all in the process that ran the attempt.
/// </summary>
internal sealed record JobFailure(string? ErrorId, string Message, string? Code = null)
{
    private const string ErrorIdKey = "BB.Jobs.ErrorId";
    private const string MessageKey = "BB.Jobs.SafeMessage";
    private const string CodeKey = "BB.Jobs.ErrorCode";

    public static void Attach(Exception exception, ErrorId errorId, string safeMessage, string code)
    {
        exception.Data[ErrorIdKey] = errorId.Value;
        exception.Data[MessageKey] = safeMessage;
        exception.Data[CodeKey] = code;
    }

    public static JobFailure FromException(Exception exception) => new(
        exception.Data[ErrorIdKey] as string,
        exception.Data[MessageKey] as string ?? JobErrorMessages.Sanitize(exception),
        exception.Data[CodeKey] as string ?? JobErrorMessages.CodeOf(exception));

    /// <summary>The failure behind a state change: the one handed over by the election, or the Failed state's exception.</summary>
    public static JobFailure? Find(JobFailure? handedOver, IState state)
    {
        if (handedOver is not null)
        {
            return handedOver;
        }

        return state is FailedState { Exception: { } exception } ? FromException(exception) : null;
    }
}

/// <summary>
/// Hands a failed attempt's error id and safe message from <see cref="DefinitionRetryFilter"/> (state election, where the
/// exception is known) to <see cref="History.JobHistoryStateFilter"/> (state applied, where a retry's Scheduled state no
/// longer carries it). Hangfire's election custom data cannot carry it: a worker's state change has none (the dictionary
/// is null). Election and application of one state change run in the same call, so the hand-over is by job id and the
/// applying filter always takes (removes) the entry.
/// </summary>
internal sealed class JobFailureHandoff
{
    private readonly ConcurrentDictionary<string, JobFailure> _failures = new(StringComparer.Ordinal);

    public void Put(string jobId, JobFailure failure) => _failures[jobId] = failure;

    public JobFailure? Take(string jobId) => _failures.TryRemove(jobId, out var failure) ? failure : null;
}
