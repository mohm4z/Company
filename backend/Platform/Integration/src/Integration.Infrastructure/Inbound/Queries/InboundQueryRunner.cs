using System.Diagnostics;
using System.Text.Json;
using BB.Observability;
using BB.Observability.Errors;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Application.Features.Invoke;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.Abstractions.Settings;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections.Enums;
using Integration.Infrastructure.Connectors;
using Integration.Infrastructure.Invocation;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Integration.Infrastructure.Inbound.Queries;

/// <summary>How a partner query ended, and what the partner gets.</summary>
internal sealed record QueryAnswer(CallOutcome Outcome, object? Value, string? Message, string? ErrorId, string? RejectionCode);

/// <summary>
/// Answers one authenticated partner query (docs/plans/INTEGRATION-PLAN.md D15, §9 "Query"): the partner's connector's keyed
/// <see cref="IInboundQueryHandler"/>, with the connector's connection (settings and secrets, as the inbound mapper) and a
/// budget of <see cref="GatewayOptions.QueryTimeout"/> (5 s) that is also the deadline of the internal call it makes.
/// Success → the handler's answer; the partner's input refused → Invalid; anything that cannot answer now (the owning
/// service down or too slow, no connection, the handler throws) → Unavailable or Timeout with an error id, which the
/// endpoint turns into 503. Every query writes one <c>INT_CALLS</c> row (direction <c>InboundQuery</c>), the metrics and
/// one log line.
/// </summary>
internal sealed partial class InboundQueryRunner(
    IntegrationDbContext db,
    IServiceProvider services,
    IConnectorCatalog catalog,
    IConnectionConfigStore configs,
    ISecretStore secrets,
    IHttpClientFactory httpClients,
    IntegrationApplicationOptions applicationOptions,
    IOptions<GatewayOptions> options,
    IntegrationMetrics metrics,
    ICallLog callLog,
    TimeProvider time,
    ILogger<InboundQueryRunner> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<QueryAnswer> RunAsync(
        string partnerId, string connectorId, string queryName, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var callId = Guid.NewGuid();
        var budget = options.Value.QueryTimeout;
        string? connectionId = null;
        var logLevel = CallLogLevel.Metadata;
        IReadOnlyCollection<string> sensitive = [];
        QueryAnswer answer;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(budget);
            try
            {
                var connector = catalog.Find(connectorId);
                var handler = connector is null ? null : services.GetKeyedService<IInboundQueryHandler>(ConnectorServices.HandlerKey(connector.Id, queryName));
                if (connector is null || handler is null)
                {
                    answer = Failed(CallOutcome.NotConfigured, $"Connector '{connectorId}' has no handler for the query '{queryName}'.");
                }
                else
                {
                    sensitive = connector.SensitiveFields;
                    // The connector's connection gives the handler its settings and secrets (one connection per connector
                    // in v1, D17), as for inbound events.
                    connectionId = await db.Connections.AsNoTracking()
                        .Where(c => c.ConnectorId == connector.Id).OrderBy(c => c.Id).Select(c => c.Id)
                        .FirstOrDefaultAsync(timeout.Token);
                    var connection = connectionId is null ? null : await configs.GetConnectionAsync(connectionId, timeout.Token);
                    if (connection is null)
                    {
                        answer = Failed(CallOutcome.NotConfigured, $"Connector '{connector.Id}' has no connection.");
                    }
                    else
                    {
                        logLevel = connection.LogLevel;
                        var settings = ConnectorSettings.Validate(connector, connection.SettingsJson, applicationOptions.EnforceAllowedHosts);
                        answer = settings.IsValid
                            ? await AskAsync(handler, connector.Id, connection.Id, settings.Settings!, callId, queryName, parameters, timeout.Token)
                            : Failed(CallOutcome.NotConfigured, "The connection's stored settings are not valid.");
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                answer = Failed(CallOutcome.Timeout, $"No answer within {budget.TotalSeconds:0.#} s.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                answer = Failed(CallOutcome.Unavailable, "The query failed unexpectedly.");
                using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = answer.ErrorId! }))
                {
                    QueryCrashed(logger, exception, queryName, connectionId ?? "none");
                }
            }

            // A transient failure that used the whole budget (the internal call's deadline) is a timeout.
            if (answer.Outcome == CallOutcome.Unavailable && timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                answer = answer with { Outcome = CallOutcome.Timeout };
            }
        }

        var elapsed = Stopwatch.GetElapsedTime(started);
        await RecordAsync(callId, partnerId, queryName, connectionId, parameters, answer, logLevel, sensitive, elapsed);
        return answer;
    }

    private async Task<QueryAnswer> AskAsync(
        IInboundQueryHandler handler, string connectorId, string connectionId, object settings, Guid callId, string queryName,
        IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken)
    {
        var context = new ConnectorContext
        {
            ConnectionId = connectionId,
            ConnectorId = connectorId,
            Settings = settings,
            Secrets = new CachedSecretReader(secrets, connectionId),
            Http = httpClients.CreateClient(ConnectorHttp.ClientName(connectorId)),
            CallId = callId.ToString(),
            Deadline = time.GetUtcNow() + options.Value.QueryTimeout,
        };
        var result = await handler.HandleAsync(queryName, parameters, context, cancellationToken);
        return result.Kind switch
        {
            ConnectorResultKind.Success => new QueryAnswer(CallOutcome.Success, result.Value, null, null, null),
            ConnectorResultKind.Invalid => new QueryAnswer(CallOutcome.Invalid, null, result.Message, null, null),
            ConnectorResultKind.Rejected => new QueryAnswer(CallOutcome.Rejected, null, result.Message, ErrorId.New().Value, result.Code),
            _ => Failed(CallOutcome.Unavailable, result.Message ?? "The query could not be answered."),
        };
    }

    private static QueryAnswer Failed(CallOutcome outcome, string message) => new(outcome, null, message, ErrorId.New().Value, null);

    private async Task RecordAsync(
        Guid callId, string partnerId, string queryName, string? connectionId, IReadOnlyDictionary<string, string> parameters, QueryAnswer answer,
        CallLogLevel level, IReadOnlyCollection<string> sensitive, TimeSpan elapsed)
    {
        metrics.Record(connectionId, queryName, CallDirection.InboundQuery, answer.Outcome, elapsed);
        var scope = new Dictionary<string, object>
        {
            [LogLabels.Connection] = connectionId ?? string.Empty,
            [LogLabels.Operation] = queryName,
            [LogLabels.CallId] = callId.ToString(),
            [LogLabels.Caller] = partnerId,
            [LogLabels.Outcome] = answer.Outcome.ToString(),
        };
        if (answer.ErrorId is not null)
        {
            scope[LogFields.ErrorId] = answer.ErrorId;
        }

        using (logger.BeginScope(scope))
        {
            if (answer.Outcome is CallOutcome.Success or CallOutcome.Invalid)
            {
                Answered(logger, queryName, partnerId, answer.Outcome, (long)elapsed.TotalMilliseconds);
            }
            else
            {
                NotAnswered(logger, queryName, partnerId, answer.Outcome, (long)elapsed.TotalMilliseconds, answer.Message ?? string.Empty);
            }
        }

        if (level == CallLogLevel.None)
        {
            return;
        }

        var masked = level == CallLogLevel.Masked;
        var row = Call.Record(
            callId, CallDirection.InboundQuery, queryName, connectionId, partnerId, answer.Outcome, (int)elapsed.TotalMilliseconds,
            time.GetUtcNow().UtcDateTime,
            errorId: answer.ErrorId,
            traceId: Activity.Current?.TraceId.ToString(),
            detail: answer.Outcome == CallOutcome.Success ? null : answer.Message,
            requestPayload: masked ? PayloadMasker.MaskJson(JsonSerializer.Serialize(parameters, Json), sensitive) : null,
            responsePayload: masked && answer.Value is not null ? PayloadMasker.MaskJson(JsonSerializer.Serialize(answer.Value, Json), sensitive) : null);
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

    [LoggerMessage(EventId = 70, Level = LogLevel.Information, Message = "Partner query {IntegrationQuery} of {IntegrationPartner}: {IntegrationOutcome} in {DurationMs} ms")]
    private static partial void Answered(ILogger logger, string integrationQuery, string integrationPartner, CallOutcome integrationOutcome, long durationMs);

    [LoggerMessage(EventId = 71, Level = LogLevel.Warning, Message = "Partner query {IntegrationQuery} of {IntegrationPartner}: {IntegrationOutcome} in {DurationMs} ms. {IntegrationDetail}")]
    private static partial void NotAnswered(ILogger logger, string integrationQuery, string integrationPartner, CallOutcome integrationOutcome, long durationMs, string integrationDetail);

    [LoggerMessage(EventId = 72, Level = LogLevel.Error, Message = "Partner query {IntegrationQuery} on {IntegrationConnection}: the connector threw")]
    private static partial void QueryCrashed(ILogger logger, Exception exception, string integrationQuery, string integrationConnection);

    [LoggerMessage(EventId = 73, Level = LogLevel.Error, Message = "The calls-log row {CallId} could not be written")]
    private static partial void CallLogFailed(ILogger logger, Exception exception, Guid callId);
}
