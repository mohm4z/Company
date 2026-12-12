namespace Workflow.Contracts.Events;

/// <summary>
/// A root case was started (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Cases"/>. A branch and a called
/// process never emit it: theirs is <see cref="ChildCaseStarted"/>. The first ten fields are the ones every case, task
/// and job event carries; they are described here once.
/// </summary>
/// <param name="CaseId">The case the event is about.</param>
/// <param name="RootCaseId">
/// The root of that case's tree; the case itself when it is a root. The event is keyed by it
/// (<see cref="WorkflowKeys.Event"/>), so the events of one tree keep their sequence inside each topic.
/// </param>
/// <param name="ParentCaseId">The case that forked or called this one; null for a root case.</param>
/// <param name="BranchCode">The code of the branch the case runs when a fork created it; otherwise null.</param>
/// <param name="DefinitionKey">The key of the definition the case runs.</param>
/// <param name="DefinitionVersion">The version of that definition the case is on.</param>
/// <param name="BusinessKey">
/// What the case is about, in the words of its client system; null when the case was started without one. A child case
/// carries its root's.
/// </param>
/// <param name="CommandKey">
/// The Kafka key a client system gives its next command for this case tree: <see cref="WorkflowKeys.Case(string, string)"/>
/// of the root, on the events of its children too, and <see cref="WorkflowKeys.Case(string, Guid)"/> for a root that was
/// started without a business key. Never null or empty.
/// </param>
/// <param name="CaseSeq">
/// Counts the events of this case on this topic without a gap, so a reader of one topic can see that an event is
/// missing. Each of the three topics has its own count.
/// </param>
/// <param name="OccurredAtUtc">When it happened (UTC).</param>
/// <param name="Scope">The scope the case got at its start; <c>*</c> is the default scope.</param>
/// <param name="Step">The code of the step the case stands at.</param>
/// <param name="StartedBy">The person who started the case, or null: a starter is a person or nobody, never a service.</param>
/// <param name="Client">The client system that started the case, when a client system did.</param>
public sealed record CaseStarted(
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
    string Scope,
    string Step,
    Guid? StartedBy,
    string? Client);
