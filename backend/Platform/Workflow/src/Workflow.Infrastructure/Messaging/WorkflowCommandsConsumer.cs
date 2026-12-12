using System.Text.Json;
using BB.Application.Messaging;
using BB.Domain;
using BB.Messaging;
using BB.Messaging.Inbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Workflow.Application.Cases;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Contracts;
using Workflow.Contracts.Commands;
using Workflow.Contracts.Events;
using Workflow.Domain;
using Workflow.Infrastructure.Persistence;

namespace Workflow.Infrastructure.Messaging;

/// <summary>
/// The Kafka door of the service: client systems send commands on <see cref="WorkflowTopics.Commands"/>. Each is
/// applied once (the platform inbox), in one transaction with its events, and only when <see cref="CommandDoor"/>
/// lets its client system do what it asks; a refusal is answered with
/// <see cref="CommandRejected"/> instead of an exception, so a bad command never blocks its partition.
/// </summary>
internal sealed class WorkflowCommandsConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<WorkflowCommandsConsumer> logger)
    : KafkaInboxConsumer<WorkflowDbContext>(scopeFactory, options, timeProvider, logger)
{
    private readonly TimeProvider _time = timeProvider;

    protected override string Topic => WorkflowTopics.Commands;

    /// <summary>
    /// The commands the service applies, by name. This table is the whole of it: a command that is not here is not
    /// applied, so the catalog of the topic and the client package may name these and no other (a test holds both).
    /// </summary>
    private static readonly Dictionary<string, Func<CommandDoor, string, CancellationToken, Task<Applied>>> Handlers = new(StringComparer.Ordinal)
    {
        [nameof(StartCase)] = async (door, payload, cancellationToken) =>
        {
            var command = Read<StartCase>(payload);
            return new(await door.ApplyAsync(command, cancellationToken), command.CommandId, command.CommandKey, command.Client);
        },
        [nameof(CancelCase)] = async (door, payload, cancellationToken) =>
        {
            var command = Read<CancelCase>(payload);
            return new(await door.ApplyAsync(command, cancellationToken), command.CommandId, command.CommandKey, command.Client);
        },
        [nameof(UpdateCaseVariables)] = async (door, payload, cancellationToken) =>
        {
            var command = Read<UpdateCaseVariables>(payload);
            return new(await door.ApplyAsync(command, cancellationToken), command.CommandId, command.CommandKey, command.Client);
        },
        [nameof(CompleteJob)] = async (door, payload, cancellationToken) =>
        {
            var command = Read<CompleteJob>(payload);
            return new(await door.ApplyAsync(command, cancellationToken), command.CommandId, command.CommandKey, command.Client);
        },
        [nameof(FailJob)] = async (door, payload, cancellationToken) =>
        {
            var command = Read<FailJob>(payload);
            return new(await door.ApplyAsync(command, cancellationToken), command.CommandId, command.CommandKey, command.Client);
        },
        [nameof(DeliverMessage)] = async (door, payload, cancellationToken) =>
        {
            var command = Read<DeliverMessage>(payload);
            return new(await door.ApplyAsync(command, cancellationToken), command.CommandId, command.CommandKey, command.Client);
        },
        [nameof(UpsertPerson)] = async (door, payload, cancellationToken) =>
        {
            var command = Read<UpsertPerson>(payload);
            return new(await door.ApplyAsync(command, cancellationToken), command.CommandId, command.CommandKey, command.Client);
        },
    };

    /// <summary>The names of the commands the service applies.</summary>
    public static IReadOnlyCollection<string> Handled => Handlers.Keys;

    protected override async Task<bool> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (!Handlers.TryGetValue(eventType, out var apply))
        {
            return false;
        }

        // The base class saves once, together with the inbox row.
        services.GetRequiredService<CaseRunner>().DeferSave = true;

        // Every command passes the one door, which holds the rules of who may send what.
        var applied = await apply(services.GetRequiredService<CommandDoor>(), payload, cancellationToken);
        Answer(services, applied.Result, applied.CommandId, eventType, applied.CommandKey, applied.Client);
        return true;
    }

    /// <summary>What became of a command, with what its answer needs.</summary>
    private sealed record Applied(Result Result, Guid CommandId, string CommandKey, string Client);

    private static T Read<T>(string payload) =>
        JsonSerializer.Deserialize<T>(payload, MessageHeaders.JsonOptions) ?? throw new JsonException($"Empty {typeof(T).Name} payload.");

    /// <summary>A refused command is answered on the cases topic, under the command's own key.</summary>
    private void Answer(IServiceProvider services, Result result, Guid commandId, string commandType, string commandKey, string client)
    {
        if (result.IsSuccess)
        {
            return;
        }

        var codes = result.Errors.Select(error => error.Code).Distinct(StringComparer.Ordinal).ToArray();
        services.GetRequiredService<IOutbox>().Enqueue(
            WorkflowTopics.Cases,
            commandKey,
            new CommandRejected(commandId, commandType, commandKey, client, codes, _time.GetUtcNow().UtcDateTime));
    }
}
