namespace Workflow.Contracts.Events;

/// <summary>
/// A child case was started: a branch of a fork, or a called process (docs/plans/WORKFLOW-PLAN.md §6.2), on
/// <see cref="WorkflowTopics.Cases"/>. The first ten fields are those of every case, task and job event
/// (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="Scope">The scope of the case: a child inherits its root's.</param>
/// <param name="Step">The code of the step the case stands at.</param>
/// <param name="StartedBy">The starter of the root case, or null when nobody started it.</param>
/// <param name="Client">The client system that started the root case, when a client system did.</param>
public sealed record ChildCaseStarted(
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
    string Scope,
    string Step,
    Guid? StartedBy,
    string? Client);
