namespace Workflow.Contracts.Events;

/// <summary>
/// Work for a client system: an attempt of a job is offered (docs/plans/WORKFLOW-PLAN.md §6.2 and §6.4), on
/// <see cref="WorkflowTopics.Jobs"/>. Emitted for every attempt that is offered: the first one and each retry. The
/// client system answers with a <c>CompleteJob</c> or a <c>FailJob</c> command that repeats <paramref name="JobId"/>
/// and <paramref name="Attempt"/> and is keyed by <c>CommandKey</c>. The first ten fields are those of every case,
/// task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="JobId">The job.</param>
/// <param name="JobType">The type of work, as the definition names it; it starts with the owner of the definition.</param>
/// <param name="Attempt">The number of the attempt that is offered.</param>
/// <param name="InputJson">
/// The input the definition gives the job: a JSON object, as a string. It never holds a sensitive variable.
/// </param>
/// <param name="DeadlineUtc">Until when the engine waits for the outcome of this attempt (UTC).</param>
public sealed record JobCreated(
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
    Guid JobId,
    string JobType,
    int Attempt,
    string InputJson,
    DateTime DeadlineUtc);
