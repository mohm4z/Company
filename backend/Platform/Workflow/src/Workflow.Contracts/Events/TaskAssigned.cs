namespace Workflow.Contracts.Events;

/// <summary>
/// A task got a holder: by a claim, an allocation, a direct assignment, a delegation or a reassignment
/// (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Tasks"/>. The first ten fields are those of every case,
/// task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="TaskId">The task.</param>
/// <param name="Assignee">The person who holds the task now.</param>
/// <param name="OnBehalfOf">The person the holder stands in for, when the holder is a deputy; otherwise null.</param>
/// <param name="Cause">What set the holder.</param>
public sealed record TaskAssigned(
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
    Guid Assignee,
    Guid? OnBehalfOf,
    string Cause);
