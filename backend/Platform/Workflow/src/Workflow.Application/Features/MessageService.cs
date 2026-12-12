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
        if (input.Scope?.Length is 0 or > 100) return WorkflowErrors.Message.PayloadInvalid with { Field = "scope" };
        var requestKey = "msg:" + input.MessageId.ToString("D");
        if (await store.WasAppliedAsync(requestKey, cancellationToken))
        {
            return new DeliveryDto(DeliveryDto.Duplicate, null);
        }

        // A payload may be kept for a case that is not there yet: it is held to the limit of the case data at the door.
        if (input.MessageId == Guid.Empty
            || (input.PayloadJson is { } text && System.Text.Encoding.UTF8.GetByteCount(text) > options.Engine.MaxDataBytes)
            || !CaseRunner.TryReadMap(input.PayloadJson, out var payload))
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
            store.Add(applied);
            var run = await runner.RunAsync(
                open,
                input.Client,
                null,
                (context, work) =>
                {
                    var delivered = CaseEngine.Deliver(context, work, message);
                    if (delivered.IsFailure)
                    {
                        return Result.Failure([.. delivered.Errors]);
                    }

                    outcome = delivered.Value;
                    return Result.Success();
                },
                cancellationToken, fact: new ParkedFact(ParkedFact.Delivery, message.MessageId, message.Payload.ToJson(), message.Name),
                named: payload.Values);
            if (run.IsFailure)
            {
                // A refusal writes nothing, so a refused message can be sent again with the same id.
                store.Discard();
                return Result.Failure<DeliveryDto>([.. run.Errors]);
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

        var sender = input.Sender is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        var engine = await runner.ContextAsync(definition, scope, input.Client, sender is null ? [] : [sender.Id], [], cancellationToken, payload.Values);
        if (input.Client is { } client && !engine.Definition.AllowsClient(client))
        {
            return WorkflowErrors.Client.NotOwner;
        }

        var problems = CaseEngine.Problems(engine.Definition, message, out var declaration);
        if (problems.Length > 0 || declaration is null)
        {
            return Result.Failure<DeliveryDto>(problems);
        }

        if (declaration.Starts is not null)
        {
            var kept = await store.KeptForKeyAsync(definition.Key, scope, input.BusinessKey!, cancellationToken);
            var started = CaseEngine.StartByMessage(engine, message, new StartRequest(input.BusinessKey, scope, OrderedMap<DataValue>.Empty, sender) { Kept = kept });
            if (started.IsFailure)
            {
                store.Discard();
                return Result.Failure<DeliveryDto>([.. started.Errors]);
            }

            store.Add(applied);
            await runner.CommitAsync(started.Value, isNew: true, cancellationToken);
            return new DeliveryDto(DeliveryDto.Started, started.Value.Case.Id);
        }

        if (declaration.EffectiveWhenNotAwaited == WhenNotAwaited.Refuse)
        {
            return WorkflowErrors.Message.NotAwaited;
        }

        var keepFor = declaration.KeepFor is LiteralDuration literal ? literal.Period.Total : options.Messages.GetKeepFor();
        store.Add(KeptMessage.ForKey(input.MessageId, input.Name, definition.Key, scope, input.BusinessKey!, message.Payload.ToJson(), runner.Now, keepFor));
        store.Add(applied);
        await runner.SaveAsync(cancellationToken);
        return new DeliveryDto(nameof(DeliveryOutcome.Kept), null);
    }
}

/// <summary>What the background rounds do to one case, each in its own unit of work.</summary>
public sealed class TimerService(IWorkflowStore store, CaseRunner runner)
{
    public async Task<bool> OfferDeferredAsync(KeptMessage message, CancellationToken cancellationToken)
    {
        if (message.DeferredForCaseId is not { } receiver) return false;
        var result = await runner.RunAsync(receiver, null, null,
            (context, work) => CaseEngine.OfferDeferred(context, work, message.Id), cancellationToken,
            fact: new ParkedFact(ParkedFact.Delivery, message.MessageId, message.Payload, message.Name));
        return result.IsSuccess;
    }

    /// <summary>Fires one due timer of a case. A timer that is no longer pending is left alone.</summary>
    public async Task<Result> FireAsync(Guid caseId, Guid timerId, CancellationToken cancellationToken, string? claim = null)
    {
        var run = await runner.RunAsync(caseId, null, null, (context, work) =>
            claim is null || work.Timers.Any(timer => timer.Id == timerId && timer.LeaseOwner == claim && timer.LeaseUntil > context.Now)
                ? CaseEngine.FireTimer(context, work, timerId)
                : Result.Failure(WorkflowErrors.Job.LeaseLost), cancellationToken, fact: new ParkedFact(ParkedFact.DueTimer, timerId));
        return run.IsSuccess ? Result.Success() : Result.Failure([.. run.Errors]);
    }

    /// <summary>Record the failed claim and its terminal incident in a single save.</summary>
    public Task<Result<(CaseWork Work, EngineContext Context)>> PostponeAsync(Guid caseId, Guid timerId, string claim,
        TimeSpan backoff, TimeSpan maximum, int maxAttempts, string error, CancellationToken cancellationToken) =>
        runner.RunAsync(caseId, null, null, (context, work) =>
        {
            var timer = work.Timers.FirstOrDefault(candidate => candidate.Id == timerId && candidate.IsPending
                && candidate.LeaseOwner == claim && candidate.LeaseUntil > context.Now);
            if (timer is null)
            {
                return Result.Failure(WorkflowErrors.Job.LeaseLost);
            }

            timer.Postpone(context.Now, backoff, maximum, maxAttempts, error);
            return timer.Status == TimerStatus.Failed ? CaseEngine.GiveUpTimer(context, work, timerId, error) : Result.Success();
        }, cancellationToken);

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

        var run = await runner.RunAsync(caseId, null, null, (context, work) => CaseEngine.Adopt(context, work, kept), cancellationToken);
        return run.IsSuccess;
    }

    /// <summary>Offers the messages a tree keeps to its open cases again; true when one of them was taken.</summary>
    public async Task<bool> OfferKeptAsync(Guid rootCaseId, CancellationToken cancellationToken)
    {
        var taken = false;
        var run = await runner.RunAsync(rootCaseId, null, null, (context, work) =>
        {
            var waiting = work.Root.Messages.Count(message => message.ExpiresAt > context.Now);
            var offered = CaseEngine.OfferKept(context, work);
            taken = offered.IsSuccess && work.Root.Messages.Count(message => message.ExpiresAt > context.Now) < waiting;

            // Nothing taken is answered as a refusal, so that the runner writes nothing: a pass that changes nothing
            // must not raise the version of a case under the people who work on it.
            return offered.IsSuccess && !taken ? Result.Failure(WorkflowErrors.Message.NotAwaited) : offered;
        }, cancellationToken);
        return run.IsSuccess && taken;
    }
}
