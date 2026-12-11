using BB.Domain;
using Workflow.Application.Cases;
using Workflow.Application.Configuration;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Contracts.Commands;
using Workflow.Domain;
using Workflow.Domain.Cases;

namespace Workflow.Application.Features;

/// <summary>
/// The rules of the Kafka door (docs/WORKFLOW-PLAN.md §6.5), in the one place every command passes. A command is
/// applied only when its client system is registered under <c>Workflow:Clients</c> and owns what the command names;
/// the person it acts for is heard only from a client with <c>MayActForPeople</c>; people are written only by a
/// client with <c>MayWriteDirectory</c>, under its own code. The client name is what the producer wrote: who may
/// write to the commands topic at all is the broker's rule (the topic ACL), not this class's.
/// <para>
/// A command is applied once (§6.4): what it changed and the receipt <c>cmd:&lt;Client&gt;:&lt;CommandId&gt;</c> are
/// written by one save, so the same command in a new envelope, at any later time, changes nothing. A refusal leaves
/// no receipt, and a message keeps its own receipt by its <c>MessageId</c>.
/// </para>
/// </summary>
public sealed class CommandDoor(
    CaseService cases,
    JobService jobs,
    MessageService messages,
    DirectoryService directory,
    IWorkflowStore store,
    CaseRunner runner,
    WorkflowOptions options)
{
    public async Task<Result> ApplyAsync(StartCase command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Registered(command.Client, out var client))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        var input = new StartCaseInput(
            command.DefinitionKey, command.BusinessKey, command.Scope, command.Version, command.VariablesJson, Person(client, command.ActingUserId), command.Client);
        return await OnceAsync(command.Client, command.CommandId, async () => await cases.StartAsync(input, cancellationToken), cancellationToken);
    }

    public async Task<Result> ApplyAsync(CancelCase command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Registered(command.Client, out var client))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        return await OnceAsync(
            command.Client,
            command.CommandId,
            async () => await CaseIdAsync(command.CaseId, command.DefinitionKey, command.Scope, command.BusinessKey, cancellationToken) is { } caseId
                ? await cases.CancelAsync(caseId, command.Reason, Person(client, command.ActingUserId), command.Client, cancellationToken)
                : Result.Failure(WorkflowErrors.Case.NotFound),
            cancellationToken);
    }

    public async Task<Result> ApplyAsync(UpdateCaseVariables command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Registered(command.Client, out var client))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        return await OnceAsync(
            command.Client,
            command.CommandId,
            async () => await CaseIdAsync(command.CaseId, command.DefinitionKey, command.Scope, command.BusinessKey, cancellationToken) is { } caseId
                ? await cases.SetVariablesAsync(caseId, command.VariablesJson, Person(client, command.ActingUserId), command.Client, cancellationToken)
                : Result.Failure(WorkflowErrors.Case.NotFound),
            cancellationToken);
    }

    public async Task<Result> ApplyAsync(CompleteJob command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Registered(command.Client, out _)
            ? await OnceAsync(
                command.Client,
                command.CommandId,
                async () => await jobs.CompleteAsync(command.JobId, command.ResultJson, command.Client, cancellationToken),
                cancellationToken)
            : Result.Failure(WorkflowErrors.Client.Unknown);
    }

    public async Task<Result> ApplyAsync(FailJob command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var failure = new JobFailure(command.ErrorCode, command.Message, command.Retry, command.Attempt > 0 ? command.Attempt : null);
        return Registered(command.Client, out _)
            ? await OnceAsync(
                command.Client,
                command.CommandId,
                async () => await jobs.FailAsync(command.JobId, failure, command.Client, pull: false, cancellationToken),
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
        return await OnceAsync(command.Client, command.CommandId, async () => await directory.UpsertAsync(person, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Applies a command of a registered client once. The receipt is added after the command was accepted and before
    /// the save, so one transaction holds both: the consumer's save with its inbox row, or this method's own save
    /// when nobody else saves. Two writers of one receipt meet on its primary key; the loser's whole save fails, and
    /// its next attempt finds the receipt.
    /// </summary>
    private async Task<Result> OnceAsync(string client, Guid commandId, Func<Task<Result>> apply, CancellationToken cancellationToken)
    {
        if (commandId == Guid.Empty)
        {
            return Result.Failure(WorkflowErrors.Client.CommandIdRequired);
        }

        var receipt = $"cmd:{client}:{commandId:D}";
        if (await store.WasAppliedAsync(receipt, cancellationToken))
        {
            return Result.Success();
        }

        var deferred = runner.DeferSave;
        runner.DeferSave = true;
        try
        {
            var result = await apply();
            if (result.IsSuccess)
            {
                store.Add(new AppliedRequest(receipt, runner.Now));
            }

            // A refusal left nothing to save, except the incident of a data error, which is kept without a receipt.
            if (!deferred)
            {
                await store.SaveAsync(cancellationToken);
            }

            return result;
        }
        finally
        {
            runner.DeferSave = deferred;
        }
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
