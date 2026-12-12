namespace Workflow.Contracts.Events;

/// <summary>
/// A root case reached an end step (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. A branch and a
/// called process never emit it (theirs is <see cref="ChildCaseCompleted"/>), so a client system can set the status of
/// its record from <paramref name="Outcome"/>. The first ten fields are those of every case, task and job event
/// (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="Outcome">The outcome of the end step the case reached.</param>
public sealed record CaseCompleted(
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
