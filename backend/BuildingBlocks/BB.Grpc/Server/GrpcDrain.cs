using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BB.Grpc.Server;

/// <summary>
/// Graceful shutdown of the gRPC port (docs/plans/INTEGRATION-PLAN.md §5.2): on SIGTERM keep serving for
/// <c>Grpc:Shutdown:DrainDelay</c> (callers re-resolve and move away), then let the host stop Kestrel, which sends
/// HTTP/2 GOAWAY and finishes running calls within the shutdown timeout. In Kubernetes the chart's <c>preStop</c> sleep
/// does the waiting, before SIGTERM.
/// </summary>
internal sealed partial class GrpcDrain(GrpcServerOptions options, ILogger<GrpcDrain> logger) : IHostedLifecycleService
{
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        if (options.Shutdown.DrainDelay <= TimeSpan.Zero)
        {
            return;
        }

        Draining(logger, (int)options.Shutdown.DrainDelay.TotalSeconds);
        try
        {
            await Task.Delay(options.Shutdown.DrainDelay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The shutdown timeout ended the wait: stop now.
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Draining the gRPC port for {Seconds} s before shutdown")]
    private static partial void Draining(ILogger logger, int seconds);
}
