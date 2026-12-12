using BB.Application.Messaging;
using Integration.Application.Features.AsyncRequests;
using Integration.Domain.AsyncRequests;
using Integration.Domain.AsyncRequests.Enums;
using Integration.Domain.Connections;
using Integration.Infrastructure.Invocation;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Integration.Infrastructure.Async;

/// <summary>
/// Runs one attempt of one leased request and stores what follows (docs/plans/INTEGRATION-PLAN.md §8 steps 2-6): success →
/// <c>Succeeded</c>; rejected or permanent → <c>Failed</c>; transient → <c>WaitingRetry</c> with exponential back-off and
/// jitter, or <c>Failed</c> after the policy's maximum attempts; connection or binding off → <c>Paused</c> (not counted).
/// A final state publishes the result to the caller through the outbox in the same save. The save needs the lease token
/// this pod took: a pod whose lease ran out (another pod took the row) or whose row was cancelled saves nothing.
/// </summary>
internal sealed partial class AsyncRequestProcessor(
    IntegrationDbContext db, AsyncInvoker invoker, IOutbox outbox, IntegrationAsyncOptions options, TimeProvider time,
    ILogger<AsyncRequestProcessor> logger)
{
    public async Task ProcessAsync(Guid requestId, Guid leaseToken, CancellationToken cancellationToken)
    {
        var request = await db.AsyncRequests.FirstOrDefaultAsync(r => r.Id == requestId && r.LeaseToken == leaseToken, cancellationToken);
        if (request is null || request.IsFinal)
        {
            return;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            [AsyncLogLabels.RequestId] = request.Id.ToString(),
            [LogLabels.Operation] = request.OperationId,
            [LogLabels.Caller] = request.Caller,
        });

        var result = await invoker.AttemptAsync(request, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        if (result.Kind == AsyncAttemptKind.Paused)
        {
            if (request.State != AsyncRequestState.Paused)
            {
                Paused(logger, request.Id, request.OperationId, result.Detail);
            }

            request.Pause(result.ConnectionId, result.Detail ?? "Disabled.", now + options.PausedRecheck, now);
        }
        else
        {
            request.RecordAttempt(result.ConnectionId, result.CallId, result.Outcome.ToString(), result.ErrorId, result.Detail, now);
            switch (result.Kind)
            {
                case AsyncAttemptKind.Succeeded:
                    request.Succeed(result.ResultJson!, now);
                    break;
                case AsyncAttemptKind.Rejected:
                    request.Fail(result.RejectionCode ?? "rejected", now);
                    break;
                case AsyncAttemptKind.Permanent:
                    request.Fail(null, now);
                    break;
                default:
                    if (request.RoundAttempts >= result.Policy.MaxAttempts)
                    {
                        request.Fail(null, now);
                    }
                    else
                    {
                        request.ScheduleRetry(now + Backoff(result.Policy, request.RoundAttempts, options.Jitter), now);
                    }

                    break;
            }

            if (request.IsFinal)
            {
                AsyncResults.Enqueue(outbox, options, request);
                Finished(logger, request.Id, request.OperationId, request.State, request.Attempts);
            }
        }

        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            LeaseLost(logger, request.Id);
        }
    }

    /// <summary>
    /// The pause before attempt <paramref name="attempts"/> + 1: the policy's first delay, doubled per attempt, at most the
    /// policy's maximum, ± <paramref name="jitter"/> (so retries of many requests spread out).
    /// </summary>
    internal static TimeSpan Backoff(PolicyValues policy, int attempts, double jitter, Random? random = null)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 30);
        var delay = Math.Min(policy.RetryInitialDelayMs * Math.Pow(2, exponent), policy.RetryMaxDelayMs);
        var factor = 1 + (jitter * ((2 * (random ?? Random.Shared).NextDouble()) - 1));
        return TimeSpan.FromMilliseconds(Math.Max(0, delay * factor));
    }

    [LoggerMessage(EventId = 30, Level = LogLevel.Warning, Message = "Async request {RequestId} ({IntegrationOperation}) is paused: {IntegrationDetail}")]
    private static partial void Paused(ILogger logger, Guid requestId, string integrationOperation, string? integrationDetail);

    [LoggerMessage(EventId = 31, Level = LogLevel.Information, Message = "Async request {RequestId} ({IntegrationOperation}) finished {State} after {Attempts} attempts")]
    private static partial void Finished(ILogger logger, Guid requestId, string integrationOperation, AsyncRequestState state, int attempts);

    [LoggerMessage(EventId = 32, Level = LogLevel.Warning, Message = "Async request {RequestId}: this pod lost its lease (taken over after it ran out, or cancelled); the attempt's outcome is not saved here")]
    private static partial void LeaseLost(ILogger logger, Guid requestId);
}
