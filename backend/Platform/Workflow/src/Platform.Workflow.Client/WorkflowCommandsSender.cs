using BB.Application.Messaging;
using Workflow.Contracts;
using Workflow.Contracts.Commands;

namespace Platform.Workflow.Client;

/// <summary>The code this system is registered under in the Workflow service (<c>Workflow:Clients:&lt;code&gt;</c>).</summary>
public sealed record WorkflowClientIdentity(string Code);

/// <summary>
/// Sends commands to the Workflow service. Every command is written to the outbox of the caller, so it leaves in
/// the transaction of the caller's own change; the answer is the id of the command, which a
/// <c>CommandRejected</c> event echoes when the service refuses it.
/// </summary>
public interface IWorkflowCommands
{
    Guid StartCase(string definitionKey, string businessKey, string variablesJson, Guid? actingUserId = null, string? scope = null, int? version = null);

    Guid DeliverMessage(string definitionKey, string businessKey, Guid messageId, string name, string payloadJson, Guid? actingUserId = null, string? scope = null);

    Guid UpdateCaseVariables(string definitionKey, string businessKey, string variablesJson, Guid? actingUserId = null, string? scope = null);

    Guid CancelCase(string definitionKey, string businessKey, string reason, Guid? actingUserId = null, string? scope = null);

    /// <summary>The result of a job. <paramref name="commandKey"/>, <paramref name="jobId"/> and <paramref name="attempt"/> are echoed from <c>JobCreated</c>.</summary>
    Guid CompleteJob(string commandKey, Guid jobId, int attempt, string resultJson);

    Guid FailJob(string commandKey, Guid jobId, int attempt, string errorCode, string? message, bool retry);

    /// <summary>A person with the groups and managers the processes of this system need, under this system's own source.</summary>
    Guid UpsertPerson(Guid subject, string? displayName, IReadOnlyList<PersonGroup> groups, IReadOnlyList<PersonManager> managers);

    Guid SetAvailability(Guid subject, bool? active = null, DateTimeOffset? awayFrom = null, DateTimeOffset? awayUntil = null, Guid? deputy = null);
}

/// <summary>The commands through the platform outbox, each under the key that keeps the commands of one case in order.</summary>
public sealed class OutboxWorkflowCommands(IOutbox outbox, WorkflowClientIdentity identity) : IWorkflowCommands
{
    private string Client => identity.Code;

    public Guid StartCase(string definitionKey, string businessKey, string variablesJson, Guid? actingUserId = null, string? scope = null, int? version = null)
    {
        var command = WorkflowCommands.StartCase(Client, definitionKey, businessKey, variablesJson, actingUserId, scope, version);
        outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command);
        return command.CommandId;
    }

    public Guid DeliverMessage(string definitionKey, string businessKey, Guid messageId, string name, string payloadJson, Guid? actingUserId = null, string? scope = null)
    {
        var command = WorkflowCommands.DeliverMessage(Client, definitionKey, businessKey, messageId, name, payloadJson, actingUserId, scope);
        outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command);
        return command.CommandId;
    }

    public Guid UpdateCaseVariables(string definitionKey, string businessKey, string variablesJson, Guid? actingUserId = null, string? scope = null)
    {
        var command = WorkflowCommands.UpdateCaseVariables(Client, definitionKey, businessKey, variablesJson, actingUserId, scope);
        outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command);
        return command.CommandId;
    }

    public Guid CancelCase(string definitionKey, string businessKey, string reason, Guid? actingUserId = null, string? scope = null)
    {
        var command = WorkflowCommands.CancelCase(Client, definitionKey, businessKey, reason, actingUserId, scope);
        outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command);
        return command.CommandId;
    }

    public Guid CompleteJob(string commandKey, Guid jobId, int attempt, string resultJson)
    {
        var command = WorkflowCommands.CompleteJob(Client, commandKey, jobId, attempt, resultJson);
        outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command);
        return command.CommandId;
    }

    public Guid FailJob(string commandKey, Guid jobId, int attempt, string errorCode, string? message, bool retry)
    {
        var command = WorkflowCommands.FailJob(Client, commandKey, jobId, attempt, errorCode, message, retry);
        outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command);
        return command.CommandId;
    }

    public Guid UpsertPerson(Guid subject, string? displayName, IReadOnlyList<PersonGroup> groups, IReadOnlyList<PersonManager> managers)
    {
        var command = WorkflowCommands.UpsertPerson(Client, subject, displayName, groups, managers);
        outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command);
        return command.CommandId;
    }

    public Guid SetAvailability(Guid subject, bool? active = null, DateTimeOffset? awayFrom = null, DateTimeOffset? awayUntil = null, Guid? deputy = null)
    {
        var command = WorkflowCommands.SetAvailability(Client, subject, active, awayFrom, awayUntil, deputy);
        outbox.Enqueue(WorkflowTopics.Commands, command.CommandKey, command);
        return command.CommandId;
    }
}
