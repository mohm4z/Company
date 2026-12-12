namespace Workflow.Application.Models;

/// <summary>
/// What waits in the database at one moment: what an operator looks at when the service answers and work does not
/// move. The measures of the service are fed from it, and <c>GET /v1/operations/backlog</c> answers it.
/// </summary>
/// <param name="At">When it was read.</param>
/// <param name="TimersDue">Pending timers whose time has come and that no round has fired yet.</param>
/// <param name="OldestTimerDueAt">The due time of the oldest of them; none when no timer is due.</param>
/// <param name="TimersFailed">Timers that failed too often and wait for an operator.</param>
/// <param name="Jobs">The open jobs by type: offered, waiting for another attempt, or taken by a worker.</param>
/// <param name="Queues">The tasks nobody holds, by queue.</param>
/// <param name="TasksOverdue">Open tasks past their due time.</param>
/// <param name="Incidents">The open incidents by kind.</param>
/// <param name="KeptMessages">Messages kept for a case that has not taken them yet.</param>
public sealed record Backlog(
    DateTime At,
    int TimersDue,
    DateTime? OldestTimerDueAt,
    int TimersFailed,
    IReadOnlyList<JobBacklog> Jobs,
    IReadOnlyList<QueueBacklog> Queues,
    int TasksOverdue,
    IReadOnlyList<IncidentBacklog> Incidents,
    int KeptMessages);

public sealed record JobBacklog(string JobType, int Open, DateTime OldestCreatedAt);

public sealed record QueueBacklog(string DefinitionKey, string QueueCode, int Waiting, DateTime OldestCreatedAt);

public sealed record IncidentBacklog(string Kind, int Open);

/// <summary>The backlog as the API answers it: ages in whole seconds at the moment it was read.</summary>
public sealed record BacklogDto(
    DateTime AtUtc,
    int TimersDue,
    long OldestTimerDueSeconds,
    int TimersFailed,
    IReadOnlyList<JobBacklogDto> Jobs,
    IReadOnlyList<QueueBacklogDto> Queues,
    int TasksOverdue,
    IReadOnlyList<IncidentBacklogDto> Incidents,
    int KeptMessages)
{
    public static BacklogDto Of(Backlog backlog)
    {
        ArgumentNullException.ThrowIfNull(backlog);
        return new BacklogDto(
            backlog.At,
            backlog.TimersDue,
            Age(backlog.At, backlog.OldestTimerDueAt),
            backlog.TimersFailed,
            [.. backlog.Jobs.Select(job => new JobBacklogDto(job.JobType, job.Open, Age(backlog.At, job.OldestCreatedAt)))],
            [.. backlog.Queues.Select(queue => new QueueBacklogDto(queue.DefinitionKey, queue.QueueCode, queue.Waiting, Age(backlog.At, queue.OldestCreatedAt)))],
            backlog.TasksOverdue,
            [.. backlog.Incidents.Select(incident => new IncidentBacklogDto(incident.Kind, incident.Open))],
            backlog.KeptMessages);
    }

    private static long Age(DateTime at, DateTime? since) => since is { } moment ? Math.Max(0, (long)(at - moment).TotalSeconds) : 0;
}

public sealed record JobBacklogDto(string JobType, int Open, long OldestSeconds);

public sealed record QueueBacklogDto(string DefinitionKey, string QueueCode, int Waiting, long OldestWaitingSeconds);

public sealed record IncidentBacklogDto(string Kind, int Open);
