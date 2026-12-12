namespace Workflow.Contracts.Commands;

/// <summary>
/// Starts a case of a definition (docs/plans/WORKFLOW-PLAN.md §6.3), on <see cref="WorkflowTopics.Commands"/>. Built with
/// <see cref="WorkflowCommands.StartCase"/>. The first three fields are the ones every command carries; they are
/// described here once.
/// </summary>
/// <param name="CommandId">
/// Set once, when the command is created, and kept when it is delivered again: the service applies a command once.
/// </param>
/// <param name="Client">
/// The code of the client system that sends the command. The service applies a command only for a registered client
/// that owns what the command names.
/// </param>
/// <param name="CommandKey">
/// The Kafka key of the command; the sender passes it to its outbox unchanged. For a start:
/// <see cref="WorkflowKeys.Case(string, string)"/>.
/// </param>
/// <param name="DefinitionKey">The key of the definition to start a case of.</param>
/// <param name="BusinessKey">What the case is about, in the words of the sender: required, at most 128 characters.</param>
/// <param name="Scope">The scope of the case; null for the default scope <c>*</c>.</param>
/// <param name="Version">The number of the version to start on; null for the live version.</param>
/// <param name="VariablesJson">The variables of the case: a JSON object, as a string.</param>
/// <param name="ActingUserId">
/// The person the client acts for, who becomes the starter of the case; null for nobody. Honoured only from a client
/// that may act for people.
/// </param>
public sealed record StartCase(
    Guid CommandId,
    string Client,
    string CommandKey,
    string DefinitionKey,
    string BusinessKey,
    string? Scope,
    int? Version,
    string VariablesJson,
    Guid? ActingUserId) : IWorkflowCommand;
