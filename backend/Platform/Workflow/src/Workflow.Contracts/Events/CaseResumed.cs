namespace Workflow.Contracts.Events;

/// <summary>
/// A suspended case runs again (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. Emitted for every
/// case whose status the resumption changed, never for the root alone. It carries the fields of every case, task and
/// job event (<see cref="CaseStarted"/>) and none of its own.
/// </summary>
public sealed record CaseResumed(
    Guid CaseId,
    Guid RootCaseId,
    Guid? ParentCaseId,
    string? BranchCode,
    string DefinitionKey,
    int DefinitionVersion,
    string? BusinessKey,
    string CommandKey,
    long CaseSeq,
    DateTime OccurredAtUtc);
