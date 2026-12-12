using BB.Messaging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Authorization.Client.Cache;
using Platform.Authorization.Client.Enforcement;
using Platform.Authorization.Client.Manifest;

namespace Platform.Authorization.Client;

/// <summary>
/// Permission enforcement for a service or Web.Bff (docs/plans/AUTH-PLAN.md §7), on top of <c>AddPlatformAuthentication()</c>:
/// <list type="bullet">
/// <item>declare permissions (<see cref="PermissionsRegistry"/>); the manifest is published at startup;</item>
/// <item>keep every user's permissions in memory from the compacted snapshot topic (<see cref="PermissionCache"/>);</item>
/// <item>enforce them on endpoints with <c>.RequirePermission(...)</c>: fail closed (unknown user, missing permission,
/// cache still loading → 403);</item>
/// <item>readiness (<c>/health/ready</c>) only after the snapshot topic was read.</item>
/// </list>
/// Needs the "Kafka" section (<c>BootstrapServers</c>, <c>ClientId</c>).
/// </summary>
public static class DependencyInjection
{
    public const string ReadinessTag = "ready";

    public static IServiceCollection AddPlatformAuthorization(
        this IServiceCollection services, IConfiguration configuration, Action<PermissionsRegistry>? declarePermissions = null)
    {
        var registry = new PermissionsRegistry();
        declarePermissions?.Invoke(registry);
        services.AddSingleton(registry);

        services.AddKafkaMessaging(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PermissionCache>();
        services.Configure<PermissionCacheOptions>(configuration.GetSection(PermissionCacheOptions.SectionName));
        services.AddSingleton<IPermissionChecker, PermissionChecker>();
        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddHostedService<SnapshotConsumer>();
        services.AddHostedService<PermissionCacheMetrics>();
        if (registry.Permissions.Count > 0)
        {
            services.AddHostedService<ManifestPublisher>();
        }

        services.AddHealthChecks().AddCheck<PermissionCacheHealthCheck>("permissions", tags: [ReadinessTag]);
        return services;
    }

    /// <summary>
    /// <c>GET /health/ready</c>: 200 once the service can enforce permissions, 503 before. Public, not in the API docs.
    /// </summary>
    public static IEndpointConventionBuilder MapPlatformReadiness(this IEndpointRouteBuilder app, string pattern = "/health/ready") =>
        app.MapHealthChecks(pattern, new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadinessTag) })
            .AllowAnonymous()
            .WithMetadata(new ExcludeFromDescriptionAttribute());
}
