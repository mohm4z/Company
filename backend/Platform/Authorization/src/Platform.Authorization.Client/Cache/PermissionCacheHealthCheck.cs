using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Platform.Authorization.Client.Cache;

/// <summary>
/// Readiness: unhealthy until the permission cache has read the whole snapshot topic (docs/plans/AUTH-PLAN.md §7), and again
/// whenever the consumer has not been confirmed caught up for <see cref="PermissionCacheOptions.StaleAfter"/>: a pod
/// whose consumer stopped or lost the broker could be granting permissions that were revoked (round-2 A-06).
/// </summary>
internal sealed class PermissionCacheHealthCheck(PermissionCache cache, IOptions<PermissionCacheOptions> options, TimeProvider timeProvider) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!cache.IsReady)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Permission snapshots are still loading."));
        }

        var staleAfter = options.Value.StaleAfter;
        if (staleAfter > TimeSpan.Zero)
        {
            var caughtUp = cache.LastCaughtUpUtc;
            var age = caughtUp is null ? (TimeSpan?)null : timeProvider.GetUtcNow() - caughtUp.Value;
            if (age is null || age > staleAfter)
            {
                return Task.FromResult(HealthCheckResult.Unhealthy(
                    $"Permission snapshots may be stale: the consumer was last confirmed caught up {(age is null ? "never" : $"{age.Value.TotalSeconds:0} s ago")} (limit {staleAfter.TotalSeconds:0} s)."));
            }
        }

        return Task.FromResult(HealthCheckResult.Healthy($"{cache.Count} users' permissions loaded."));
    }
}
