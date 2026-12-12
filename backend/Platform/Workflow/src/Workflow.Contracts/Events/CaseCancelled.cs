namespace Workflow.Contracts.Events;

/// <summary>
/// A root case was cancelled (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. Each of its open
/// children emits <see cref="ChildCaseCancelled"/>. The first ten fields are those of every case, task and job event
/// (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="Reason">Why the case was cancelled.</param>
public sealed record CaseCancelled(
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
    string Reason);
