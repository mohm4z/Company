namespace Workflow.Contracts.Commands;

/// <summary>
/// Delivers a message to a case, or to the case its definition key and business key name
/// (docs/plans/WORKFLOW-PLAN.md §6.3), on <see cref="WorkflowTopics.Commands"/>. Built with
/// <see cref="WorkflowCommands.DeliverMessage(string, string, string, Guid, string, string, Guid?, string?, Guid?)"/> or
/// <see cref="WorkflowCommands.DeliverMessage(string, string, Guid, Guid, string, string, Guid?, Guid?)"/>. It names its
/// case one way: by <paramref name="CaseId"/>, or by <paramref name="DefinitionKey"/> and
/// <paramref name="BusinessKey"/> with an optional <paramref name="Scope"/>. The first three fields are those of every
/// command (<see cref="StartCase"/>).
/// </summary>
/// <param name="MessageId">
/// The id the sender gives the message: one message is applied once, whatever door it comes through, and a message that
/// was refused may be sent again with the same id under a new <paramref name="CommandId"/>.
/// </param>
/// <param name="Name">The name of the message, as the definition declares it.</param>
/// <param name="CaseId">The case, when the sender names it by id; otherwise null.</param>
/// <param name="DefinitionKey">The key of the definition, when the sender names the case by key; otherwise null.</param>
/// <param name="BusinessKey">The business key of the case, when the sender names the case by key; otherwise null.</param>
/// <param name="Scope">With a definition key and a business key: the scope of the case; null for the default scope <c>*</c>.</param>
/// <param name="PayloadJson">The payload of the message: a JSON object, as a string.</param>
/// <param name="ActingUserId">
/// The person the client acts for, who becomes the starter when the message starts a case; null for nobody. Honoured
/// only from a client that may act for people.
/// </param>
public sealed record DeliverMessage(
    Guid CommandId,
    string Client,
    string CommandKey,
    Guid MessageId,
    string Name,
    Guid? CaseId,
    string? DefinitionKey,
    string? BusinessKey,
    string? Scope,
    string PayloadJson,
    Guid? ActingUserId) : IWorkflowCommand;
