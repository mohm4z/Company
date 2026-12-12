using BB.Domain;
using Workflow.Application.Cases;
using Workflow.Application.Configuration;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;
using Workflow.Domain.Rules;

namespace Workflow.Application.Features;

/// <summary>
/// A named message for a case: addressed by the id of the case, or by a definition key with a business key. The
/// message id makes it one business message whatever the door: a second delivery of it changes nothing.
/// </summary>
public sealed record MessageInput(
    Guid MessageId,
    string Name,
    Guid? CaseId,
    string? DefinitionKey,
    string? BusinessKey,
    string? Scope,
    string? PayloadJson,
    Guid? Sender,
    string? Client);

public sealed class MessageService(IWorkflowStore store, CaseRunner runner, WorkflowOptions options)
{
    public async Task<Result<DeliveryDto>> DeliverAsync(MessageInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var requestKey = "msg:" + input.MessageId.ToString("D");
        if (await store.WasAppliedAsync(requestKey, cancellationToken))
        {
            return new DeliveryDto(DeliveryDto.Duplicate, null);
        }

        if (input.MessageId == Guid.Empty || !runner.Fits(input.PayloadJson) || !CaseRunner.TryReadMap(input.PayloadJson, out var payload))
        {
            return WorkflowErrors.Message.PayloadInvalid;
        }

        var message = new IncomingMessage(input.MessageId, input.Name, new DataMap(payload));
        var scope = input.Scope ?? Definition.DefaultScope;
        var applied = new AppliedRequest(requestKey, runner.Now);
        var caseId = input.CaseId;
        if (caseId is null)
        {
            // A message never finds its case by a business key alone: the definition key comes with it.
            if (input.DefinitionKey is null || input.BusinessKey is null || !CaseService.IsBusinessKey(input.BusinessKey))
            {
                return WorkflowErrors.Case.BusinessKeyRequired;
            }

            caseId = await store.FindOpenCaseIdAsync($"{input.DefinitionKey}|{scope}|{input.BusinessKey}", cancellationToken);
        }

        if (caseId is { } open)
        {
            var outcome = DeliveryOutcome.Applied;
            var faulted = false;
            var run = await runner.RunFactAsync(
                open,
                input.Client,
                (context, work) =>
                {
                    var delivered = CaseEngine.Deliver(context, work, message);
                    if (delivered.IsFailure)
                    {
                        return Result.Failure([.. delivered.Errors]);
                    }

                    // With its receipt, in the same save: a redelivery is a duplicate.
                    store.Keep(applied);
                    outcome = delivered.Value;
                    return Result.Success();
                },
                (context, work) =>
                {
                    // A data error of the case does not refuse the message: it is parked for every case that waits
                    // for it, with its receipt, so a redelivery is a duplicate and nothing is applied twice.
                    var parked = CaseEngine.ParkDelivery(context, work, message);
                    if (parked.IsSuccess)
                    {
                        store.Add(applied);
                        outcome = DeliveryOutcome.Kept;
                        faulted = true;
                    }

                    return parked;
                },
                cancellationToken);
            if (run.IsFailure)
            {
                // A refusal writes nothing, so a refused message can be sent again with the same id.
                store.Discard();
                return Result.Failure<DeliveryDto>([.. run.Errors]);
            }

            if (faulted && !runner.DeferSave)
            {
                // The cases that can take it do so now; the one that cannot keeps its row, with an incident on itself.
                await runner.ContinueAsync(run.Value.Work, cancellationToken);
            }

            return new DeliveryDto(outcome.ToString(), open);
        }

        // No open case for the key: the live definition says whether the message opens one, waits for one, or is refused.
        var definition = await store.FindLiveDefinitionAsync(input.DefinitionKey!, scope, cancellationToken)
            ?? await store.FindLiveDefinitionAsync(input.DefinitionKey!, Definition.DefaultScope, cancellationToken);
        if (definition is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        if (input.Client is { } client && !runner.Owns(client, definition))
        {
            return WorkflowErrors.Client.NotOwner;
        }

        var sender = input.Sender is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        var engine = await runner.ContextAsync(definition, scope, input.Client, sender is null ? [] : [sender.Id], [], cancellationToken);
        var problems = CaseEngine.Problems(engine.Definition, message, out var declaration);
        if (problems.Length > 0 || declaration is null)
        {
            return Result.Failure<DeliveryDto>(problems);
        }

        if (declaration.Starts is not null)
        {
            var kept = await store.KeptForKeyAsync(definition.Key, scope, input.BusinessKey!, cancellationToken);
            var started = CaseEngine.StartByMessage(engine, message, new StartRequest(input.BusinessKey, scope, OrderedMap<DataValue>.Empty, sender) { Kept = kept });

            // A rule asked for the manager of a person the message names: their links are loaded, and the case starts again.
            for (var round = 0; round < 2 && await runner.LearnManagersAsync(engine, cancellationToken); round++)
            {
                store.Discard();
                kept = await store.KeptForKeyAsync(definition.Key, scope, input.BusinessKey!, cancellationToken);
                started = CaseEngine.StartByMessage(engine, message, new StartRequest(input.BusinessKey, scope, OrderedMap<DataValue>.Empty, sender) { Kept = kept });
            }

            if (started.IsFailure)
            {
                store.Discard();
                return Result.Failure<DeliveryDto>([.. started.Errors]);
            }

            store.Add(applied);
            var committed = await runner.CommitAsync(started.Value, isNew: true, cancellationToken);
            return committed.IsSuccess
                ? new DeliveryDto(DeliveryDto.Started, started.Value.Case.Id)
                : Result.Failure<DeliveryDto>([.. committed.Errors]);
        }

        if (declaration.EffectiveWhenNotAwaited == WhenNotAwaited.Refuse)
        {
            return WorkflowErrors.Message.NotAwaited;
        }

        var keepFor = declaration.KeepFor is LiteralDuration literal ? literal.Period.Total : options.Messages.GetKeepFor();
        store.Add(KeptMessage.ForKey(input.MessageId, input.Name, definition.Key, scope, input.BusinessKey!, message.Payload.ToJson(), runner.Now, keepFor));
        store.Add(applied);
        var saved = await runner.SaveCheckedAsync(cancellationToken);
        return saved.IsSuccess ? new DeliveryDto(nameof(DeliveryOutcome.Kept), null) : Result.Failure<DeliveryDto>([.. saved.Errors]);
    }
}

/// <summary>What the background rounds do to one case, each in its own unit of work.</summary>
public sealed class TimerService(IWorkflowStore store, CaseRunner runner)
{
    /// <summary>
    /// Fires one due timer of a case for the worker round that claimed it. A timer that is no longer pending, or
    /// that this claim no longer holds, is left alone.
    /// </summary>
    public async Task<Result> FireAsync(Guid caseId, Guid timerId, string claim, CancellationToken cancellationToken)
    {
        var run = await runner.RunAsync(caseId, null, null, (context, work) => CaseEngine.FireTimer(context, work, timerId, claim), cancellationToken);
        return run.IsSuccess ? Result.Success() : Result.Failure([.. run.Errors]);
    }

    /// <summary>
    /// The last allowed attempt of a timer failed: the timer stops being tried and an incident on its case says so,
    /// in one save. Only the round that holds the timer gives it up.
    /// </summary>
    public async Task<Result> GiveUpAsync(Guid caseId, Guid timerId, string claim, string? error, CancellationToken cancellationToken)
    {
        var run = await runner.RunAsync(caseId, null, null, (context, work) => CaseEngine.GiveUpTimer(context, work, timerId, error, claim), cancellationToken);
        return run.IsSuccess ? Result.Success() : Result.Failure([.. run.Errors]);
    }

    /// <summary>
    /// Messages kept for a business key before its case existed come under the case that is open for the key now.
    /// False when no case is open for it yet.
    /// </summary>
    public async Task<bool> AdoptKeptAsync(string definitionKey, string scope, string businessKey, CancellationToken cancellationToken)
    {
        if (await store.FindOpenCaseIdAsync($"{definitionKey}|{scope}|{businessKey}", cancellationToken) is not { } caseId)
        {
            return false;
        }

        var kept = await store.KeptForKeyAsync(definitionKey, scope, businessKey, cancellationToken);
        if (kept.Count == 0)
        {
            return false;
        }

        var run = await runner.RunOnceAsync(caseId, (context, work) => CaseEngine.Adopt(context, work, kept), cancellationToken);
        return run.IsSuccess;
    }

    /// <summary>
    /// The kept messages of a tree are offered again to its cases: an offer that no step entry made, because a
    /// condition came to hold without a move, is made here. True when a case took one; otherwise nothing is written.
    /// </summary>
    public async Task<bool> OfferKeptAsync(Guid rootId, CancellationToken cancellationToken)
    {
        var run = await runner.RunAsync(rootId, null, null, CaseEngine.OfferKept, cancellationToken);
        return run.IsSuccess;
    }
}
