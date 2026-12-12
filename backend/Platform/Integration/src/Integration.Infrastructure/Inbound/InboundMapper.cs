using System.Diagnostics;
using System.Text;
using BB.Application.Messaging;
using BB.Observability;
using BB.Observability.Errors;
using Google.Protobuf;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Application.Features.Invoke;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.Abstractions.Settings;
using Integration.Contracts.Messaging;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.InboundMessages;
using Integration.Infrastructure.Connectors;
using Integration.Infrastructure.Invocation;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Integration.Infrastructure.Inbound;

/// <summary>
/// Maps one stored webhook (docs/plans/INTEGRATION-PLAN.md §9 step 5): the partner's connector's <see cref="IInboundEventHandler"/>
/// validates it and returns the capability's event message, which goes to <c>integration.inbound.&lt;capability&gt;.v1</c>
/// through Integration's outbox in the caller's save, and the message becomes <c>Processed</c>. Anything that fails
/// (partner or connector gone, no handler, the connector refuses or throws, no event message) makes it <c>Failed</c> with
/// an error id, for an operator's replay. One calls-log row (<c>InboundEvent</c>) per try.
/// </summary>
internal sealed partial class InboundMapper(
    IntegrationDbContext db,
    IServiceProvider services,
    IConnectorCatalog catalog,
    ISecretStore secrets,
    IHttpClientFactory httpClients,
    IntegrationApplicationOptions applicationOptions,
    IOutbox outbox,
    IntegrationInboundOptions options,
    IntegrationMetrics metrics,
    ICallLog callLog,
    TimeProvider time,
    ILogger<InboundMapper> logger)
{
    /// <summary>Maps <paramref name="message"/> and sets its state; the caller saves.</summary>
    public async Task MapAsync(InboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var started = Stopwatch.GetTimestamp();
        var callId = Guid.NewGuid();
        // Made before mapping, so a connector crash is logged with the error id the failed message keeps.
        var failureId = ErrorId.New().Value;
        var (capability, error, connectionId) = await TryMapAsync(message, callId, failureId, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        var elapsed = Stopwatch.GetElapsedTime(started);
        string? errorId = null;
        var scope = new Dictionary<string, object>
        {
            [LogLabels.Connection] = connectionId ?? string.Empty,
            [LogLabels.Operation] = message.EventType,
            [LogLabels.CallId] = callId.ToString(),
            [LogLabels.Caller] = message.PartnerId,
            [InboundLogLabels.ReceiptId] = message.Id.ToString(),
        };
        if (error is null)
        {
            message.Processed(capability!, now);
            metrics.Inbound(message.PartnerId, message.EventType, "Processed");
            using (logger.BeginScope(scope))
            {
                Processed(logger, message.EventType, message.EventId, message.PartnerId, message.Id, capability!);
            }
        }
        else
        {
            errorId = failureId;
            scope[LogFields.ErrorId] = errorId;
            message.Fail(errorId, error, now);
            metrics.Inbound(message.PartnerId, message.EventType, "Failed");
            using (logger.BeginScope(scope))
            {
                MappingFailed(logger, message.EventType, message.EventId, message.PartnerId, message.Id, error);
            }
        }

        metrics.Record(connectionId, message.EventType, CallDirection.InboundEvent, error is null ? CallOutcome.Success : CallOutcome.Invalid, elapsed);
        var row = Call.Record(
            callId, CallDirection.InboundEvent, message.EventType, connectionId, message.PartnerId, error is null ? CallOutcome.Success : CallOutcome.Invalid,
            (int)elapsed.TotalMilliseconds, now,
            attempt: message.Attempts,
            requestId: message.Id.ToString(),
            correlationId: message.EventId,
            errorId: errorId,
            traceId: Activity.Current?.TraceId.ToString(),
            detail: error);
        try
        {
            await callLog.WriteAsync(row, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
            {
                CallLogFailed(logger, exception, callId);
            }
        }
    }

    private async Task<(string? Capability, string? Error, string? ConnectionId)> TryMapAsync(InboundMessage message, Guid callId, string failureId, CancellationToken cancellationToken)
    {
        var partner = await db.Partners.AsNoTracking().FirstOrDefaultAsync(p => p.Id == message.PartnerId, cancellationToken);
        if (partner is null)
        {
            return (null, $"Partner '{message.PartnerId}' does not exist any more.", null);
        }

        var connector = catalog.Find(partner.ConnectorId);
        if (connector is null || !connector.InboundEvents.Contains(message.EventType, StringComparer.Ordinal))
        {
            return (null, $"Connector '{partner.ConnectorId}' does not accept inbound event '{message.EventType}' (any more).", null);
        }

        var handler = services.GetKeyedService<IInboundEventHandler>(ConnectorServices.HandlerKey(connector.Id, message.EventType));
        if (handler is null)
        {
            return (null, $"Connector '{connector.Id}' has no inbound handler for '{message.EventType}'.", null);
        }

        // The connector's connection gives the handler its settings and secrets (one connection per connector in v1, D17).
        var connection = await db.Connections.AsNoTracking().Where(c => c.ConnectorId == connector.Id).OrderBy(c => c.Id).FirstOrDefaultAsync(cancellationToken);
        if (connection is null)
        {
            return (null, $"Connector '{connector.Id}' has no connection.", null);
        }

        var settings = ConnectorSettings.Validate(connector, connection.SettingsJson, applicationOptions.EnforceAllowedHosts);
        if (!settings.IsValid)
        {
            return (null, "The connection's stored settings are not valid: " + string.Join("; ", settings.Errors.Select(e => $"{e.Field} {e.Message}")), connection.Id);
        }

        var context = new ConnectorContext
        {
            ConnectionId = connection.Id,
            ConnectorId = connector.Id,
            Settings = settings.Settings!,
            Secrets = new CachedSecretReader(secrets, connection.Id),
            Http = httpClients.CreateClient(ConnectorHttp.ClientName(connector.Id)),
            CallId = callId.ToString(),
            IdempotencyKey = message.Id.ToString(),
            Deadline = time.GetUtcNow() + options.MapTimeout,
        };

        InboundMapResult result;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(options.MapTimeout);
            try
            {
                result = await handler.MapAsync(message.EventType, Encoding.UTF8.GetBytes(message.Body), context, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (null, $"The connector did not map the message within {options.MapTimeout.TotalSeconds:0} s.", connection.Id);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = failureId }))
                {
                    ConnectorCrashed(logger, exception, message.EventType, connection.Id);
                }

                return (null, "The connector failed unexpectedly while mapping the message.", connection.Id);
            }
        }

        if (!result.IsSuccess)
        {
            return (null, "The connector refused the message: " + (result.Error ?? "no reason given"), connection.Id);
        }

        if (result.Event is not IMessage @event || string.IsNullOrEmpty(result.CapabilityId) || !connector.Capabilities().Contains(result.CapabilityId, StringComparer.Ordinal))
        {
            return (null, "The connector returned no event message of one of its capabilities.", connection.Id);
        }

        outbox.Enqueue(
            options.TopicFor(result.CapabilityId),
            $"{message.PartnerId}:{message.EventId}",
            new IntegrationInboundEvent(
                message.Id, message.PartnerId, message.EventType, message.EventId, result.CapabilityId, @event.Descriptor.FullName,
                JsonFormatter.Default.Format(@event), message.ReceivedAtUtc));
        return (result.CapabilityId, null, connection.Id);
    }

    [LoggerMessage(EventId = 60, Level = LogLevel.Information, Message = "Inbound {IntegrationEvent} {PartnerEventId} of {IntegrationPartner} (receipt {ReceiptId}) published as {IntegrationCapability} event")]
    private static partial void Processed(ILogger logger, string integrationEvent, string partnerEventId, string integrationPartner, Guid receiptId, string integrationCapability);

    [LoggerMessage(EventId = 61, Level = LogLevel.Error, Message = "Inbound {IntegrationEvent} {PartnerEventId} of {IntegrationPartner} (receipt {ReceiptId}) failed: {IntegrationDetail}. Replay it from the dashboard when the cause is fixed.")]
    private static partial void MappingFailed(ILogger logger, string integrationEvent, string partnerEventId, string integrationPartner, Guid receiptId, string integrationDetail);

    [LoggerMessage(EventId = 62, Level = LogLevel.Error, Message = "Inbound {IntegrationEvent} on {IntegrationConnection}: the connector threw")]
    private static partial void ConnectorCrashed(ILogger logger, Exception exception, string integrationEvent, string integrationConnection);

    [LoggerMessage(EventId = 63, Level = LogLevel.Error, Message = "The calls-log row {CallId} could not be written")]
    private static partial void CallLogFailed(ILogger logger, Exception exception, Guid callId);
}

internal static class InboundLogLabels
{
    public const string ReceiptId = "integration_receipt_id";
}
