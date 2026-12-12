using BB.Observability;
using BB.Observability.Errors;
using Integration.Application.Features.AsyncRequests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Integration.Infrastructure.Async;

/// <summary>Wakes the pump early: a request was received, so it need not wait for the next poll.</summary>
internal sealed class AsyncRequestSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Set()
    {
        if (_signal.CurrentCount == 0)
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already set.
            }
        }
    }

    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _signal.WaitAsync(timeout, cancellationToken);
}

/// <summary>
/// The retry pump of Integration.Worker (docs/plans/INTEGRATION-PLAN.md §8 step 3): leases due requests
/// (<see cref="AsyncRequestLeases"/>) and runs up to <see cref="IntegrationAsyncOptions.Parallelism"/> attempts at a time,
/// each in its own scope. Every pod runs one; they share the work through the row locks. When the host stops, running
/// attempts are cancelled and their rows come back to any pod once the lease ends.
/// </summary>
internal sealed partial class AsyncRequestPump(
    IServiceScopeFactory scopes, AsyncRequestSignal signal, IntegrationAsyncOptions options, ILogger<AsyncRequestPump> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var full = false;
            try
            {
                IReadOnlyList<(Guid RequestId, Guid Token)> leased;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    leased = await scope.ServiceProvider.GetRequiredService<AsyncRequestLeases>()
                        .LeaseDueAsync(options.BatchSize, options.Lease, stoppingToken);
                }

                full = leased.Count >= options.BatchSize;
                await Parallel.ForEachAsync(
                    leased,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Parallelism), CancellationToken = stoppingToken },
                    async (row, token) =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        try
                        {
                            await scope.ServiceProvider.GetRequiredService<AsyncRequestProcessor>().ProcessAsync(row.RequestId, row.Token, token);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            // The row keeps its lease and comes back after it.
                            using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
                            {
                                AttemptCrashed(logger, exception, row.RequestId);
                            }
                        }
                    });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                PassFailed(logger, exception);
            }

            if (!full)
            {
                try
                {
                    await signal.WaitAsync(options.PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    [LoggerMessage(EventId = 40, Level = LogLevel.Error, Message = "Async request {RequestId}: the attempt failed unexpectedly; it is retried after its lease")]
    private static partial void AttemptCrashed(ILogger logger, Exception exception, Guid requestId);

    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "The async request pump could not lease due requests; trying again")]
    private static partial void PassFailed(ILogger logger, Exception exception);
}
