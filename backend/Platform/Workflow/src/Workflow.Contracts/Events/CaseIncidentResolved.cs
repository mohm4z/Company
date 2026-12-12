namespace Workflow.Contracts.Events;

/// <summary>
/// An incident of a case was closed (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. The first ten
/// fields are those of every case, task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="IncidentId">The incident, as <see cref="CaseIncidentRaised"/> named it.</param>
/// <param name="Resolution">
/// How it was closed: <c>Resolved</c>, <c>StepLeft</c>, <c>CaseClosed</c> or <c>Repaired</c>.
/// </param>
public sealed record CaseIncidentResolved(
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
    Guid IncidentId,
    string Resolution);
