using BB.Application.Messaging;
using Integration.Contracts.Messaging;
using Integration.Domain.AsyncRequests;
using Integration.Domain.AsyncRequests.Enums;

namespace Integration.Application.Features.AsyncRequests;

/// <summary>Publishes a request's final state to its caller (docs/plans/INTEGRATION-PLAN.md §8 step 6), in the same save as the state.</summary>
public static class AsyncResults
{
    public static IntegrationResultMessage For(AsyncRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = request.State switch
        {
            AsyncRequestState.Succeeded => AsyncOutcomes.Succeeded,
            AsyncRequestState.Failed when request.RejectionCode is not null => AsyncOutcomes.Rejected,
            AsyncRequestState.Failed => AsyncOutcomes.Failed,
            AsyncRequestState.Cancelled => AsyncOutcomes.Cancelled,
            _ => throw new InvalidOperationException($"Async request {request.Id} is {request.State}, not final."),
        };
        return new IntegrationResultMessage(
            request.Id, request.OperationId, request.Caller, request.CorrelationId, outcome,
            outcome == AsyncOutcomes.Succeeded ? request.ResultJson : null,
            outcome == AsyncOutcomes.Succeeded ? null : request.LastErrorId,
            request.RejectionCode,
            outcome == AsyncOutcomes.Succeeded ? null : request.LastDetail,
            request.Attempts,
            request.CompletedAtUtc ?? request.UpdatedAtUtc);
    }

    /// <summary>Adds the result message to Integration's outbox; the caller's SaveChanges sends it with the state change.</summary>
    public static void Enqueue(IOutbox outbox, IntegrationAsyncOptions options, AsyncRequest request)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(request);
        outbox.Enqueue(options.ResultsTopicFor(request.Caller), request.OrderingKey ?? request.Id.ToString(), For(request));
    }
}
