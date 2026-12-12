using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BB.Redis;

/// <summary>Registers the platform's Redis connections (docs/plans/CACHING-REALTIME-PLAN.md §4 "BB.Redis").</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Binds and validates the <c>Redis</c> section (<see cref="RedisOptions"/>; the service stops at startup outside
    /// Development when a value is missing), registers <see cref="IRedisConnections"/> (one multiplexer per role, created
    /// at startup in the background), <see cref="RedisKeyspace"/>, the connection log and the <c>redis</c> health check
    /// (not part of readiness). Idempotent: BB.Caching, Notification, Web.Bff and Identity may all call it.
    /// </summary>
    public static IServiceCollection AddPlatformRedis(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IRedisConnections)))
        {
            return services;
        }

        services.AddOptions<RedisOptions>()
            .Bind(configuration.GetSection(RedisOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IPostConfigureOptions<RedisOptions>, RedisOptionsDevelopmentDefaults>();
        services.AddSingleton<IValidateOptions<RedisOptions>, RedisOptionsValidator>();

        services.TryAddSingleton(provider => new RedisKeyspace(provider.GetRequiredService<IOptions<RedisOptions>>().Value.Environment!));
        services.AddSingleton<IRedisConnections, RedisConnections>();
        services.AddHostedService<RedisConnectionStarter>();

        // Deliberately not tagged "ready" (D10): Redis is never part of /health/ready.
        services.AddHealthChecks().AddCheck<RedisHealthCheck>(RedisHealthCheck.Name, tags: [RedisHealthCheck.Tag]);
        return services;
    }
}
