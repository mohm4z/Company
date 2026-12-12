using BB.Security.ServiceTokens;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Integration.Infrastructure.Inbound.Queries;

/// <summary>
/// Gets the Gateway's service token for Sales (<c>sales</c> / <c>sales.internal</c>) right after start, so the first
/// partner query does not wait for Identity (phase I6 measured about 4 s for the very first one; docs/plans/INTEGRATION-PLAN.md
/// I7). It never holds up or fails the start: when Identity cannot answer yet it tries again a few times, then leaves it
/// to the first query (which gets a token the normal way). The provider renews the token before it expires.
/// </summary>
internal sealed partial class ServiceTokenWarmUp(IServiceTokenProvider tokens, ILogger<ServiceTokenWarmUp> logger) : BackgroundService
{
    /// <summary>Waits between attempts (then it gives up).</summary>
    internal IReadOnlyList<TimeSpan> Delays { get; init; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await tokens.GetTokenAsync(SalesCustomerDirectory.Audience, SalesCustomerDirectory.Scope, stoppingToken);
                Warmed(logger, SalesCustomerDirectory.Audience, attempt + 1);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (ServiceTokenException ex)
            {
                if (attempt >= Delays.Count)
                {
                    NotWarmed(logger, ex, SalesCustomerDirectory.Audience, attempt + 1);
                    return;
                }

                try
                {
                    await Task.Delay(Delays[attempt], stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Service token for {Audience} obtained at start (attempt {Attempt}); partner queries will not wait for it.")]
    private static partial void Warmed(ILogger logger, string audience, int attempt);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "No service token for {Audience} at start after {Attempts} attempts; the first partner query will ask Identity itself.")]
    private static partial void NotWarmed(ILogger logger, Exception exception, string audience, int attempts);
}
