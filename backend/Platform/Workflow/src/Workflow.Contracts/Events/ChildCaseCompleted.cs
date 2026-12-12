namespace Workflow.Contracts.Events;

/// <summary>
/// A child case reached an end step: the end of a branch or of a called process, never of its root
/// (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. The first ten fields are those of every case,
/// task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="Outcome">The outcome of the end step the child reached.</param>
public sealed record ChildCaseCompleted(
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
    string Outcome);
