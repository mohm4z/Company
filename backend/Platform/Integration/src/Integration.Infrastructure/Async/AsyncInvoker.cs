using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using BB.Observability;
using BB.Observability.Errors;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Integration.Application.Features.Configuration;
using Integration.Application.Features.Invoke;
using Integration.Application.Abstractions;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.Abstractions.Settings;
using Integration.Contracts.Operations;
using Integration.Domain.AsyncRequests;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;
using Integration.Infrastructure.Connectors;
using Integration.Infrastructure.Invocation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;

namespace Integration.Infrastructure.Async;

/// <summary>What one attempt of an async request came to, for the worker's state change.</summary>
internal enum AsyncAttemptKind
{
    Succeeded,

    /// <summary>The vendor refused it for a business reason: <c>Failed</c> with the rejection code, not retried.</summary>
    Rejected,

    /// <summary>Retrying cannot help (invalid, forbidden, not configured, wrong key): <c>Failed</c>.</summary>
    Permanent,

    /// <summary>The vendor did not answer well, or this pod's limits or circuit stopped it: retried later.</summary>
    Transient,

    /// <summary>The connection or binding is off: <c>Paused</c>, not an attempt.</summary>
    Paused,
}

/// <param name="Policy">The operation's policy on the connection (back-off and max attempts); the default when unknown.</param>
internal sealed record AsyncAttemptResult(
    AsyncAttemptKind Kind, CallOutcome Outcome, Guid CallId, string? ConnectionId, string? ErrorId, string? Detail,
    string? ResultJson, string? RejectionCode, PolicyValues Policy);

/// <summary>
/// One attempt of an async request (docs/plans/INTEGRATION-PLAN.md §8 step 2): caller allowed → binding and connection (off →
/// <see cref="AsyncAttemptKind.Paused"/>) → the contract's request message → the connector's async handler inside the
/// connection's resilience (timeout → circuit breaker → concurrency and rate limits; no in-process retry: the worker
/// schedules the next attempt) with the request id as idempotency key. Every attempt writes an <c>INT_CALLS</c> row
/// (<c>AsyncAttempt</c>, attempt number, request and correlation id), metrics and one log line.
/// </summary>
internal sealed partial class AsyncInvoker(
    IServiceProvider services,
    IConnectionConfigStore config,
    ISecretStore secrets,
    IConnectorCatalog catalog,
    IHttpClientFactory httpClients,
    IntegrationApplicationOptions applicationOptions,
    IOptionsMonitor<IntegrationCallerOptions> callers,
    SyncResilience resilience,
    IntegrationMetrics metrics,
    ICallLog callLog,
    TimeProvider time,
    ILogger<AsyncInvoker> logger)
{
    private static readonly MethodInfo AttemptMethod =
        typeof(AsyncInvoker).GetMethod(nameof(AttemptTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    public async Task<AsyncAttemptResult> AttemptAsync(AsyncRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = Stopwatch.GetTimestamp();
        var callId = Guid.NewGuid();
        var operation = IntegrationOperations.Find(request.OperationId);
        if (operation is not { Mode: OperationMode.Async, RequestType: not null, ResultType: not null })
        {
            return await FinishAsync(request, callId, started, null, null, null, Fail(AsyncAttemptKind.Permanent, CallOutcome.Invalid,
                $"'{request.OperationId}' is not an async operation of the contract."));
        }

        if (!callers.CurrentValue.IsAllowed(request.Caller, operation.CapabilityId))
        {
            return await FinishAsync(request, callId, started, null, null, null, Fail(AsyncAttemptKind.Permanent, CallOutcome.Forbidden,
                $"Caller '{request.Caller}' may not use capability '{operation.CapabilityId}' (Integration:Callers)."));
        }

        var binding = await config.GetBindingAsync(operation.CapabilityId, cancellationToken);
        var connection = binding is null ? null : await config.GetConnectionAsync(binding.ConnectionId, cancellationToken);
        if (binding is null || connection is null)
        {
            return await FinishAsync(request, callId, started, null, null, null, Fail(AsyncAttemptKind.Permanent, CallOutcome.NotConfigured,
                binding is null
                    ? $"Capability '{operation.CapabilityId}' is not bound to a connection."
                    : $"Capability '{operation.CapabilityId}' is bound to connection '{binding.ConnectionId}', which does not exist."));
        }

        var policy = connection.PolicyFor(operation.Id);
        var connector = catalog.Find(connection.ConnectorId);
        if (connector is null || !connector.Operations.Contains(operation.Id, StringComparer.Ordinal))
        {
            return await FinishAsync(request, callId, started, connection, connector, null, Fail(AsyncAttemptKind.Permanent, CallOutcome.NotConfigured,
                $"Connection '{connection.Id}' (connector '{connection.ConnectorId}') does not implement '{operation.Id}'.") with { Policy = policy });
        }

        if (!binding.Enabled || !connection.Enabled)
        {
            // Not an attempt: no calls-log row, no metric; the worker logs the pause once.
            return new AsyncAttemptResult(AsyncAttemptKind.Paused, CallOutcome.Disabled, callId, connection.Id, null,
                !binding.Enabled ? $"The binding of '{binding.CapabilityId}' is disabled." : $"Connection '{connection.Id}' is disabled.",
                null, null, policy);
        }

        IMessage message;
        try
        {
            var descriptor = (MessageDescriptor)operation.RequestType.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            message = JsonParser.Default.Parse(request.PayloadJson, descriptor);
        }
        catch (Exception exception) when (exception is InvalidProtocolBufferException or InvalidJsonException or FormatException)
        {
            return await FinishAsync(request, callId, started, connection, connector, null, Fail(AsyncAttemptKind.Permanent, CallOutcome.Invalid,
                "The request payload is not a valid " + operation.RequestType.Name + ": " + exception.Message) with { Policy = policy });
        }

        var settings = ConnectorSettings.Validate(connector, connection.SettingsJson, applicationOptions.EnforceAllowedHosts);
        if (!settings.IsValid)
        {
            return await FinishAsync(request, callId, started, connection, connector, message, Fail(AsyncAttemptKind.Permanent, CallOutcome.NotConfigured,
                "The stored settings are not valid: " + string.Join("; ", settings.Errors.Select(e => $"{e.Field} {e.Message}"))) with { Policy = policy });
        }

        var context = new ConnectorContext
        {
            ConnectionId = connection.Id,
            ConnectorId = connector.Id,
            Settings = settings.Settings!,
            Secrets = new CachedSecretReader(secrets, connection.Id),
            Http = httpClients.CreateClient(ConnectorHttp.ClientName(connector.Id)),
            CallId = callId.ToString(),
            // The request id: the same on every attempt, so the vendor applies the request once (§15 "worker killed").
            IdempotencyKey = request.Id.ToString(),
            Deadline = time.GetUtcNow() + TimeSpan.FromMilliseconds(policy.TimeoutMs),
        };

        var attempt = (Task<(AsyncAttemptResult Result, IMessage? Value)>)AttemptMethod
            .MakeGenericMethod(operation.RequestType, operation.ResultType)
            .Invoke(this, [connection, connector, operation, message, context, policy, cancellationToken])!;
        var (result, value) = await attempt;
        return await FinishAsync(request, callId, started, connection, connector, message, result with { CallId = callId, ConnectionId = connection.Id, Policy = policy }, value);
    }

    private async Task<(AsyncAttemptResult Result, IMessage? Value)> AttemptTypedAsync<TRequest, TResult>(
        ConnectionConfig connection, ConnectorDescriptor connector, OperationInfo operation, IMessage message, ConnectorContext context,
        PolicyValues policy, CancellationToken cancellationToken)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult>
    {
        var handler = services.GetKeyedService<IAsyncHandler<TRequest, TResult>>(ConnectorServices.HandlerKey(connector.Id, operation.Id));
        if (handler is null)
        {
            return (Fail(AsyncAttemptKind.Permanent, CallOutcome.NotConfigured, $"Connector '{connector.Id}' has no async handler for '{operation.Id}'."), null);
        }

        var state = resilience.For(connection.Id, operation.Id, policy);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(policy.TimeoutMs));
        ConnectorResult<TResult>? answer = null;
        string? failure = null;
        Exception? crash = null;
        try
        {
            var kind = await state.Breaker.ExecuteAsync(
                async token =>
                {
                    using var permit = state.Concurrency.AttemptAcquire();
                    if (!permit.IsAcquired)
                    {
                        failure = $"The concurrency limit ({policy.ConcurrencyLimit}) of this pod is reached.";
                        return AttemptKind.LimitReached;
                    }

                    using var rate = state.Rate?.AttemptAcquire();
                    if (rate is { IsAcquired: false })
                    {
                        failure = $"The rate limit ({policy.RateLimitPerSecond}/s) of this pod is reached.";
                        return AttemptKind.LimitReached;
                    }

                    try
                    {
                        answer = await handler.HandleAsync((TRequest)message, context, token);
                        return answer.Kind switch
                        {
                            ConnectorResultKind.Success when answer.Value is not null => AttemptKind.Success,
                            ConnectorResultKind.Success => AttemptKind.Crashed,
                            ConnectorResultKind.Rejected => AttemptKind.Rejected,
                            ConnectorResultKind.Invalid => AttemptKind.Invalid,
                            ConnectorResultKind.TransientFailure => AttemptKind.Transient,
                            _ => AttemptKind.Permanent,
                        };
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return AttemptKind.Timeout;
                    }
                    catch (HttpRequestException exception)
                    {
                        failure = $"The vendor cannot be reached ({exception.HttpRequestError}).";
                        return AttemptKind.Transient;
                    }
                    catch (SecretNotSetException exception)
                    {
                        failure = $"Secret '{exception.SecretName}' is not set.";
                        return AttemptKind.NotConfigured;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        crash = exception;
                        return AttemptKind.Crashed;
                    }
                },
                timeout.Token);

            if (cancellationToken.IsCancellationRequested)
            {
                // The worker is stopping: the attempt's outcome is unknown, the lease brings it back (§15).
                throw new OperationCanceledException(cancellationToken);
            }

            var detail = failure ?? answer?.Message;
            return kind switch
            {
                AttemptKind.Success => (new AsyncAttemptResult(AsyncAttemptKind.Succeeded, CallOutcome.Success, Guid.Empty, null, null, null,
                    JsonFormatter.Default.Format(answer!.Value), null, policy), answer.Value),
                AttemptKind.Rejected => (Fail(AsyncAttemptKind.Rejected, CallOutcome.Rejected, $"{answer!.Code}: {answer.Message}") with { RejectionCode = answer.Code }, null),
                AttemptKind.Invalid => (Fail(AsyncAttemptKind.Permanent, CallOutcome.Invalid, "The vendor refused the request as invalid: " + detail), null),
                AttemptKind.Permanent => (Fail(AsyncAttemptKind.Permanent, CallOutcome.Unavailable, detail), null),
                AttemptKind.NotConfigured => (Fail(AsyncAttemptKind.Permanent, CallOutcome.NotConfigured, detail), null),
                AttemptKind.Timeout => (Fail(AsyncAttemptKind.Transient, CallOutcome.Timeout, $"No answer from the vendor within {policy.TimeoutMs} ms."), null),
                AttemptKind.Crashed => (Fail(AsyncAttemptKind.Transient, CallOutcome.Unavailable, crash is null ? "The connector returned success without a value." : "The connector failed unexpectedly.") , null),
                _ => (Fail(AsyncAttemptKind.Transient, CallOutcome.Unavailable, detail), null),
            };
        }
        catch (BrokenCircuitException)
        {
            return (Fail(AsyncAttemptKind.Transient, CallOutcome.Unavailable,
                $"The circuit of '{connection.Id}' / '{operation.Id}' is open on this pod: too many recent failures. No vendor call was made."), null);
        }
        finally
        {
            if (crash is not null)
            {
                using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
                {
                    ConnectorCrashed(logger, crash, operation.Id, connection.Id);
                }
            }
        }
    }

    private async Task<AsyncAttemptResult> FinishAsync(
        AsyncRequest request, Guid callId, long started, ConnectionConfig? connection, ConnectorDescriptor? connector, IMessage? message,
        AsyncAttemptResult result, IMessage? value = null)
    {
        result = result with { CallId = callId, ConnectionId = connection?.Id ?? result.ConnectionId };
        var elapsed = Stopwatch.GetElapsedTime(started);
        var attemptNumber = request.Attempts + 1;
        metrics.Record(connection?.Id, request.OperationId, CallDirection.AsyncAttempt, result.Outcome, elapsed);

        var scope = new Dictionary<string, object>
        {
            [LogLabels.Connection] = connection?.Id ?? string.Empty,
            [LogLabels.Operation] = request.OperationId,
            [LogLabels.CallId] = callId.ToString(),
            [LogLabels.Caller] = request.Caller,
            [LogLabels.Outcome] = result.Outcome.ToString(),
            [AsyncLogLabels.RequestId] = request.Id.ToString(),
        };
        if (result.ErrorId is { } errorId)
        {
            scope[LogFields.ErrorId] = errorId;
        }

        var ms = (long)elapsed.TotalMilliseconds;
        using (logger.BeginScope(scope))
        {
            if (result.Kind == AsyncAttemptKind.Succeeded)
            {
                AttemptSucceeded(logger, request.OperationId, request.Id, attemptNumber, connection?.Id, ms);
            }
            else
            {
                AttemptFailed(logger, request.OperationId, request.Id, attemptNumber, connection?.Id, result.Outcome, result.Detail, ms);
            }
        }

        var level = connection?.LogLevel ?? CallLogLevel.Metadata;
        if (level != CallLogLevel.None)
        {
            var masked = level == CallLogLevel.Masked;
            var sensitive = connector?.SensitiveFields ?? [];
            var row = Call.Record(
                callId, CallDirection.AsyncAttempt, request.OperationId, connection?.Id, request.Caller, result.Outcome, (int)ms,
                time.GetUtcNow().UtcDateTime,
                attempt: attemptNumber,
                requestId: request.Id.ToString(),
                correlationId: request.CorrelationId,
                errorId: result.ErrorId,
                traceId: Activity.Current?.TraceId.ToString(),
                detail: result.Detail,
                requestPayload: masked ? PayloadMasker.Mask(message, sensitive) : null,
                responsePayload: masked ? PayloadMasker.Mask(value, sensitive) : null);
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

        return result;
    }

    private static AsyncAttemptResult Fail(AsyncAttemptKind kind, CallOutcome outcome, string? detail) =>
        new(kind, outcome, Guid.Empty, null, ErrorId.New().Value, detail, null, null, PolicyValues.Default);

    [LoggerMessage(EventId = 20, Level = LogLevel.Information, Message = "Async {IntegrationOperation} request {RequestId} attempt {Attempt} on {IntegrationConnection}: Success in {DurationMs} ms")]
    private static partial void AttemptSucceeded(ILogger logger, string integrationOperation, Guid requestId, int attempt, string? integrationConnection, long durationMs);

    [LoggerMessage(EventId = 21, Level = LogLevel.Warning, Message = "Async {IntegrationOperation} request {RequestId} attempt {Attempt} on {IntegrationConnection}: {IntegrationOutcome} in {DurationMs} ms. {IntegrationDetail}")]
    private static partial void AttemptFailed(ILogger logger, string integrationOperation, Guid requestId, int attempt, string? integrationConnection, CallOutcome integrationOutcome, string? integrationDetail, long durationMs);

    [LoggerMessage(EventId = 22, Level = LogLevel.Error, Message = "Async {IntegrationOperation} on {IntegrationConnection}: the connector threw")]
    private static partial void ConnectorCrashed(ILogger logger, Exception exception, string integrationOperation, string integrationConnection);

    [LoggerMessage(EventId = 23, Level = LogLevel.Error, Message = "The calls-log row {CallId} could not be written")]
    private static partial void CallLogFailed(ILogger logger, Exception exception, Guid callId);
}

internal static class AsyncLogLabels
{
    public const string RequestId = "integration_request_id";
}
