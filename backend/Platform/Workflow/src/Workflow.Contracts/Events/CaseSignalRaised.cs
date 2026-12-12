namespace Workflow.Contracts.Events;

/// <summary>
/// A process tells the client systems something in their own words: the definition raised a signal
/// (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. The first ten fields are those of every case,
/// task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="Type">The type of the signal, as the definition names it.</param>
/// <param name="PayloadJson">
/// The payload the definition gives the signal: a JSON object, as a string. It never holds a sensitive variable.
/// </param>
public sealed record CaseSignalRaised(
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
    string Type,
    string PayloadJson);
