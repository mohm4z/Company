namespace Workflow.Contracts.Events;

/// <summary>
/// An incident was opened on a case: something an operator has to repair (docs/plans/WORKFLOW-PLAN.md §6.2), on
/// <see cref="WorkflowTopics.Cases"/>. The first ten fields are those of every case, task and job event
/// (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="IncidentId">The incident.</param>
/// <param name="Kind">
/// The kind of incident: <c>MoveFailed</c>, <c>NobodyResolved</c>, <c>JobRetriesExhausted</c> or <c>TimerFailing</c>.
/// </param>
/// <param name="Cause">The data error behind a <c>MoveFailed</c> incident; null for the other kinds.</param>
public sealed record CaseIncidentRaised(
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
    string Kind,
    string? Cause);
