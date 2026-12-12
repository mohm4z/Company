namespace Workflow.Contracts.Events;

/// <summary>
/// A task for a person was created (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Tasks"/>. The first ten
/// fields are those of every case, task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="TaskId">The task.</param>
/// <param name="Step">The code of the step the task belongs to.</param>
/// <param name="QueueCode">The code of the queue the task is in; null for a task without a queue.</param>
/// <param name="DueAtUtc">When the task is due (UTC); null for a task without a deadline.</param>
public sealed record TaskCreated(
    Guid CaseId,
    Guid RootCaseId,
    Guid? ParentCaseId,
    string? BranchCode,
    string DefinitionKey,
    int DefinitionVersion,
    string? BusinessKey,
    string CommandKey,
    long CaseSeq,
    DateTime OccurredAtUtc,
    Guid TaskId,
    string Step,
    string? QueueCode,
    DateTime? DueAtUtc);
