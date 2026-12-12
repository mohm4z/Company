using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Workflow.Application.Observability;
using Workflow.Application.Ports;

namespace Workflow.Infrastructure.Workers;

/// <summary>
/// Reads the backlog every half minute and hands it to the measures of the service. Every pod does it, whoever
/// starts the rounds: it moves no case, it only looks. A read that fails leaves the last sample in place, and the
/// age of that sample is a measure of its own.
/// </summary>
internal sealed class BacklogSampler(IServiceScopeFactory scopes, WorkflowMetrics metrics, TimeProvider time, ILogger<BacklogSampler> logger) : BackgroundService
{
    public const int EverySeconds = 30;

    /// <summary>Reads the backlog once and records it.</summary>
    public async Task SampleAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowStore>();
        metrics.Record(await store.BacklogAsync(time.GetUtcNow().UtcDateTime, cancellationToken));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(EverySeconds), time);
        try
        {
            do
            {
                try
                {
                    await SampleAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning(exception, "The backlog of the workflow service could not be read; the measures keep the last sample");
                }
            }
            while (await ticks.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The pod is stopping.
        }
    }
}
