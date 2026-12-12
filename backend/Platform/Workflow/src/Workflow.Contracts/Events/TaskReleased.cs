namespace Workflow.Contracts.Events;

/// <summary>
/// A task lost its holder and waits for one again (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Tasks"/>.
/// The first ten fields are those of every case, task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="TaskId">The task.</param>
/// <param name="PreviousAssignee">The person who held the task until now.</param>
/// <param name="Cause">What cleared the holder.</param>
public sealed record TaskReleased(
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
    Guid PreviousAssignee,
    string Cause);
