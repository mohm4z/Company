namespace Workflow.Contracts.Events;

/// <summary>
/// The answer to a command the service refused (docs/plans/WORKFLOW-PLAN.md §6.2 and §6.3), on
/// <see cref="WorkflowTopics.Cases"/>, keyed by <paramref name="CommandKey"/>. It belongs to no case: it has no case
/// fields and no <c>CaseSeq</c>. A refused command is never retried, and a command that was applied is not answered.
/// </summary>
/// <param name="CommandId">The <c>CommandId</c> of the refused command.</param>
/// <param name="CommandType">The type of the refused command: the name of its record, e.g. <c>StartCase</c>.</param>
/// <param name="CommandKey">The <c>CommandKey</c> the command carried.</param>
/// <param name="Client">The client system that sent the command.</param>
/// <param name="Codes">Why it was refused: the stable error codes of the service.</param>
/// <param name="OccurredAtUtc">When it was refused (UTC).</param>
public sealed record CommandRejected(
    Guid CommandId,
    string CommandType,
    string CommandKey,
    string Client,
    IReadOnlyList<string> Codes,
    DateTime OccurredAtUtc);
