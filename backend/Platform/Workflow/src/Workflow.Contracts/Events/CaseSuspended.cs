namespace Workflow.Contracts.Events;

/// <summary>
/// A case was suspended (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. Emitted for every case
/// whose status the suspension changed, never for the root alone. The first ten fields are those of every case, task
/// and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="Reason">Why the case was suspended.</param>
public sealed record CaseSuspended(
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
