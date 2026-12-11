using BB.Domain;
using Workflow.Application.Configuration;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Contracts.Commands;
using Workflow.Domain;

namespace Workflow.Application.Features;

/// <summary>
/// The rules of the Kafka door (docs/WORKFLOW-PLAN.md §6.5), in the one place every command passes. A command is
/// applied only when its client system is registered under <c>Workflow:Clients</c> and owns what the command names;
/// the person it acts for is heard only from a client with <c>MayActForPeople</c>; people are written only by a
/// client with <c>MayWriteDirectory</c>, under its own code. The client name is what the producer wrote: who may
/// write to the commands topic at all is the broker's rule (the topic ACL), not this class's.
/// </summary>
public sealed class CommandDoor(
    CaseService cases,
    JobService jobs,
    MessageService messages,
    DirectoryService directory,
    WorkflowOptions options)
{
    public async Task<Result> ApplyAsync(StartCase command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Registered(command.Client, out var client))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        return await cases.StartAsync(
            new StartCaseInput(
                command.DefinitionKey, command.BusinessKey, command.Scope, command.Version, command.VariablesJson, Person(client, command.ActingUserId), command.Client),
            cancellationToken);
    }

    public async Task<Result> ApplyAsync(CancelCase command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Registered(command.Client, out var client))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        return await CaseIdAsync(command.CaseId, command.DefinitionKey, command.Scope, command.BusinessKey, cancellationToken) is { } caseId
            ? await cases.CancelAsync(caseId, command.Reason, Person(client, command.ActingUserId), command.Client, cancellationToken)
            : Result.Failure(WorkflowErrors.Case.NotFound);
    }

    public async Task<Result> ApplyAsync(UpdateCaseVariables command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Registered(command.Client, out var client))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        return await CaseIdAsync(command.CaseId, command.DefinitionKey, command.Scope, command.BusinessKey, cancellationToken) is { } caseId
            ? await cases.SetVariablesAsync(caseId, command.VariablesJson, Person(client, command.ActingUserId), command.Client, cancellationToken)
            : Result.Failure(WorkflowErrors.Case.NotFound);
    }

    public async Task<Result> ApplyAsync(CompleteJob command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Registered(command.Client, out _)
            ? await jobs.CompleteAsync(command.JobId, command.ResultJson, command.Client, cancellationToken)
            : Result.Failure(WorkflowErrors.Client.Unknown);
    }

    public async Task<Result> ApplyAsync(FailJob command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Registered(command.Client, out _)
            ? await jobs.FailAsync(
                command.JobId,
                new JobFailure(command.ErrorCode, command.Message, command.Retry, command.Attempt > 0 ? command.Attempt : null),
                command.Client,
                cancellationToken)
            : Result.Failure(WorkflowErrors.Client.Unknown);
    }

    public async Task<Result> ApplyAsync(DeliverMessage command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Registered(command.Client, out var client))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        var input = new MessageInput(
            command.MessageId, command.Name, command.CaseId, command.DefinitionKey, command.BusinessKey, command.Scope, command.PayloadJson,
            Person(client, command.ActingUserId), command.Client);
        return await messages.DeliverAsync(input, cancellationToken);
    }

    public async Task<Result> ApplyAsync(UpsertPerson command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Registered(command.Client, out var client))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        if (!client.MayWriteDirectory)
        {
            return Result.Failure(WorkflowErrors.Client.NotOwner);
        }

        // The source of the row is the client itself, so a client never writes what another one said about a person.
        var person = new PersonRecord(
            command.Client,
            command.Subject,
            command.DisplayName,
            [.. (command.Groups ?? []).Select(group => (group.Code, group.Scope))],
            [.. (command.Managers ?? []).Select(manager => (manager.Relation, manager.Subject))]);
        return await directory.UpsertAsync(person, cancellationToken);
    }

    private bool Registered(string? code, out WorkflowClientOptions client)
    {
        client = null!;
        return code is not null && options.Clients.TryGetValue(code, out client!) && client is not null;
    }

    /// <summary>The person a command names is heard from a client that may act for people, and ignored from any other.</summary>
    private static Guid? Person(WorkflowClientOptions client, Guid? actingUserId) => client.MayActForPeople ? actingUserId : null;

    private async Task<Guid?> CaseIdAsync(Guid? caseId, string? definitionKey, string? scope, string? businessKey, CancellationToken cancellationToken) =>
        caseId ?? (definitionKey is not null && businessKey is not null
            ? await cases.FindOpenAsync(definitionKey, scope, businessKey, cancellationToken)
            : null);
}
