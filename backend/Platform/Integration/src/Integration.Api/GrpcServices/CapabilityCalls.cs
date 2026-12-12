using BB.Domain;
using BB.Grpc;
using BB.Security.ServiceCallers;
using Google.Protobuf;
using Grpc.Core;
using Integration.Application.Features.Invoke;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Integration.Domain.Calls.Enums;

namespace Integration.Api.GrpcServices;

/// <summary>
/// What every capability service does around the shared invoke pipeline (docs/plans/INTEGRATION-PLAN.md §7): the call's
/// caller, deadline and idempotency key from the gRPC context in, <see cref="CallInfo"/> out. Business outcomes travel
/// with status OK; only <c>Forbidden</c> becomes a status (<c>PERMISSION_DENIED</c>, with the error id and call id as
/// trailers), so the client's retry policy never retries an answer. A failed outcome carries its <c>ITG</c> error
/// (<see cref="SyncResult{TResult}.Error"/>): in <c>CallInfo.error_status</c>, or the <c>ErrorInfo</c> of the status.
/// </summary>
internal static class CapabilityCalls
{
    /// <summary>The scope every capability service requires (Identity maps it to the audience "integration").</summary>
    public const string Scope = "integration.invoke";

    public static SyncCall ToSyncCall(this ServerCallContext context, string operationId)
    {
        var caller = context.GetHttpContext().User.FindFirst(ServiceCallerDefaults.ClientIdClaim)?.Value ?? string.Empty;
        DateTimeOffset? deadline = context.Deadline == DateTime.MaxValue ? null : new DateTimeOffset(context.Deadline, TimeSpan.Zero);
        var key = context.RequestHeaders.GetValue(IntegrationMetadata.IdempotencyKey);
        return new SyncCall(IntegrationOperations.Get(operationId), caller, deadline, string.IsNullOrWhiteSpace(key) ? null : key);
    }

    public static CallInfo ToCallInfo<TResult>(this SyncResult<TResult> result)
        where TResult : class
    {
        if (result.Outcome == CallOutcome.Forbidden)
        {
            // PERMISSION_DENIED with SEC-ITG Call.Forbidden in an ErrorInfo (BB.Grpc, plan §7), the error id and call id as trailers.
            throw Result.Failure(result.Error!).ToRpcException(new Metadata
            {
                { IntegrationMetadata.ErrorIdTrailer, result.ErrorId ?? string.Empty },
                { IntegrationMetadata.CallIdTrailer, result.CallId.ToString() },
            });
        }

        var info = new CallInfo
        {
            Outcome = result.Outcome switch
            {
                CallOutcome.Success => Outcome.Success,
                CallOutcome.Rejected => Outcome.Rejected,
                CallOutcome.Invalid => Outcome.Invalid,
                CallOutcome.Disabled => Outcome.Disabled,
                CallOutcome.NotConfigured => Outcome.NotConfigured,
                CallOutcome.Timeout => Outcome.Timeout,
                _ => Outcome.Unavailable,
            },
            CallId = result.CallId.ToString(),
            ErrorId = result.ErrorId ?? string.Empty,
            OutcomeUnknown = result.OutcomeUnknown,
        };
        if (result.Outcome == CallOutcome.Rejected)
        {
            info.Rejection = new Rejection { Code = result.RejectionCode ?? string.Empty, Message = result.RejectionMessage ?? string.Empty };
        }

        if (result.Error is { } error)
        {
            // The outcome's ITG code travels with it (docs/plans/ERROR-HANDLING-PLAN.md §7, §8).
            info.ErrorStatus = GrpcErrors.ToRpcStatus([error]).ToByteString();
        }

        return info;
    }
}
