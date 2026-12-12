namespace Workflow.Contracts.Events;

/// <summary>
/// A child case — a branch or a called process — was cancelled (docs/plans/WORKFLOW-PLAN.md §6.2), on
/// <see cref="WorkflowTopics.Cases"/>. The first ten fields are those of every case, task and job event
/// (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="Reason">Why the child was cancelled.</param>
public sealed record ChildCaseCancelled(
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
