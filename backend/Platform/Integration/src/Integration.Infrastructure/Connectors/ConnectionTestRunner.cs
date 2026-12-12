using System.Diagnostics;
using BB.Observability;
using BB.Observability.Errors;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.Abstractions.Settings;
using Integration.Domain.Calls.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Integration.Infrastructure.Connectors;

/// <summary>
/// "Test connection" (docs/plans/INTEGRATION-PLAN.md §11): runs the connector's <see cref="IConnectionTester"/> with the
/// connection as the runtime sees it (config cache, secrets from the L1-only secret cache), the connector's HTTP client
/// and a 10-second budget. Failures get an error id and one log line; no secret or payload is logged.
/// </summary>
internal sealed partial class ConnectionTestRunner(
    IServiceProvider services,
    IConnectionConfigStore config,
    ISecretStore secrets,
    IConnectorCatalog catalog,
    IHttpClientFactory httpClients,
    IntegrationApplicationOptions options,
    TimeProvider time,
    ILogger<ConnectionTestRunner> logger) : IConnectionTestRunner
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<ConnectionTestRun> RunAsync(string connectionId, Guid callId, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var connection = await config.GetConnectionAsync(connectionId, cancellationToken);
        if (connection is null)
        {
            return Done(CallOutcome.NotConfigured, "The connection does not exist.");
        }

        var connector = catalog.Find(connection.ConnectorId);
        if (connector is null)
        {
            return Failed(CallOutcome.NotConfigured, $"Connector '{connection.ConnectorId}' is not part of this build.");
        }

        var tester = services.GetKeyedService<IConnectionTester>(ConnectorServices.HandlerKey(connector.Id, HandlerRegistration.TestName));
        if (tester is null)
        {
            return Done(CallOutcome.NotConfigured, $"Connector '{connector.Id}' has no connection test.");
        }

        var settings = ConnectorSettings.Validate(connector, connection.SettingsJson, options.EnforceAllowedHosts);
        if (!settings.IsValid)
        {
            return Failed(CallOutcome.Invalid, $"The stored settings are not valid: {string.Join("; ", settings.Errors.Select(e => $"{e.Field} {e.Message}"))}");
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Timeout);
        var context = new ConnectorContext
        {
            ConnectionId = connection.Id,
            ConnectorId = connector.Id,
            Settings = settings.Settings!,
            Secrets = new CachedSecretReader(secrets, connection.Id),
            Http = httpClients.CreateClient(ConnectorHttp.ClientName(connector.Id)),
            CallId = callId.ToString(),
            Deadline = time.GetUtcNow() + Timeout,
        };

        try
        {
            var result = await tester.TestAsync(context, budget.Token);
            return result.Kind switch
            {
                ConnectorResultKind.Success => Done(CallOutcome.Success, result.Value?.Message),
                ConnectorResultKind.Rejected => Failed(CallOutcome.Rejected, $"{result.Code}: {result.Message}"),
                ConnectorResultKind.Invalid => Failed(CallOutcome.Invalid, result.Message),
                _ => Failed(CallOutcome.Unavailable, result.Message),
            };
        }
        catch (SecretNotSetException exception)
        {
            return Failed(CallOutcome.NotConfigured, $"Secret '{exception.SecretName}' is not set.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed(CallOutcome.Timeout, $"No answer within {Timeout.TotalSeconds:0} seconds.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var errorId = ErrorId.New().Value;
            using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId }))
            {
                TestCrashed(logger, exception, connection.Id, connector.Id);
            }

            return new ConnectionTestRun(CallOutcome.Unavailable, "The connection test failed unexpectedly.", Elapsed(), errorId);
        }

        ConnectionTestRun Done(CallOutcome outcome, string? detail) => new(outcome, detail, Elapsed(), null);

        ConnectionTestRun Failed(CallOutcome outcome, string? detail)
        {
            var errorId = ErrorId.New().Value;
            using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId }))
            {
                TestFailed(logger, connectionId, outcome, detail);
            }

            return new ConnectionTestRun(outcome, detail, Elapsed(), errorId);
        }

        int Elapsed() => (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Connection test of {IntegrationConnection} failed: {IntegrationOutcome} {IntegrationDetail}")]
    private static partial void TestFailed(ILogger logger, string integrationConnection, CallOutcome integrationOutcome, string? integrationDetail);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Connection test of {IntegrationConnection} (connector {IntegrationConnector}) threw")]
    private static partial void TestCrashed(ILogger logger, Exception exception, string integrationConnection, string integrationConnector);
}
