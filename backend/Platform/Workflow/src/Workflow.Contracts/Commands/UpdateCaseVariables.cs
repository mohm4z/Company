namespace Workflow.Contracts.Commands;

/// <summary>
/// Writes variables of a case (docs/plans/WORKFLOW-PLAN.md §6.3), on <see cref="WorkflowTopics.Commands"/>. Built with
/// <see cref="WorkflowCommands.UpdateCaseVariables(string, string, string, string, Guid?, string?, Guid?)"/> or
/// <see cref="WorkflowCommands.UpdateCaseVariables(string, string, Guid, string, Guid?, Guid?)"/>. It names its case
/// one way: by <paramref name="CaseId"/>, or by <paramref name="DefinitionKey"/> and <paramref name="BusinessKey"/>
/// with an optional <paramref name="Scope"/>. The first three fields are those of every command
/// (<see cref="StartCase"/>).
/// </summary>
/// <param name="CaseId">The case, when the sender names it by id; otherwise null.</param>
/// <param name="DefinitionKey">The key of the definition, when the sender names the case by key; otherwise null.</param>
/// <param name="BusinessKey">The business key of the case, when the sender names the case by key; otherwise null.</param>
/// <param name="Scope">With a definition key and a business key: the scope of the case; null for the default scope <c>*</c>.</param>
/// <param name="VariablesJson">The variables to write: a JSON object of declared keys, as a string.</param>
/// <param name="ActingUserId">
/// The person the client acts for; null for nobody. Honoured only from a client that may act for people.
/// </param>
public sealed record UpdateCaseVariables(
    Guid CommandId,
    string Client,
    string CommandKey,
    Guid? CaseId,
    string? DefinitionKey,
    string? BusinessKey,
    string? Scope,
    string VariablesJson,
    Guid? ActingUserId) : IWorkflowCommand;
