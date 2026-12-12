using Integration.Domain.AsyncRequests.Enums;
using Integration.Domain.InboundMessages.Enums;
using Integration.Infrastructure.Invocation;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Integration.Infrastructure.Async;

/// <summary>
/// Integration.Worker (docs/plans/INTEGRATION-PLAN.md §15, phase I9): every <see cref="Interval"/> it counts the async requests
/// that are not finished well (<c>Pending</c>, <c>WaitingRetry</c>, <c>Paused</c>, <c>Failed</c>) per operation and the
/// inbound messages in <c>Failed</c>, for <c>integration_async_pending{operation,state}</c> and
/// <c>integration_inbound_failed_current</c>. Every worker pod reports the same numbers: read them with <c>max by</c>.
/// Two indexed counts (state leads both indexes); a failed count keeps the last numbers and is retried next time.
/// </summary>
internal sealed partial class IntegrationBacklogMonitor(
    IServiceScopeFactory scopes, IntegrationMetrics metrics, ILogger<IntegrationBacklogMonitor> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private static readonly AsyncRequestState[] Open =
        [AsyncRequestState.Pending, AsyncRequestState.WaitingRetry, AsyncRequestState.Paused, AsyncRequestState.Failed];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await CountAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                CountFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task CountAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();

        var requests = await db.AsyncRequests.AsNoTracking()
            .Where(r => Open.Contains(r.State))
            .GroupBy(r => new { r.OperationId, r.State })
            .Select(g => new { g.Key.OperationId, g.Key.State, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var inboundFailed = await db.InboundMessages.AsNoTracking().CountAsync(m => m.State == InboundMessageState.Failed, cancellationToken);

        metrics.SetBacklog(
            requests.ToDictionary(r => (r.OperationId, r.State.ToString()), r => (long)r.Count),
            Open.Select(s => s.ToString()).ToArray(),
            inboundFailed);
    }

    [LoggerMessage(EventId = 70, Level = LogLevel.Warning, Message = "Counting the async and inbound backlog for the metrics failed; the gauges keep their last values")]
    private static partial void CountFailed(ILogger logger, Exception exception);
}
