using Workflow.Contracts.Events;

namespace Platform.Workflow.Client;

/// <summary>A job the Workflow service asks this system to do, as its handler sees it.</summary>
public sealed record WorkflowJob(
    Guid JobId,
    string JobType,
    int Attempt,
    string InputJson,
    DateTime DeadlineUtc,
    Guid CaseId,
    Guid RootCaseId,
    string DefinitionKey,
    string? BusinessKey,
    string CommandKey)
{
    public static WorkflowJob Of(JobCreated created)
    {
        ArgumentNullException.ThrowIfNull(created);
        return new(
            created.JobId, created.JobType, created.Attempt, created.InputJson, created.DeadlineUtc,
            created.CaseId, created.RootCaseId, created.DefinitionKey, created.BusinessKey, created.CommandKey);
    }
}

/// <summary>What a handler answers: the result, a failure it decided on, or that it answers later.</summary>
public sealed record WorkflowJobResult
{
    private WorkflowJobResult()
    {
    }

    public bool IsCompleted { get; private init; }

    public bool IsDeferred { get; private init; }

    public string ResultJson { get; private init; } = "{}";

    public string? ErrorCode { get; private init; }

    public string? Message { get; private init; }

    public bool Retry { get; private init; }

    /// <summary>
    /// True when this is the last word of this system on the job: it is done, or it failed for good. A failure the
    /// service may offer again, and a job answered later, are not: the handler is asked again for those.
    /// </summary>
    public bool IsFinal => IsCompleted || (!IsDeferred && !Retry);

    /// <summary>The job is done; <paramref name="resultJson"/> is a JSON object the definition reads.</summary>
    public static WorkflowJobResult Completed(string resultJson = "{}") => new() { IsCompleted = true, ResultJson = resultJson };

    /// <summary>The job failed. With <paramref name="retry"/> the service offers it again after a while, while retries are left.</summary>
    public static WorkflowJobResult Failed(string errorCode, string? message = null, bool retry = true) =>
        new() { ErrorCode = errorCode, Message = message, Retry = retry };

    /// <summary>
    /// The handler only wrote the job down; a worker of this system does the work and sends <c>CompleteJob</c> or
    /// <c>FailJob</c> later, before the deadline of the job.
    /// </summary>
    public static WorkflowJobResult Deferred() => new() { IsDeferred = true };
}

/// <summary>
/// Does the jobs of one type. It runs inside the consume loop of this system: one short database transaction and
/// no slow call outside. Longer work is written down and answered later (<see cref="WorkflowJobResult.Deferred"/>).
/// <para>
/// <c>JobId</c> names the work; <c>Attempt</c> only counts how often the service has offered it. A handler is not
/// asked again for a job it finished (<see cref="IWorkflowJobLedger"/>). It is asked again for a job it failed with
/// retry, and for a deferred one whose answer did not come in time: there the handler itself looks up the job by
/// <c>JobId</c> in what it wrote down, and does not begin the work a second time.
/// </para>
/// </summary>
public interface IWorkflowJobHandler
{
    string JobType { get; }

    Task<WorkflowJobResult> HandleAsync(WorkflowJob job, CancellationToken cancellationToken);
}

/// <summary>
/// What this system has finished of the jobs it was asked to do, by <c>JobId</c>, in its own database.
/// <para>
/// The service offers a job again when an answer did not reach it in time: a new <c>JobCreated</c>, which is a new
/// event with a higher <c>Attempt</c> for the same <c>JobId</c>. The inbox of the consumer knows events, not jobs,
/// and lets it through. Without this ledger the handler would do the business work a second time: a second
/// reservation, a second payment. With it the dispatcher answers again what was answered, and the handler is not
/// called.
/// </para>
/// <para>
/// Implement it over a table of the system (the job id as primary key; done or failed; the result, the error code,
/// the message) and write it in the unit of work of the consumer: the business change, this row and the answer in
/// the outbox are saved together or not at all. A system that does jobs registers its implementation; the package
/// has none, because it has no database.
/// </para>
/// </summary>
public interface IWorkflowJobLedger
{
    /// <summary>The outcome kept for the job, or null when this system has not finished it.</summary>
    Task<WorkflowJobResult?> FindAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>Keeps the final outcome of the job in the current unit of work.</summary>
    void Keep(Guid jobId, WorkflowJobResult outcome);
}

/// <summary>
/// Hands a <c>JobCreated</c> event to the handler of its type and writes the answer to the outbox, in the unit of
/// work of the consumer. A job this system already finished is answered from the ledger and not done again. An
/// exception of a handler is not caught: the delivery is tried again by the consumer, and the service offers the job
/// again when its time runs out.
/// </summary>
public sealed class WorkflowJobDispatcher(IEnumerable<IWorkflowJobHandler> handlers, IWorkflowCommands commands, IWorkflowJobLedger ledger)
{
    private readonly Dictionary<string, IWorkflowJobHandler> _handlers = handlers.ToDictionary(handler => handler.JobType, StringComparer.Ordinal);

    /// <summary>The job types this system serves.</summary>
    public IReadOnlyCollection<string> JobTypes => _handlers.Keys;

    /// <summary>False when the job is of a type this system does not serve: the event is for another system.</summary>
    public async Task<bool> DispatchAsync(JobCreated created, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(created);
        if (!_handlers.TryGetValue(created.JobType, out var handler))
        {
            return false;
        }

        // The job id is the key of the work: whatever attempt the service is at, work that is finished is not done
        // again. The answer goes out once more, under the attempt the service now waits for.
        var result = await ledger.FindAsync(created.JobId, cancellationToken);
        if (result is null)
        {
            result = await handler.HandleAsync(WorkflowJob.Of(created), cancellationToken);
            if (result.IsFinal)
            {
                ledger.Keep(created.JobId, result);
            }
        }

        if (result.IsCompleted)
        {
            commands.CompleteJob(created.CommandKey, created.JobId, created.Attempt, result.ResultJson);
        }
        else if (!result.IsDeferred)
        {
            commands.FailJob(created.CommandKey, created.JobId, created.Attempt, result.ErrorCode ?? "Failed", result.Message, result.Retry);
        }

        return true;
    }
}
