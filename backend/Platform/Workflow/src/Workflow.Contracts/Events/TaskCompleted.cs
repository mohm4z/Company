namespace Workflow.Contracts.Events;

/// <summary>
/// A person completed a task by taking one of its actions (docs/plans/WORKFLOW-PLAN.md §6.2), on
/// <see cref="WorkflowTopics.Tasks"/>. The first ten fields are those of every case, task and job event
/// (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="TaskId">The task.</param>
/// <param name="Outcome">The code of the action (the transition) the task was completed with.</param>
/// <param name="CompletedBy">The person who completed it.</param>
/// <param name="OnBehalfOf">The person that one stood in for, when a deputy completed it; otherwise null.</param>
public sealed record TaskCompleted(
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
    string Outcome,
    Guid CompletedBy,
    Guid? OnBehalfOf);
