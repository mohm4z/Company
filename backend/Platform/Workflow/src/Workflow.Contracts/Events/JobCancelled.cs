namespace Workflow.Contracts.Events;

/// <summary>
/// A job is no longer wanted: its step was left or its case closed (docs/plans/WORKFLOW-PLAN.md §6.2), on
/// <see cref="WorkflowTopics.Jobs"/>. The first ten fields are those of every case, task and job event
/// (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="JobId">The job, as <see cref="JobCreated"/> named it.</param>
public sealed record JobCancelled(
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
    Guid JobId);
