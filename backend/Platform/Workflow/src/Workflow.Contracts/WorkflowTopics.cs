namespace Workflow.Contracts;

/// <summary>
/// Kafka topics of the Workflow service (docs/plans/WORKFLOW-PLAN.md §6.2 and §6.3). Producers and consumers reference these
/// constants, never a string copy. The service publishes the first four and reads the last one. Every event goes to
/// exactly one topic: the one that names it here.
/// </summary>
public static class WorkflowTopics
{
    /// <summary>
    /// What happened to a case. Root cases: <see cref="Events.CaseStarted"/>, <see cref="Events.CaseCompleted"/>,
    /// <see cref="Events.CaseCancelled"/>. Child cases (a branch or a called process): <see cref="Events.ChildCaseStarted"/>,
    /// <see cref="Events.ChildCaseCompleted"/>, <see cref="Events.ChildCaseCancelled"/>. Every case:
    /// <see cref="Events.CaseStepChanged"/>, <see cref="Events.CaseSuspended"/>, <see cref="Events.CaseResumed"/>,
    /// <see cref="Events.CaseVersionChanged"/>, <see cref="Events.CaseIncidentRaised"/>,
    /// <see cref="Events.CaseIncidentResolved"/>, <see cref="Events.CaseSignalRaised"/>. And
    /// <see cref="Events.CommandRejected"/>, the answer to a command the service refused. Key = the root case id
    /// (<see cref="WorkflowKeys.Event"/>; for a refused command: the command's own key), so the events of a whole case
    /// tree stay in sequence. Consumers: the client services.
    /// </summary>
    public const string Cases = "workflow.cases.v1";

    /// <summary>
    /// What happened to a task: <see cref="Events.TaskCreated"/>, <see cref="Events.TaskAssigned"/> (a holder was set),
    /// <see cref="Events.TaskReleased"/> (the holder was cleared), <see cref="Events.TaskCompleted"/>,
    /// <see cref="Events.TaskCancelled"/>, <see cref="Events.TaskOverdue"/>, <see cref="Events.TaskEscalated"/> and
    /// <see cref="Events.TaskNotificationRequested"/>, a request to notify someone. Key = the root case id
    /// (<see cref="WorkflowKeys.Event"/>). Consumers: the client services that follow the human work of their cases.
    /// </summary>
    public const string Tasks = "workflow.tasks.v1";

    /// <summary>
    /// Work the engine hands to another service: <see cref="Events.JobCreated"/> (once more for each retry) and
    /// <see cref="Events.JobCancelled"/>. Key = the root case id (<see cref="WorkflowKeys.Event"/>). Consumers: the
    /// services that perform the job types.
    /// </summary>
    public const string Jobs = "workflow.jobs.v1";

    /// <summary>
    /// A version of a definition changed its state: <see cref="Events.DefinitionPublished"/>,
    /// <see cref="Events.DefinitionRetired"/>. Key = definition key. Consumers: the client services that follow the
    /// processes they own.
    /// </summary>
    public const string Definitions = "workflow.definitions.v1";

    /// <summary>
    /// Commands in: <see cref="Workflow.Contracts.Commands.StartCase"/>,
    /// <see cref="Workflow.Contracts.Commands.DeliverMessage"/>, <see cref="Workflow.Contracts.Commands.CompleteJob"/>,
    /// <see cref="Workflow.Contracts.Commands.FailJob"/>, <see cref="Workflow.Contracts.Commands.CancelCase"/>,
    /// <see cref="Workflow.Contracts.Commands.UpdateCaseVariables"/>, and the directory updates
    /// <see cref="Workflow.Contracts.Commands.UpsertPerson"/> and
    /// <see cref="Workflow.Contracts.Commands.SetAvailability"/>. A client service builds a command with
    /// <see cref="Workflow.Contracts.Commands.WorkflowCommands"/> and enqueues it through its own outbox, in the
    /// transaction of its business change. One key for each case tree: <see cref="WorkflowKeys.Case(string, string)"/>
    /// for the start, then the <c>CommandKey</c> its events carry (the same string); a directory update is keyed by the
    /// subject (<see cref="WorkflowKeys.Person"/>). Consumer: the Workflow service only.
    /// </summary>
    public const string Commands = "workflow.commands.v1";
}
