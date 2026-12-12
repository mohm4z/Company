using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BB.Application.Idempotency;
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
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections.Enums;
using Integration.Infrastructure.Connectors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;

namespace Integration.Infrastructure.Invocation;

/// <summary>
/// The shared invoke pipeline (docs/plans/INTEGRATION-PLAN.md §7 "Inside Integration"), in this order:
/// <list type="number">
/// <item>The caller (service token <c>client_id</c>) must be allowed for the capability (<c>Integration:Callers</c>), else
/// <c>Forbidden</c>.</item>
/// <item>Binding and connection from the config cache: missing → <c>NotConfigured</c>; disabled → <c>Disabled</c> (no
/// vendor call, still logged).</item>
/// <item>The contract's validation → <c>Invalid</c>; a non-idempotent operation also needs an idempotency key.</item>
/// <item>Budget = min(connection timeout of the operation, caller deadline − 250 ms); none left → <c>Timeout</c> without a
/// vendor call. The vendor call stops when the budget ends or the caller cancels.</item>
/// <item>The handler inside the connection's sync resilience: circuit breaker → one retry (idempotent operations only, and
/// only when the budget allows) → concurrency limit → rate limit.</item>
/// <item>Non-idempotent operations: the reply is kept per (caller, operation, key) for 24 h; a repeated key gets it back
/// without a second vendor call.</item>
/// <item>One calls-log row (metadata always, masked bodies when the connection's level is <c>Masked</c>), metrics, one log
/// line; an error id for every outcome but <c>Success</c>.</item>
/// </list>
/// </summary>
internal sealed partial class SyncInvoker(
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
    IIdempotencyStore idempotency,
    TimeProvider time,
    ILogger<SyncInvoker> logger) : ISyncInvoker
{
    /// <summary>Kept back from the caller's deadline so the reply still reaches it (D8).</summary>
    public static readonly TimeSpan DeadlineReserve = TimeSpan.FromMilliseconds(250);

    /// <summary>The pause before the one retry of an idempotent operation.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    public async Task<SyncResult<TResult>> InvokeAsync<TRequest, TResult>(SyncCall call, TRequest request, CancellationToken cancellationToken)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult>, new()
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(request);
        var run = new Run(call, Stopwatch.GetTimestamp(), Guid.NewGuid());

        // 1. Who is calling.
        if (!callers.CurrentValue.IsAllowed(call.Caller, call.Operation.CapabilityId))
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.Forbidden,
                $"Caller '{call.Caller}' may not use capability '{call.Operation.CapabilityId}' (Integration:Callers)."));
        }

        // 2. Which connection serves the capability, and is it on.
        var binding = await config.GetBindingAsync(call.Operation.CapabilityId, cancellationToken);
        if (binding is null)
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.NotConfigured,
                $"Capability '{call.Operation.CapabilityId}' is not bound to a connection."));
        }

        var connection = await config.GetConnectionAsync(binding.ConnectionId, cancellationToken);
        if (connection is null)
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.NotConfigured,
                $"Capability '{call.Operation.CapabilityId}' is bound to connection '{binding.ConnectionId}', which does not exist."));
        }

        run.Connection = connection;
        var connector = catalog.Find(connection.ConnectorId);
        run.Connector = connector;
        if (connector is null || !connector.Operations.Contains(call.Operation.Id, StringComparer.Ordinal))
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.NotConfigured,
                $"Connection '{connection.Id}' (connector '{connection.ConnectorId}') does not implement '{call.Operation.Id}'."));
        }

        if (!binding.Enabled || !connection.Enabled)
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.Disabled,
                !binding.Enabled ? $"The binding of '{binding.CapabilityId}' is disabled." : $"Connection '{connection.Id}' is disabled."));
        }

        // 3. The contract's own checks.
        var problems = services.GetServices<ISyncRequestValidator<TRequest>>().SelectMany(v => v.Validate(request)).ToList();
        if (problems.Count > 0)
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.Invalid, "Invalid request: " + string.Join("; ", problems)));
        }

        if (!call.Operation.Idempotent && string.IsNullOrWhiteSpace(call.IdempotencyKey))
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.Invalid,
                $"'{call.Operation.Id}' is not idempotent: the '{Contracts.Operations.IntegrationMetadata.IdempotencyKey}' metadata is required."));
        }

        var handler = services.GetKeyedService<ISyncHandler<TRequest, TResult>>(ConnectorServices.HandlerKey(connector.Id, call.Operation.Id));
        if (handler is null)
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.NotConfigured,
                $"Connector '{connector.Id}' has no sync handler for '{call.Operation.Id}'."));
        }

        var settings = ConnectorSettings.Validate(connector, connection.SettingsJson, applicationOptions.EnforceAllowedHosts);
        if (!settings.IsValid)
        {
            return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.NotConfigured,
                "The stored settings are not valid: " + string.Join("; ", settings.Errors.Select(e => $"{e.Field} {e.Message}"))));
        }

        // 6 (before the call). A repeated key of a non-idempotent operation gets the kept reply.
        string? keyHash = null;
        if (!call.Operation.Idempotent)
        {
            keyHash = KeyHash(call);
            var claim = await idempotency.ClaimAsync(keyHash, Fingerprint(request), cancellationToken);
            switch (claim.Status)
            {
                case IdempotencyClaimStatus.Completed:
                    var replay = Replay<TResult>(claim.Response!);
                    Replayed(logger, call.Operation.Id, connection.Id, call.Caller, replay.Outcome, replay.CallId);
                    metrics.Record(connection.Id, call.Operation.Id, CallDirection.Sync, replay.Outcome, Stopwatch.GetElapsedTime(run.Started));
                    return replay;
                case IdempotencyClaimStatus.InProgress:
                    return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.Unavailable,
                        "A call with the same idempotency key is still running."));
                case IdempotencyClaimStatus.Mismatch:
                    return await FinishAsync(run, request, Failure<TResult>(run, CallOutcome.Invalid,
                        "The idempotency key was already used with a different request."));
            }
        }

        // 4. The budget.
        var policy = connection.PolicyFor(call.Operation.Id);
        var budget = TimeSpan.FromMilliseconds(policy.TimeoutMs);
        if (call.Deadline is { } deadline)
        {
            var left = deadline - time.GetUtcNow() - DeadlineReserve;
            if (left < budget)
            {
                budget = left;
            }
        }

        SyncResult<TResult> result;
        if (budget <= TimeSpan.Zero)
        {
            result = Failure<TResult>(run, CallOutcome.Timeout, "The caller's deadline left no time for the vendor call.") with
            {
                OutcomeUnknown = false,
            };
        }
        else
        {
            // 5. The vendor call.
            var context = new ConnectorContext
            {
                ConnectionId = connection.Id,
                ConnectorId = connector.Id,
                Settings = settings.Settings!,
                Secrets = new CachedSecretReader(secrets, connection.Id),
                Http = httpClients.CreateClient(ConnectorHttp.ClientName(connector.Id)),
                CallId = run.CallId.ToString(),
                IdempotencyKey = call.IdempotencyKey,
                Deadline = time.GetUtcNow() + budget,
            };
            result = await ExecuteAsync(run, handler, request, context, policy, budget, cancellationToken);
        }

        if (keyHash is not null)
        {
            await KeepOrReleaseAsync(keyHash, result);
        }

        return await FinishAsync(run, request, result);
    }

    private async Task<SyncResult<TResult>> ExecuteAsync<TRequest, TResult>(
        Run run, ISyncHandler<TRequest, TResult> handler, TRequest request, ConnectorContext context,
        Domain.Connections.PolicyValues policy, TimeSpan budget, CancellationToken callerToken)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult>, new()
    {
        var state = resilience.For(run.Connection!.Id, run.Call.Operation.Id, policy);
        using var budgetSource = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        budgetSource.CancelAfter(budget);
        var ends = Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * Stopwatch.Frequency);
        var maxAttempts = run.Call.Operation.Idempotent && policy.MaxAttempts > 1 ? 2 : 1;

        Attempt<TResult>? last = null;
        try
        {
            await state.Breaker.ExecuteAsync(
                async token =>
                {
                    for (var attempt = 1; ; attempt++)
                    {
                        var attemptStarted = Stopwatch.GetTimestamp();
                        last = await AttemptAsync(state, handler, request, context, callerToken, token);
                        run.Attempts = attempt;
                        if (last.Kind != AttemptKind.Transient || attempt >= maxAttempts)
                        {
                            return last.Kind;
                        }

                        // One retry, only when what is left of the budget would fit another attempt like this one.
                        var tookTicks = Stopwatch.GetTimestamp() - attemptStarted;
                        var leftTicks = ends - Stopwatch.GetTimestamp();
                        if (leftTicks < tookTicks + (long)(RetryDelay.TotalSeconds * Stopwatch.Frequency))
                        {
                            return last.Kind;
                        }

                        await Task.Delay(RetryDelay, time, token);
                    }
                },
                budgetSource.Token);
        }
        catch (BrokenCircuitException)
        {
            return Failure<TResult>(run, CallOutcome.Unavailable,
                $"The circuit of '{run.Connection.Id}' / '{run.Call.Operation.Id}' is open on this pod: too many recent failures. No vendor call was made.");
        }
        catch (OperationCanceledException) when (budgetSource.IsCancellationRequested)
        {
            // Cancelled during the retry pause.
            last = new Attempt<TResult>(callerToken.IsCancellationRequested ? AttemptKind.CallerGone : AttemptKind.Timeout, null, null);
        }

        return ToResult(run, last!, budget);
    }

    private static async Task<Attempt<TResult>> AttemptAsync<TRequest, TResult>(
        SyncResilience.State state, ISyncHandler<TRequest, TResult> handler, TRequest request, ConnectorContext context,
        CancellationToken callerToken, CancellationToken token)
        where TResult : class
    {
        using var permit = state.Concurrency.AttemptAcquire();
        if (!permit.IsAcquired)
        {
            return new Attempt<TResult>(AttemptKind.LimitReached, null, $"The concurrency limit ({state.Policy.ConcurrencyLimit}) of this pod is reached.");
        }

        using var rate = state.Rate?.AttemptAcquire();
        if (rate is { IsAcquired: false })
        {
            return new Attempt<TResult>(AttemptKind.LimitReached, null, $"The rate limit ({state.Policy.RateLimitPerSecond}/s) of this pod is reached.");
        }

        try
        {
            var result = await handler.HandleAsync(request, context, token);
            return result.Kind switch
            {
                ConnectorResultKind.Success when result.Value is not null => new Attempt<TResult>(AttemptKind.Success, result, null),
                ConnectorResultKind.Success => new Attempt<TResult>(AttemptKind.Crashed, null, "The connector returned success without a value."),
                ConnectorResultKind.Rejected => new Attempt<TResult>(AttemptKind.Rejected, result, $"{result.Code}: {result.Message}"),
                ConnectorResultKind.Invalid => new Attempt<TResult>(AttemptKind.Invalid, result, result.Message),
                ConnectorResultKind.TransientFailure => new Attempt<TResult>(AttemptKind.Transient, result, result.Message),
                _ => new Attempt<TResult>(AttemptKind.Permanent, result, result.Message),
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new Attempt<TResult>(callerToken.IsCancellationRequested ? AttemptKind.CallerGone : AttemptKind.Timeout, null, null);
        }
        catch (HttpRequestException exception)
        {
            return new Attempt<TResult>(AttemptKind.Transient, null, $"The vendor cannot be reached ({exception.HttpRequestError}).");
        }
        catch (SecretNotSetException exception)
        {
            return new Attempt<TResult>(AttemptKind.NotConfigured, null, $"Secret '{exception.SecretName}' is not set.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new Attempt<TResult>(AttemptKind.Crashed, null, "The connector failed unexpectedly.") { Exception = exception };
        }
    }

    private static SyncResult<TResult> ToResult<TResult>(Run run, Attempt<TResult> attempt, TimeSpan budget)
        where TResult : class
    {
        var idempotent = run.Call.Operation.Idempotent;
        run.Exception = attempt.Exception;
        return attempt.Kind switch
        {
            AttemptKind.Success => new SyncResult<TResult> { Outcome = CallOutcome.Success, Value = attempt.Result!.Value, CallId = run.CallId },
            AttemptKind.Rejected => Failure<TResult>(run, CallOutcome.Rejected, attempt.Detail) with
            {
                RejectionCode = attempt.Result!.Code,
                RejectionMessage = attempt.Result.Message,
            },
            AttemptKind.Invalid => Failure<TResult>(run, CallOutcome.Invalid, "The vendor refused the request as invalid: " + attempt.Detail),
            AttemptKind.Timeout => Failure<TResult>(run, CallOutcome.Timeout, $"No answer from the vendor within {budget.TotalMilliseconds:0} ms.") with
            {
                OutcomeUnknown = !idempotent,
            },
            AttemptKind.CallerGone => Failure<TResult>(run, CallOutcome.Timeout, "The caller gave up (deadline or cancellation); the vendor call was cancelled.") with
            {
                OutcomeUnknown = !idempotent,
            },
            AttemptKind.NotConfigured => Failure<TResult>(run, CallOutcome.NotConfigured, attempt.Detail),
            _ => Failure<TResult>(run, CallOutcome.Unavailable, attempt.Detail),
        };
    }

    private async Task<SyncResult<TResult>> FinishAsync<TRequest, TResult>(Run run, TRequest request, SyncResult<TResult> result)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult>, new()
    {
        var elapsed = Stopwatch.GetElapsedTime(run.Started);
        var connectionId = run.Connection?.Id;
        var operation = run.Call.Operation.Id;
        metrics.Record(connectionId, operation, CallDirection.Sync, result.Outcome, elapsed);

        var scope = new Dictionary<string, object>
        {
            [LogLabels.Connection] = connectionId ?? string.Empty,
            [LogLabels.Operation] = operation,
            [LogLabels.CallId] = run.CallId.ToString(),
            [LogLabels.Caller] = run.Call.Caller,
            [LogLabels.Outcome] = result.Outcome.ToString(),
        };
        if (result.ErrorId is { } errorId)
        {
            scope[LogFields.ErrorId] = errorId;
        }

        using (logger.BeginScope(scope))
        {
            var ms = (long)elapsed.TotalMilliseconds;
            if (run.Exception is not null)
            {
                CallCrashed(logger, run.Exception, operation, connectionId, run.Call.Caller, result.Outcome, ms);
            }
            else if (result.Outcome is CallOutcome.Success)
            {
                CallSucceeded(logger, operation, connectionId, run.Call.Caller, ms);
            }
            else if (result.Outcome is CallOutcome.Rejected)
            {
                CallRejected(logger, operation, connectionId, run.Call.Caller, result.RejectionCode, ms);
            }
            else
            {
                CallFailed(logger, operation, connectionId, run.Call.Caller, result.Outcome, result.Detail, ms);
            }
        }

        var level = run.Connection?.LogLevel ?? CallLogLevel.Metadata;
        if (level != CallLogLevel.None)
        {
            var masked = level == CallLogLevel.Masked;
            var sensitive = run.Connector?.SensitiveFields ?? [];
            var row = Call.Record(
                run.CallId, CallDirection.Sync, operation, connectionId, run.Call.Caller, result.Outcome, (int)elapsed.TotalMilliseconds,
                time.GetUtcNow().UtcDateTime,
                attempt: Math.Max(run.Attempts, 1),
                requestId: run.Call.IdempotencyKey,
                errorId: result.ErrorId,
                traceId: Activity.Current?.TraceId.ToString(),
                detail: result.Outcome == CallOutcome.Rejected ? $"{result.RejectionCode}: {result.RejectionMessage}" : result.Detail,
                requestPayload: masked ? PayloadMasker.Mask(request, sensitive) : null,
                responsePayload: masked ? PayloadMasker.Mask(result.Value, sensitive) : null);
            try
            {
                // The vendor call already happened: the row is written even when the caller has gone.
                await callLog.WriteAsync(row, CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The caller still gets the outcome; the missing row is an error of its own.
                using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
                {
                    CallLogFailed(logger, exception, run.CallId);
                }
            }
        }

        return result;
    }

    private async Task KeepOrReleaseAsync<TResult>(string keyHash, SyncResult<TResult> result)
        where TResult : class, IMessage<TResult>, new()
    {
        // A definite answer is kept: a repeat of the key gets it without a second vendor call. Anything else (vendor down,
        // timeout, circuit open) is released, so a retry with the same key runs again (and passes the key to the vendor).
        if (result.Outcome is CallOutcome.Success or CallOutcome.Rejected or CallOutcome.Invalid)
        {
            var stored = new StoredReply(
                result.Outcome, result.CallId, result.ErrorId, result.RejectionCode, result.RejectionMessage,
                result.Value is null ? null : Convert.ToBase64String(result.Value.ToByteArray()));
            await idempotency.CompleteAsync(keyHash, new IdempotentResponse(200, ReplyContentType, null, JsonSerializer.SerializeToUtf8Bytes(stored)), CancellationToken.None);
        }
        else
        {
            await idempotency.ReleaseAsync(keyHash, CancellationToken.None);
        }
    }

    private static SyncResult<TResult> Replay<TResult>(IdempotentResponse response)
        where TResult : class, IMessage<TResult>, new()
    {
        var stored = JsonSerializer.Deserialize<StoredReply>(response.Body)
            ?? throw new InvalidOperationException("A kept sync reply could not be read.");
        var parser = new MessageParser<TResult>(() => new TResult());
        return new SyncResult<TResult>
        {
            Outcome = stored.Outcome,
            CallId = stored.CallId,
            ErrorId = stored.ErrorId,
            RejectionCode = stored.RejectionCode,
            RejectionMessage = stored.RejectionMessage,
            Value = stored.Value is null ? null : parser.ParseFrom(Convert.FromBase64String(stored.Value)),
            Replayed = true,
        };
    }

    /// <summary>(caller, operation, key) → one row of IDEMPOTENCY_KEYS; another caller's equal key is another row.</summary>
    internal static string KeyHash(SyncCall call) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"sync\n{call.Caller}\n{call.Operation.Id}\n{call.IdempotencyKey}")));

    private static string Fingerprint(IMessage request) => Convert.ToHexString(SHA256.HashData(request.ToByteArray()));

    private static SyncResult<TResult> Failure<TResult>(Run run, CallOutcome outcome, string? detail)
        where TResult : class =>
        new() { Outcome = outcome, CallId = run.CallId, ErrorId = ErrorId.New().Value, Detail = detail };

    private const string ReplyContentType = "application/vnd.company.integration-sync-reply+json";

    private sealed record StoredReply(CallOutcome Outcome, Guid CallId, string? ErrorId, string? RejectionCode, string? RejectionMessage, string? Value);

    private sealed record Attempt<TResult>(AttemptKind Kind, ConnectorResult<TResult>? Result, string? Detail)
    {
        public Exception? Exception { get; init; }
    }

    private sealed class Run(SyncCall call, long started, Guid callId)
    {
        public SyncCall Call { get; } = call;

        public long Started { get; } = started;

        public Guid CallId { get; } = callId;

        public ConnectionConfig? Connection { get; set; }

        public ConnectorDescriptor? Connector { get; set; }

        public int Attempts { get; set; }

        public Exception? Exception { get; set; }
    }

    [LoggerMessage(EventId = 10, Level = LogLevel.Information, Message = "Sync {IntegrationOperation} on {IntegrationConnection} for {IntegrationCaller}: Success in {DurationMs} ms")]
    private static partial void CallSucceeded(ILogger logger, string integrationOperation, string? integrationConnection, string integrationCaller, long durationMs);

    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "Sync {IntegrationOperation} on {IntegrationConnection} for {IntegrationCaller}: Rejected {RejectionCode} in {DurationMs} ms")]
    private static partial void CallRejected(ILogger logger, string integrationOperation, string? integrationConnection, string integrationCaller, string? rejectionCode, long durationMs);

    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "Sync {IntegrationOperation} on {IntegrationConnection} for {IntegrationCaller}: {IntegrationOutcome} in {DurationMs} ms. {IntegrationDetail}")]
    private static partial void CallFailed(ILogger logger, string integrationOperation, string? integrationConnection, string integrationCaller, CallOutcome integrationOutcome, string? integrationDetail, long durationMs);

    [LoggerMessage(EventId = 13, Level = LogLevel.Error, Message = "Sync {IntegrationOperation} on {IntegrationConnection} for {IntegrationCaller}: the connector threw; {IntegrationOutcome} in {DurationMs} ms")]
    private static partial void CallCrashed(ILogger logger, Exception exception, string integrationOperation, string? integrationConnection, string integrationCaller, CallOutcome integrationOutcome, long durationMs);

    [LoggerMessage(EventId = 14, Level = LogLevel.Information, Message = "Sync {IntegrationOperation} on {IntegrationConnection} for {IntegrationCaller}: repeated idempotency key, kept {IntegrationOutcome} of call {OriginalCallId} returned")]
    private static partial void Replayed(ILogger logger, string integrationOperation, string integrationConnection, string integrationCaller, CallOutcome integrationOutcome, Guid originalCallId);

    [LoggerMessage(EventId = 15, Level = LogLevel.Error, Message = "The calls-log row {CallId} could not be written")]
    private static partial void CallLogFailed(ILogger logger, Exception exception, Guid callId);
}

/// <summary>Log fields of a call (docs/plans/INTEGRATION-PLAN.md §15), written as <c>labels.*</c>.</summary>
internal static class LogLabels
{
    public const string Connection = "integration_connection";
    public const string Operation = "integration_operation";
    public const string CallId = "integration_call_id";
    public const string Caller = "integration_caller";
    public const string Outcome = "integration_outcome";
}
