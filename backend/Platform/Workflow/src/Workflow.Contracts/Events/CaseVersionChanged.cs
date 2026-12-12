namespace Workflow.Contracts.Events;

/// <summary>
/// A running case was moved to another version of its definition (docs/plans/WORKFLOW-PLAN.md §6.2), on
/// <see cref="WorkflowTopics.Cases"/>. The first ten fields are those of every case, task and job event
/// (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="FromVersion">The version the case was on.</param>
/// <param name="ToVersion">The version the case is on now.</param>
/// <param name="PlanId">The migration plan that moved it.</param>
public sealed record CaseVersionChanged(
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
    int FromVersion,
    int ToVersion,
    Guid PlanId);
