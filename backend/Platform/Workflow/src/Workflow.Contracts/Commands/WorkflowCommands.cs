namespace Workflow.Contracts.Commands;

/// <summary>
/// Builds the commands a client system sends to the Workflow service (docs/plans/WORKFLOW-PLAN.md §6.3). A factory sets the
/// <c>CommandId</c> once and the <c>CommandKey</c> by the rule of the plan, and the sender enqueues the result through
/// its own outbox, in the transaction of its business change:
/// <c>outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command)</c>.
/// <para>
/// A command that names its case by definition key and business key is keyed by
/// <see cref="WorkflowKeys.Case(string, string)"/>. A command that names a case or a job by id takes the
/// <c>CommandKey</c> of the event that told the sender about it: one string for the whole case tree, so a later command
/// never passes an earlier one. A directory command is keyed by its subject.
/// </para>
/// <para>
/// <c>client</c> is the code the sender is registered under. <c>commandId</c> is for a caller that already has an id
/// for the command; without it the factory makes one.
/// </para>
/// </summary>
public static class WorkflowCommands
{
    /// <summary>Starts a case of <paramref name="definitionKey"/> for <paramref name="businessKey"/>.</summary>
    public static StartCase StartCase(
        string client,
        string definitionKey,
        string businessKey,
        string variablesJson,
        Guid? actingUserId = null,
        string? scope = null,
        int? version = null,
        Guid? commandId = null) =>
        new(
            IdOf(commandId), client, WorkflowKeys.Case(definitionKey, businessKey),
            definitionKey, businessKey, scope, version, variablesJson, actingUserId);

    /// <summary>Delivers a message to the case that <paramref name="definitionKey"/> and <paramref name="businessKey"/> name.</summary>
    public static DeliverMessage DeliverMessage(
        string client,
        string definitionKey,
        string businessKey,
        Guid messageId,
        string name,
        string payloadJson,
        Guid? actingUserId = null,
        string? scope = null,
        Guid? commandId = null) =>
        new(
            IdOf(commandId), client, WorkflowKeys.Case(definitionKey, businessKey),
            messageId, name, CaseId: null, definitionKey, businessKey, scope, payloadJson, actingUserId);

    /// <summary>
    /// Delivers a message to the case <paramref name="caseId"/>; <paramref name="commandKey"/> is the <c>CommandKey</c>
    /// of an event of that case.
    /// </summary>
    public static DeliverMessage DeliverMessage(
        string client,
        string commandKey,
        Guid caseId,
        Guid messageId,
        string name,
        string payloadJson,
        Guid? actingUserId = null,
        Guid? commandId = null) =>
        new(
            IdOf(commandId), client, commandKey,
            messageId, name, caseId, DefinitionKey: null, BusinessKey: null, Scope: null, payloadJson, actingUserId);

    /// <summary>
    /// Reports the work of a job as done; <paramref name="commandKey"/>, <paramref name="jobId"/> and
    /// <paramref name="attempt"/> are those of the <c>JobCreated</c> event.
    /// </summary>
    public static CompleteJob CompleteJob(
        string client,
        string commandKey,
        Guid jobId,
        int attempt,
        string resultJson,
        Guid? commandId = null) =>
        new(IdOf(commandId), client, commandKey, jobId, attempt, resultJson);

    /// <summary>
    /// Reports an attempt of a job as failed; <paramref name="commandKey"/>, <paramref name="jobId"/> and
    /// <paramref name="attempt"/> are those of the <c>JobCreated</c> event.
    /// </summary>
    public static FailJob FailJob(
        string client,
        string commandKey,
        Guid jobId,
        int attempt,
        string errorCode,
        string? message,
        bool retry,
        Guid? commandId = null) =>
        new(IdOf(commandId), client, commandKey, jobId, attempt, errorCode, message, retry);

    /// <summary>Cancels the case that <paramref name="definitionKey"/> and <paramref name="businessKey"/> name.</summary>
    public static CancelCase CancelCase(
        string client,
        string definitionKey,
        string businessKey,
        string reason,
        Guid? actingUserId = null,
        string? scope = null,
        Guid? commandId = null) =>
        new(
            IdOf(commandId), client, WorkflowKeys.Case(definitionKey, businessKey),
            CaseId: null, definitionKey, businessKey, scope, reason, actingUserId);

    /// <summary>
    /// Cancels the case <paramref name="caseId"/>; <paramref name="commandKey"/> is the <c>CommandKey</c> of an event
    /// of that case.
    /// </summary>
    public static CancelCase CancelCase(
        string client,
        string commandKey,
        Guid caseId,
        string reason,
        Guid? actingUserId = null,
        Guid? commandId = null) =>
        new(
            IdOf(commandId), client, commandKey,
            caseId, DefinitionKey: null, BusinessKey: null, Scope: null, reason, actingUserId);

    /// <summary>Writes variables of the case that <paramref name="definitionKey"/> and <paramref name="businessKey"/> name.</summary>
    public static UpdateCaseVariables UpdateCaseVariables(
        string client,
        string definitionKey,
        string businessKey,
        string variablesJson,
        Guid? actingUserId = null,
        string? scope = null,
        Guid? commandId = null) =>
        new(
            IdOf(commandId), client, WorkflowKeys.Case(definitionKey, businessKey),
            CaseId: null, definitionKey, businessKey, scope, variablesJson, actingUserId);

    /// <summary>
    /// Writes variables of the case <paramref name="caseId"/>; <paramref name="commandKey"/> is the <c>CommandKey</c>
    /// of an event of that case.
    /// </summary>
    public static UpdateCaseVariables UpdateCaseVariables(
        string client,
        string commandKey,
        Guid caseId,
        string variablesJson,
        Guid? actingUserId = null,
        Guid? commandId = null) =>
        new(
            IdOf(commandId), client, commandKey,
            caseId, DefinitionKey: null, BusinessKey: null, Scope: null, variablesJson, actingUserId);

    /// <summary>Tells the directory the groups and the managers the sender knows for a person.</summary>
    public static UpsertPerson UpsertPerson(
        string client,
        Guid subject,
        string? displayName,
        IReadOnlyList<PersonGroup> groups,
        IReadOnlyList<PersonManager> managers,
        Guid? commandId = null) =>
        new(IdOf(commandId), client, WorkflowKeys.Person(subject), subject, displayName, groups, managers);

    /// <summary>Tells the directory whether a person is active, when the person is away and who stands in.</summary>
    public static SetAvailability SetAvailability(
        string client,
        Guid subject,
        bool? active = null,
        DateTimeOffset? awayFrom = null,
        DateTimeOffset? awayUntil = null,
        Guid? deputy = null,
        Guid? commandId = null) =>
        new(IdOf(commandId), client, WorkflowKeys.Person(subject), subject, active, awayFrom, awayUntil, deputy);

    // The id is made here, once, so that a command that is sent or delivered again is still the same command. This
    // project references nothing and runs inside the sender, so the id cannot come from a port of the service.
    private static Guid IdOf(Guid? commandId) => commandId ?? Guid.NewGuid();
}
