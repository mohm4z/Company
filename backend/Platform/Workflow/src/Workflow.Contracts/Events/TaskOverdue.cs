namespace Workflow.Contracts.Events;

/// <summary>
/// A task passed its due time (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Tasks"/>. The first ten fields
/// are those of every case, task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="TaskId">The task.</param>
/// <param name="DueAtUtc">When the task was due (UTC).</param>
public sealed record TaskOverdue(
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
    DateTime DueAtUtc);
