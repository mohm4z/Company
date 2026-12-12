using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.History;
using Hangfire;
using Hangfire.States;

namespace BB.Jobs.Scheduling;

/// <summary>Who asked for a run and why.</summary>
/// <param name="Trigger">Null: <see cref="JobTrigger.Manual"/> for run now, <see cref="JobTrigger.Scheduled"/> for run at.</param>
/// <param name="RequestedBy">The operator's user id (JOB_RUNS.REQUESTED_BY); null for the system.</param>
/// <param name="OperationId">Null: a new one. Give one to tie the run to a business operation.</param>
public sealed record JobRunRequest(JobTrigger? Trigger = null, string? RequestedBy = null, Guid? OperationId = null);

/// <summary>
/// Starts and steers runs (docs/plans/BACKGROUND-JOBS-PLAN.md §5 <c>Scheduling/</c>): run now, run at, retry, cancel. The
/// management API (J5) and later the JOB_REQUESTS pump (D14) call it; nothing outside BB.Jobs sees Hangfire.
/// </summary>
public interface IJobScheduler
{
    /// <summary>Queues a run of <paramref name="definitionId"/> now. Returns the run id.</summary>
    /// <exception cref="UnknownJobDefinitionException">No such definition.</exception>
    /// <exception cref="JobInputException">The input is not the definition's input type or breaks its rules.</exception>
    string Enqueue(string definitionId, object? input = null, JobRunRequest? request = null);

    /// <summary>Schedules a run for <paramref name="runAtUtc"/> (a past time runs at once). Returns the run id.</summary>
    string Schedule(string definitionId, DateTimeOffset runAtUtc, object? input = null, JobRunRequest? request = null);

    /// <summary>Queues a Failed or Cancelled run again, same run id and operation id. False when the run is in another state.</summary>
    bool Retry(string runId, string? requestedBy = null);

    /// <summary>
    /// Cancels a Scheduled, Queued or Running run (a running job's token is cancelled within
    /// <c>Jobs:Server:CancellationCheckInterval</c>). False when the run is in another state.
    /// </summary>
    bool Cancel(string runId, string? requestedBy = null);
}

/// <summary><see cref="IJobScheduler"/> on Hangfire's client.</summary>
internal sealed class JobScheduler(JobDefinitionRegistry registry, IBackgroundJobClientV2 client, JobStorage storage) : IJobScheduler
{
    public string Enqueue(string definitionId, object? input = null, JobRunRequest? request = null)
    {
        var (definition, json) = Prepare(definitionId, input);
        return client.Create(
            DispatcherJob.Create(definition.Id, json, definition.Queue),
            new EnqueuedState(definition.Queue),
            Parameters(request, JobTrigger.Manual));
    }

    public string Schedule(string definitionId, DateTimeOffset runAtUtc, object? input = null, JobRunRequest? request = null)
    {
        var (definition, json) = Prepare(definitionId, input);
        return client.Create(
            DispatcherJob.Create(definition.Id, json, definition.Queue),
            new ScheduledState(runAtUtc.UtcDateTime),
            Parameters(request, JobTrigger.Scheduled));
    }

    public bool Retry(string runId, string? requestedBy = null)
    {
        var current = CurrentState(runId);
        if (current is not (HangfireStates.Failed or HangfireStates.Deleted))
        {
            return false;
        }

        return client.ChangeState(runId, new EnqueuedState { Reason = By("Retried", requestedBy) }, current);
    }

    public bool Cancel(string runId, string? requestedBy = null)
    {
        var current = CurrentState(runId);
        if (current is not (HangfireStates.Scheduled or HangfireStates.Enqueued or HangfireStates.Awaiting or HangfireStates.Processing))
        {
            return false;
        }

        return client.ChangeState(runId, new DeletedState { Reason = By("Cancelled", requestedBy) }, current);
    }

    private (JobDefinition Definition, string Json) Prepare(string definitionId, object? input)
    {
        if (!registry.TryGetRegistration(definitionId, out var registration))
        {
            throw new UnknownJobDefinitionException(definitionId);
        }

        return (registration.Definition, JobInput.Serialize(registration.InputType, input));
    }

    private string? CurrentState(string runId)
    {
        using var connection = storage.GetConnection();
        return connection.GetStateData(runId)?.Name;
    }

    private static Dictionary<string, object> Parameters(JobRunRequest? request, JobTrigger defaultTrigger)
    {
        var parameters = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [JobParameters.Trigger] = (request?.Trigger ?? defaultTrigger).ToString(),
            [JobParameters.OperationId] = (request?.OperationId ?? Guid.NewGuid()).ToString(),
        };
        if (request?.RequestedBy is { Length: > 0 } requestedBy)
        {
            parameters[JobParameters.RequestedBy] = requestedBy;
        }

        return parameters;
    }

    private static string By(string action, string? requestedBy) =>
        string.IsNullOrWhiteSpace(requestedBy) ? action : $"{action} by {requestedBy}";
}
