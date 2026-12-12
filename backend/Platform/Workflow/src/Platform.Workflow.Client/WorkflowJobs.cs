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
/// </summary>
public interface IWorkflowJobHandler
{
    string JobType { get; }

    Task<WorkflowJobResult> HandleAsync(WorkflowJob job, CancellationToken cancellationToken);
}

/// <summary>
/// Hands a <c>JobCreated</c> event to the handler of its type and writes the answer to the outbox, in the unit of
/// work of the consumer. An exception of a handler is not caught: the delivery is tried again by the consumer, and
/// the service offers the job again when its time runs out.
/// </summary>
public sealed class WorkflowJobDispatcher(IEnumerable<IWorkflowJobHandler> handlers, IWorkflowCommands commands)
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

        var result = await handler.HandleAsync(WorkflowJob.Of(created), cancellationToken);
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
