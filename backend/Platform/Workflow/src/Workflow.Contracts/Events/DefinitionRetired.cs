namespace Workflow.Contracts.Events;

/// <summary>
/// A version of a definition was retired: it is no longer the live version of its key and scope, and the cases that
/// run on it keep it (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Definitions"/>, keyed by
/// <paramref name="DefinitionKey"/>. It is about no case: it has no case fields and no <c>CaseSeq</c>.
/// </summary>
/// <param name="DefinitionId">The retired version.</param>
/// <param name="DefinitionKey">The key of the definition.</param>
/// <param name="Scope">The scope the version belongs to; <c>*</c> is the default scope.</param>
/// <param name="Version">The number of the version within its key and scope.</param>
/// <param name="OccurredAtUtc">When it was retired (UTC).</param>
public sealed record DefinitionRetired(
    Guid DefinitionId,
    string DefinitionKey,
    string Scope,
    int Version,
    DateTime OccurredAtUtc);
