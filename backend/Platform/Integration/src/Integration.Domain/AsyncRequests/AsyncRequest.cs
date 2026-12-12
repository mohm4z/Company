using BB.Domain;
using Integration.Domain.AsyncRequests.Enums;

namespace Integration.Domain.AsyncRequests;

/// <summary>
/// An async request received from <c>integration.requests.v1</c> (docs/plans/INTEGRATION-PLAN.md §8 <c>INT_ASYNC_REQUESTS</c>).
/// The request id is the idempotency key end to end. Integration.Worker leases a due row (<see cref="LeaseToken"/>,
/// <see cref="LeaseUntilUtc"/>), runs one attempt and records it here; a final state (<see cref="AsyncRequestState.Succeeded"/>,
/// <see cref="AsyncRequestState.Failed"/>, <see cref="AsyncRequestState.Cancelled"/>) is published to the caller.
/// </summary>
public sealed class AsyncRequest
{
    public const int DetailMaxLength = 1000;

    private AsyncRequest(Guid id, string operationId, string caller, string payloadJson, DateTime nowUtc)
    {
        Id = id;
        OperationId = operationId;
        Caller = caller;
        PayloadJson = payloadJson;
        State = AsyncRequestState.Pending;
        NextAttemptAtUtc = nowUtc;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    public Guid Id { get; private init; }

    /// <summary>The order of receipt (database identity): requests with one ordering key run in this order.</summary>
    public long Sequence { get; private init; }

    public string OperationId { get; private init; }

    public string Caller { get; private init; }

    public string? CorrelationId { get; private init; }

    public string? OrderingKey { get; private init; }

    /// <summary>Whether a later request with the same ordering key waits for this one (the operation's policy when received).</summary>
    public bool Ordered { get; private init; }

    public string PayloadJson { get; private init; }

    public string? TraceParent { get; private init; }

    public AsyncRequestState State { get; private set; }

    /// <summary>Every vendor attempt so far, replays included (the attempt number of the calls-log rows).</summary>
    public int Attempts { get; private set; }

    /// <summary><see cref="Attempts"/> when the current round started (0, or the count at the last replay).</summary>
    public int RoundStartAttempts { get; private set; }

    public DateTime? NextAttemptAtUtc { get; private set; }

    /// <summary>A worker pod owns the attempt until then (a killed pod's row is retried after it).</summary>
    public DateTime? LeaseUntilUtc { get; private set; }

    /// <summary>The lease of the pod that runs the attempt now; a pod whose lease was taken over cannot save its outcome.</summary>
    public Guid? LeaseToken { get; private set; }

    public string? ConnectionId { get; private set; }

    /// <summary>The last attempt's outcome (a <c>CallOutcome</c> name).</summary>
    public string? LastOutcome { get; private set; }

    public string? LastDetail { get; private set; }

    public string? LastErrorId { get; private set; }

    public Guid? LastCallId { get; private set; }

    /// <summary>The vendor's reason code when it refused the request (<see cref="AsyncRequestState.Failed"/> as "Rejected").</summary>
    public string? RejectionCode { get; private set; }

    /// <summary>The operation's result message as protobuf JSON, once <see cref="AsyncRequestState.Succeeded"/>.</summary>
    public string? ResultJson { get; private set; }

    public DateTime CreatedAtUtc { get; private init; }

    public DateTime UpdatedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    /// <summary>Attempts in the current round, against the policy's maximum.</summary>
    public int RoundAttempts => Attempts - RoundStartAttempts;

    public bool IsFinal => State is AsyncRequestState.Succeeded or AsyncRequestState.Failed or AsyncRequestState.Cancelled;

    public static AsyncRequest Receive(
        Guid id, string operationId, string caller, string payloadJson, string? correlationId, string? orderingKey, bool ordered,
        string? traceParent, DateTime nowUtc) =>
        new(id, operationId, caller, payloadJson, nowUtc)
        {
            CorrelationId = correlationId,
            OrderingKey = orderingKey,
            Ordered = ordered,
            TraceParent = traceParent,
        };

    /// <summary>The connection or binding is off: not attempted, not counted; checked again at <paramref name="checkAgainAtUtc"/>.</summary>
    public void Pause(string? connectionId, string detail, DateTime checkAgainAtUtc, DateTime nowUtc)
    {
        State = AsyncRequestState.Paused;
        ConnectionId = connectionId ?? ConnectionId;
        LastDetail = Cut(detail);
        NextAttemptAtUtc = checkAgainAtUtc;
        EndLease(nowUtc);
    }

    /// <summary>One vendor attempt was made (or refused before the vendor: forbidden, not configured, circuit open).</summary>
    public void RecordAttempt(string? connectionId, Guid callId, string outcome, string? errorId, string? detail, DateTime nowUtc)
    {
        Attempts++;
        ConnectionId = connectionId ?? ConnectionId;
        LastCallId = callId;
        LastOutcome = outcome;
        LastErrorId = errorId;
        LastDetail = detail is null ? null : Cut(detail);
        UpdatedAtUtc = nowUtc;
    }

    public void ScheduleRetry(DateTime nextAttemptAtUtc, DateTime nowUtc)
    {
        State = AsyncRequestState.WaitingRetry;
        NextAttemptAtUtc = nextAttemptAtUtc;
        EndLease(nowUtc);
    }

    public void Succeed(string resultJson, DateTime nowUtc)
    {
        State = AsyncRequestState.Succeeded;
        ResultJson = resultJson;
        RejectionCode = null;
        Complete(nowUtc);
    }

    /// <summary>The dead-letter state: <paramref name="rejectionCode"/> when the vendor refused it, else a failure.</summary>
    public void Fail(string? rejectionCode, DateTime nowUtc)
    {
        State = AsyncRequestState.Failed;
        RejectionCode = rejectionCode;
        Complete(nowUtc);
    }

    /// <summary>An operator runs a failed request again (same request id, a new round of attempts).</summary>
    public Result Replay(DateTime nowUtc)
    {
        if (State != AsyncRequestState.Failed)
        {
            return Result.Failure(AsyncRequestErrors.WrongState(Id, State, "replayed", "Failed"));
        }

        State = AsyncRequestState.Pending;
        RoundStartAttempts = Attempts;
        RejectionCode = null;
        CompletedAtUtc = null;
        NextAttemptAtUtc = nowUtc;
        EndLease(nowUtc);
        return Result.Success();
    }

    /// <summary>An operator stops a request that has not finished. An attempt running now can no longer save its outcome.</summary>
    public Result Cancel(DateTime nowUtc)
    {
        if (State is not (AsyncRequestState.Pending or AsyncRequestState.WaitingRetry or AsyncRequestState.Paused))
        {
            return Result.Failure(AsyncRequestErrors.WrongState(Id, State, "cancelled", "Pending, WaitingRetry or Paused"));
        }

        State = AsyncRequestState.Cancelled;
        Complete(nowUtc);
        return Result.Success();
    }

    private void Complete(DateTime nowUtc)
    {
        CompletedAtUtc = nowUtc;
        NextAttemptAtUtc = null;
        EndLease(nowUtc);
    }

    private void EndLease(DateTime nowUtc)
    {
        LeaseUntilUtc = null;
        LeaseToken = null;
        UpdatedAtUtc = nowUtc;
    }

    private static string Cut(string value) => value.Length > DetailMaxLength ? value[..DetailMaxLength] : value;

#pragma warning disable CS8618 // Used by EF Core only.
    private AsyncRequest()
    {
    }
#pragma warning restore CS8618
}
