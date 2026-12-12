namespace Workflow.Contracts.Events;

/// <summary>
/// An entry of a task's escalation chain fired (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Tasks"/>. The
/// first ten fields are those of every case, task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="TaskId">The task.</param>
/// <param name="Entry">The index of the entry in the escalation chain of the task's step.</param>
/// <param name="Action">What the entry does: notify, reassign or move.</param>
public sealed record TaskEscalated(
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
    int Entry,
    string Action);
