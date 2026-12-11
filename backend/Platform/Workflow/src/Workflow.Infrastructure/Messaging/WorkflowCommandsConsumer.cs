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

    protected override async Task<bool> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        // The base class saves once, together with the inbox row.
        services.GetRequiredService<CaseRunner>().DeferSave = true;
        // Every command passes the one door, which holds the rules of who may send what.
        var door = services.GetRequiredService<CommandDoor>();
        switch (eventType)
        {
            case nameof(StartCase):
            {
                var command = Read<StartCase>(payload);
                Answer(services, await door.ApplyAsync(command, cancellationToken), command.CommandId, eventType, command.CommandKey, command.Client);
                return true;
            }

            case nameof(CancelCase):
            {
                var command = Read<CancelCase>(payload);
                Answer(services, await door.ApplyAsync(command, cancellationToken), command.CommandId, eventType, command.CommandKey, command.Client);
                return true;
            }

            case nameof(UpdateCaseVariables):
            {
                var command = Read<UpdateCaseVariables>(payload);
                Answer(services, await door.ApplyAsync(command, cancellationToken), command.CommandId, eventType, command.CommandKey, command.Client);
                return true;
            }

            case nameof(CompleteJob):
            {
                var command = Read<CompleteJob>(payload);
                Answer(services, await door.ApplyAsync(command, cancellationToken), command.CommandId, eventType, command.CommandKey, command.Client);
                return true;
            }

            case nameof(FailJob):
            {
                var command = Read<FailJob>(payload);
                Answer(services, await door.ApplyAsync(command, cancellationToken), command.CommandId, eventType, command.CommandKey, command.Client);
                return true;
            }

            case nameof(DeliverMessage):
            {
                var command = Read<DeliverMessage>(payload);
                Answer(services, await door.ApplyAsync(command, cancellationToken), command.CommandId, eventType, command.CommandKey, command.Client);
                return true;
            }

            case nameof(UpsertPerson):
            {
                var command = Read<UpsertPerson>(payload);
                Answer(services, await door.ApplyAsync(command, cancellationToken), command.CommandId, eventType, command.CommandKey, command.Client);
                return true;
            }

            default:
                return false;
        }
    }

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
