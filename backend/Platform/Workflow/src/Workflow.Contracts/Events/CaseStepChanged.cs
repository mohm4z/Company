namespace Workflow.Contracts.Events;

/// <summary>
/// A case moved from one step to another (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. Emitted
/// for every case: a root, a branch, a called process. The first ten fields are those of every case, task and job
/// event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="FromStep">The code of the step the case left.</param>
/// <param name="ToStep">The code of the step the case entered.</param>
/// <param name="Transition">The code of the transition the case took; null when it moved without one.</param>
/// <param name="Trigger">
/// What moved the case: the name of the trigger, for example <c>Act</c>, <c>TimerFired</c> or <c>Move</c>.
/// </param>
public sealed record CaseStepChanged(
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
    string FromStep,
    string ToStep,
    string? Transition,
    string Trigger);
