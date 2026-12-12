namespace Workflow.Contracts.Commands;

/// <summary>
/// Reports that the work of a job is done (docs/plans/WORKFLOW-PLAN.md §6.3 and §6.4), on
/// <see cref="WorkflowTopics.Commands"/>. Built with <see cref="WorkflowCommands.CompleteJob"/>. Its
/// <paramref name="CommandKey"/> is the <c>CommandKey</c> of the <c>JobCreated</c> event that offered the job. The first
/// three fields are those of every command (<see cref="StartCase"/>).
/// </summary>
/// <param name="JobId">The job, as <c>JobCreated</c> named it.</param>
/// <param name="Attempt">The attempt the work was done for, as <c>JobCreated</c> numbered it.</param>
/// <param name="ResultJson">The result of the work: a JSON object, as a string.</param>
public sealed record CompleteJob(
    Guid CommandId,
    string Client,
    string CommandKey,
    Guid JobId,
    int Attempt,
    string ResultJson) : IWorkflowCommand;
