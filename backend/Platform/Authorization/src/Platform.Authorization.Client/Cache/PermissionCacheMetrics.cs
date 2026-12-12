using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;

namespace Platform.Authorization.Client.Cache;

/// <summary>
/// The permission cache for Prometheus (round-3 A-08, docs/reference/METRICS.md), on the <c>Company.Authorization.Client</c> meter:
/// <list type="bullet">
/// <item><c>company.permission_cache.age</c>: seconds since the snapshot consumer was last confirmed caught up (nothing
/// until the first time); readiness fails above <see cref="PermissionCacheOptions.StaleAfter"/>;</item>
/// <item><c>company.permission_cache.ready</c>: 1 once the cache has loaded, else 0;</item>
/// <item><c>company.permission_cache.entries</c>: users in the cache.</item>
/// </list>
/// A hosted service only so that the container creates it at start.
/// </summary>
internal sealed class PermissionCacheMetrics : IHostedService
{
    public const string MeterName = "Company.Authorization.Client";

    public PermissionCacheMetrics(IMeterFactory meters, PermissionCache cache, TimeProvider timeProvider)
    {
        var meter = meters.Create(MeterName);
        meter.CreateObservableGauge(
            "company.permission_cache.age",
            () => cache.LastCaughtUpUtc is { } caughtUp
                ? [new Measurement<double>(Math.Max(0, (timeProvider.GetUtcNow() - caughtUp).TotalSeconds))]
                : Array.Empty<Measurement<double>>(),
            unit: "s",
            description: "Seconds since the permission snapshots were last confirmed up to date.");
        meter.CreateObservableGauge("company.permission_cache.ready", () => cache.IsReady ? 1 : 0, description: "1 once the permission cache has loaded.");
        meter.CreateObservableGauge("company.permission_cache.entries", () => cache.Count, unit: "{user}", description: "Users in the permission cache.");
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
