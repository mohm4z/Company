using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BB.Application.Messaging;
using BB.Domain;
using BB.Messaging;
using BB.Messaging.Inbox;
using KafkaRecord = Confluent.Kafka.ConsumeResult<string, string>;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Oracle.ManagedDataAccess.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Workflow.Application.Cases;
using Workflow.Application.Configuration;
using Workflow.Domain.Cases;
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
/// applied once (the platform inbox), in one transaction with its events; a refusal is answered with
/// <see cref="CommandRejected"/> instead of an exception, so a bad command never blocks its partition.
/// </summary>
internal sealed class WorkflowCommandsConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    IOptions<WorkflowOptions> workflow,
    TimeProvider timeProvider,
    ILogger<WorkflowCommandsConsumer> logger)
    : KafkaInboxConsumer<WorkflowDbContext>(scopeFactory, options, timeProvider, logger)
{
    private readonly TimeProvider _time = timeProvider;
    private readonly int? _maxEnvelopeBytes = options.Value.OutboxMaxEnvelopeBytes;

    protected override string Topic => WorkflowTopics.Commands;

    protected override async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginDeliveryAsync(WorkflowDbContext db, CancellationToken cancellationToken) =>
        db.Database.IsOracle() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;

    protected override async Task ProcessAsync(KafkaRecord result, string? eventType, string? messageIdHeader, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await base.ProcessAsync(result, eventType, messageIdHeader, cancellationToken);
                return;
            }
            catch (Exception error) when (attempt < workflow.Value.Engine.CommandRetries && IsContention(error))
            {
                WorkflowMeasurements.CommandRetries.Add(1);
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 50)), _time, cancellationToken);
            }
        }
    }

    private static bool IsContention(Exception error)
    {
        if (error is DbUpdateConcurrencyException) return true;
        if (error.GetBaseException() is not OracleException oracle) return false;
        return oracle.Number is 60 or 30006 or 20041
            || (oracle.Number == 1 && (oracle.Message.Contains("UX_CASES_OPEN_SLOT", StringComparison.Ordinal)
                || oracle.Message.Contains("PK_APPLIED_REQUESTS", StringComparison.Ordinal)
                || oracle.Message.Contains("PK_INBOX", StringComparison.Ordinal)));
    }

    protected override async Task<bool> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        IWorkflowCommand? command = eventType switch
        {
            nameof(StartCase) => Read<StartCase>(payload),
            nameof(CancelCase) => Read<CancelCase>(payload),
            nameof(UpdateCaseVariables) => Read<UpdateCaseVariables>(payload),
            nameof(CompleteJob) => Read<CompleteJob>(payload),
            nameof(FailJob) => Read<FailJob>(payload),
            nameof(DeliverMessage) => Read<DeliverMessage>(payload),
            nameof(UpsertPerson) => Read<UpsertPerson>(payload),
            nameof(SetAvailability) => Read<SetAvailability>(payload),
            _ => null,
        };
        if (command is null)
        {
            return false;
        }

        var options = services.GetRequiredService<WorkflowOptions>();
        if (string.IsNullOrWhiteSpace(command.Client) || !options.Clients.TryGetValue(command.Client, out var registration))
        {
            Answer(services, Result.Failure(WorkflowErrors.Client.Unknown), command.CommandId, eventType, command.CommandKey, command.Client);
            return true;
        }

        if (_maxEnvelopeBytes is { } maximum && Encoding.UTF8.GetByteCount(payload) > maximum)
        {
            Answer(services, Result.Failure(Error.Validation("Workflow.Command.TooLarge", "The command exceeds the encoded payload limit.")),
                command.CommandId, eventType, command.CommandKey, command.Client);
            return true;
        }

        var runner = services.GetRequiredService<CaseRunner>();
        runner.DeferSave = true;
        var store = services.GetRequiredService<IWorkflowStore>();
        var receipt = $"cmd:{command.Client}:{command.CommandId:D}";
        // Serialize the typed command to normalize transport whitespace and property order.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { eventType, Body = (object)command }, MessageHeaders.JsonOptions);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (await store.FindReceiptAsync(receipt, cancellationToken) is { } previous)
        {
            if (previous.Fingerprint is { } first && first != hash)
            {
                Answer(services, Result.Failure(Error.Conflict("Workflow.Command.KeyReused", "CommandId was already used for another request.")),
                    command.CommandId, eventType, command.CommandKey, command.Client);
            }

            return true;
        }

        var result = await DispatchAsync(command, services, registration, options.Directory.PersonSource, cancellationToken);
        Answer(services, result, command.CommandId, eventType, command.CommandKey, command.Client);
        if (!result.Errors.Any(error => error.Code == WorkflowErrors.Action.DataError.Code))
        {
            store.Add(new AppliedRequest(receipt, runner.Now) { Fingerprint = hash });
        }

        return true;
    }

    private static async Task<Result> DispatchAsync(
        IWorkflowCommand message, IServiceProvider services, WorkflowClientOptions registration, string personSource, CancellationToken cancellationToken)
    {
        var cases = services.GetRequiredService<CaseService>();
        var jobs = services.GetRequiredService<JobService>();
        Guid? ActingUser(Guid? subject) => registration.MayActForPeople ? subject : null;
        switch (message)
        {
            case StartCase command:
                return await cases.StartAsync(new StartCaseInput(command.DefinitionKey, command.BusinessKey, command.Scope,
                    command.Version, command.VariablesJson, ActingUser(command.ActingUserId), command.Client), cancellationToken);
            case CancelCase command:
            {
                var id = await CaseIdAsync(cases, command.CaseId, command.DefinitionKey, command.Scope, command.BusinessKey, cancellationToken);
                return id is { } caseId
                    ? await cases.CancelAsync(caseId, command.Reason, ActingUser(command.ActingUserId), command.Client, cancellationToken)
                    : Result.Failure(WorkflowErrors.Case.NotFound);
            }
            case UpdateCaseVariables command:
            {
                var id = await CaseIdAsync(cases, command.CaseId, command.DefinitionKey, command.Scope, command.BusinessKey, cancellationToken);
                return id is { } caseId
                    ? await cases.SetVariablesAsync(caseId, command.VariablesJson, ActingUser(command.ActingUserId), command.Client, cancellationToken)
                    : Result.Failure(WorkflowErrors.Case.NotFound);
            }
            case CompleteJob command:
                return await jobs.CompleteAsync(command.JobId, command.ResultJson, command.Client, cancellationToken);
            case FailJob command:
                return await jobs.FailAsync(command.JobId,
                    new JobFailure(command.ErrorCode, command.Message, command.Retry, command.Attempt > 0 ? command.Attempt : null),
                    command.Client, cancellationToken);
            case DeliverMessage command:
                var input = new MessageInput(command.MessageId, command.Name, command.CaseId, command.DefinitionKey, command.BusinessKey,
                    command.Scope, command.PayloadJson, ActingUser(command.ActingUserId), command.Client);
                return await services.GetRequiredService<MessageService>().DeliverAsync(input, cancellationToken);
            case UpsertPerson command when registration.MayWriteDirectory:
                var person = new PersonRecord(command.Client, command.Subject, command.DisplayName,
                    [.. (command.Groups ?? []).Select(group => (group.Code, group.Scope))],
                    [.. (command.Managers ?? []).Select(manager => (manager.Relation, manager.Subject))]);
                return await services.GetRequiredService<DirectoryService>().UpsertAsync(person, cancellationToken);
            case SetAvailability command when command.Client == personSource:
                return await services.GetRequiredService<DirectoryService>().SetAvailabilityAsync(command.Subject, command.Active,
                    command.AwayFrom, command.AwayUntil, command.Deputy, cancellationToken);
            default:
                return Result.Failure(WorkflowErrors.Client.NotOwner);
        }
    }

    private static T Read<T>(string payload) =>
        JsonSerializer.Deserialize<T>(payload, MessageHeaders.JsonOptions) ?? throw new JsonException($"Empty {typeof(T).Name} payload.");

    private static async Task<Guid?> CaseIdAsync(CaseService cases, Guid? caseId, string? definitionKey, string? scope, string? businessKey, CancellationToken cancellationToken) =>
        caseId ?? (definitionKey is not null && businessKey is not null
            ? await cases.FindOpenAsync(definitionKey, scope, businessKey, cancellationToken)
            : null);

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
