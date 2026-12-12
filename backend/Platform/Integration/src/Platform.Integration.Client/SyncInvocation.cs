using BB.Domain.Errors;
using BB.Grpc;
using BB.Observability;
using BB.Observability.Errors;
using Grpc.Core;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Platform.Integration.Client;

/// <summary>
/// What every capability facade does (docs/plans/INTEGRATION-PLAN.md §7): the idempotency key of a write, the call's
/// deadline, and one <see cref="IntegrationResult{T}"/> from either the reply's <see cref="CallInfo"/> or the gRPC
/// status. The transport (round-robin over every Integration.Api pod, service token, retry of reads on another pod,
/// circuit breaker) is BB.Grpc's.
/// </summary>
internal sealed partial class SyncInvocation(IOptionsMonitor<IntegrationClientOptions> options, TimeProvider time, ILogger<SyncInvocation> logger)
{
    public async Task<IntegrationResult<TResult>> InvokeAsync<TRequest, TResponse, TResult>(
        OperationInfo operation,
        TRequest request,
        InvokeOptions invokeOptions,
        Func<TRequest, CallOptions, AsyncUnaryCall<TResponse>> call,
        Func<TResponse, (CallInfo? Info, TResult? Result)> read,
        CancellationToken cancellationToken)
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(invokeOptions);
        if (!operation.Idempotent && string.IsNullOrWhiteSpace(invokeOptions.IdempotencyKey))
        {
            throw new ArgumentException(
                $"'{operation.Id}' is not idempotent: pass InvokeOptions.IdempotencyKey (one per business action, the same on a retry).",
                nameof(invokeOptions));
        }

        var headers = new Metadata();
        if (!string.IsNullOrWhiteSpace(invokeOptions.IdempotencyKey))
        {
            headers.Add(IntegrationMetadata.IdempotencyKey, invokeOptions.IdempotencyKey);
        }

        // No deadline here: BB.Grpc gives the call Grpc:Clients:integration:Timeout (and never more than the incoming
        // deadline of a gRPC call being served).
        var timeout = invokeOptions.Timeout ?? options.CurrentValue.TimeoutFor(operation.CapabilityId);
        DateTime? deadline = timeout is { } t ? time.GetUtcNow().UtcDateTime + t : null;

        try
        {
            var response = await call(request, new CallOptions(headers, deadline, cancellationToken));
            var (info, result) = read(response);
            return FromCallInfo(operation, info, result);
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The caller cancelled the Integration call.", exception, cancellationToken);
        }
        catch (RpcException exception)
        {
            return FromStatus<TResult>(operation, exception);
        }
    }

    private IntegrationResult<TResult> FromCallInfo<TResult>(OperationInfo operation, CallInfo? info, TResult? result)
        where TResult : class
    {
        if (info is null)
        {
            return Unreadable(Transport<TResult>(operation, IntegrationOutcome.Unavailable, "The reply has no CallInfo.", null, null));
        }

        var outcome = info.Outcome switch
        {
            Outcome.Success when result is not null => IntegrationOutcome.Success,
            Outcome.Rejected => IntegrationOutcome.Rejected,
            Outcome.Invalid => IntegrationOutcome.Invalid,
            Outcome.Disabled => IntegrationOutcome.Disabled,
            Outcome.NotConfigured => IntegrationOutcome.NotConfigured,
            Outcome.Timeout => IntegrationOutcome.Timeout,
            _ => IntegrationOutcome.Unavailable,
        };
        if (outcome == IntegrationOutcome.Unavailable && info.Outcome == Outcome.Success)
        {
            return Unreadable(Transport<TResult>(operation, outcome, "A Success reply without a result.", info.CallId, null));
        }

        var answer = new IntegrationResult<TResult>
        {
            Outcome = outcome,
            Value = outcome == IntegrationOutcome.Success ? result : null,
            Rejection = outcome == IntegrationOutcome.Rejected ? new IntegrationRejection(info.Rejection?.Code ?? string.Empty, info.Rejection?.Message ?? string.Empty) : null,
            CallId = Empty(info.CallId),
            ErrorId = outcome == IntegrationOutcome.Success ? null : Empty(info.ErrorId) ?? ErrorId.New().Value,
            OutcomeUnknown = info.OutcomeUnknown,
        };
        if (!answer.IsSuccess && info.HasErrorStatus && GrpcErrors.ErrorsOf(info.ErrorStatus, answer.ErrorId) is [var error, ..])
        {
            // Integration's own ITG code of the outcome (plan §7, §8); its error id is the one of the call.
            answer = answer with { Error = error with { ErrorId = error.ErrorId ?? answer.ErrorId } };
        }
        if (!answer.IsSuccess)
        {
            NotSuccessful(logger, operation.Id, answer.Outcome, answer.CallId, answer.ErrorId);
        }

        return answer;
    }

    /// <summary>The gRPC status of a failed call → the outcome of the §7 table.</summary>
    private IntegrationResult<TResult> FromStatus<TResult>(OperationInfo operation, RpcException exception)
        where TResult : class
    {
        var outcome = exception.StatusCode switch
        {
            StatusCode.InvalidArgument => IntegrationOutcome.Invalid,
            StatusCode.DeadlineExceeded => IntegrationOutcome.Timeout,
            StatusCode.PermissionDenied or StatusCode.Unauthenticated => IntegrationOutcome.Forbidden,
            _ => IntegrationOutcome.Unavailable,
        };
        var result = Transport<TResult>(
            operation, outcome, $"{exception.StatusCode}: {exception.Status.Detail}",
            Empty(exception.Trailers.GetValue(IntegrationMetadata.CallIdTrailer)),
            Empty(exception.Trailers.GetValue(IntegrationMetadata.ErrorIdTrailer)));
        // The server's code (SEC-ITG Call.Forbidden in the ErrorInfo of PERMISSION_DENIED), else the platform's (plan §7).
        var error = exception.ToError();
        result = result with { Error = error with { ErrorId = error.ErrorId ?? result.ErrorId } };
        return outcome == IntegrationOutcome.Timeout ? result with { OutcomeUnknown = !operation.Idempotent } : result;
    }

    private IntegrationResult<TResult> Transport<TResult>(OperationInfo operation, IntegrationOutcome outcome, string detail, string? callId, string? errorId)
        where TResult : class
    {
        // Integration logged its own error id when it answered with one; otherwise the failure is only known here.
        var id = errorId ?? ErrorId.New().Value;
        using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = id }))
        {
            TransportFailed(logger, operation.Id, outcome, detail);
        }

        return new IntegrationResult<TResult> { Outcome = outcome, CallId = callId, ErrorId = id, Detail = detail };
    }

    /// <summary>A reply this client cannot use: the dependency did not give an answer (<c>INT-PLT-0001</c>).</summary>
    private static IntegrationResult<TResult> Unreadable<TResult>(IntegrationResult<TResult> result)
        where TResult : class =>
        result with { Error = PlatformErrorCodes.Dependency.Unavailable.ToError() with { ErrorId = result.ErrorId } };

    private static string? Empty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Integration call {IntegrationOperation} failed: {IntegrationOutcome} ({Detail})")]
    private static partial void TransportFailed(ILogger logger, string integrationOperation, IntegrationOutcome integrationOutcome, string detail);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Integration call {IntegrationOperation}: {IntegrationOutcome} (call {IntegrationCallId}, error id {IntegrationErrorId})")]
    private static partial void NotSuccessful(ILogger logger, string integrationOperation, IntegrationOutcome integrationOutcome, string? integrationCallId, string? integrationErrorId);
}
