using BB.Application.Messaging;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Domain.AsyncRequests;
using Integration.Domain.AsyncRequests.Enums;

namespace Integration.Application.Features.AsyncRequests.Commands;

/// <summary>
/// <c>POST /integration/async-requests/{id}/replay</c> (docs/plans/INTEGRATION-PLAN.md §8 step 4, §11): a <c>Failed</c> request
/// runs again with the same request id (a new round of attempts); 409 in any other state. Audited.
/// </summary>
public sealed class ReplayAsyncRequestCommandHandler(IAsyncRequestRepository requests, IUnitOfWork unitOfWork, IClock clock)
{
    public async Task<Result<AsyncRequestState>> Handle(Guid requestId, CancellationToken cancellationToken)
    {
        var request = await requests.GetAsync(requestId, cancellationToken);
        if (request is null)
        {
            return Result.Failure<AsyncRequestState>(AsyncRequestErrors.NotFound(requestId));
        }

        var from = request.State;
        var replayed = request.Replay(clock.UtcNow);
        if (replayed.IsFailure)
        {
            return Result.Failure<AsyncRequestState>([.. replayed.Errors]);
        }

        requests.AddAction(AsyncRequestAction.Record(requestId, AsyncRequestAction.Replay, from.ToString(), clock.UtcNow));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return request.State;
    }
}

/// <summary>
/// <c>POST /integration/async-requests/{id}/cancel</c>: a <c>Pending</c>, <c>WaitingRetry</c> or <c>Paused</c> request stops;
/// the caller gets a <c>Cancelled</c> result. 409 in any other state. Audited.
/// </summary>
public sealed class CancelAsyncRequestCommandHandler(
    IAsyncRequestRepository requests, IUnitOfWork unitOfWork, IClock clock, IOutbox outbox, IntegrationAsyncOptions options)
{
    public async Task<Result<AsyncRequestState>> Handle(Guid requestId, CancellationToken cancellationToken)
    {
        var request = await requests.GetAsync(requestId, cancellationToken);
        if (request is null)
        {
            return Result.Failure<AsyncRequestState>(AsyncRequestErrors.NotFound(requestId));
        }

        var from = request.State;
        var cancelled = request.Cancel(clock.UtcNow);
        if (cancelled.IsFailure)
        {
            return Result.Failure<AsyncRequestState>([.. cancelled.Errors]);
        }

        requests.AddAction(AsyncRequestAction.Record(requestId, AsyncRequestAction.Cancel, from.ToString(), clock.UtcNow));
        AsyncResults.Enqueue(outbox, options, request);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return request.State;
    }
}
