using System.Text.Json;
using System.Text.RegularExpressions;
using BB.Application.Caching;
using BB.Redis;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZiggyCreatures.Caching.Fusion;
using ZiggyCreatures.Caching.Fusion.Backplane.StackExchangeRedis;
using ZiggyCreatures.Caching.Fusion.Serialization.SystemTextJson;

namespace BB.Caching;

/// <summary>Registers the service's cache (docs/plans/CACHING-REALTIME-PLAN.md §5 "BB.Caching").</summary>
public static partial class DependencyInjection
{
    /// <summary>
    /// Registers <see cref="HybridCache"/> (implemented by FusionCache) and <see cref="ICacheInvalidator"/>:
    /// <list type="bullet">
    /// <item>L1: this pod's memory; L2: <c>IDistributedCache</c> on <c>Redis:Cache</c>; System.Text.Json serializer;</item>
    /// <item>backplane on <c>Redis:Coordination</c>, channel <c>{env}:fusion:{service}</c>: an invalidation on one pod
    /// evicts the memory copies on every other pod of the service;</item>
    /// <item>keys and tag entries prefixed <c>{env}:cache:{service}:</c> (build keys with <see cref="CacheKey"/>);</item>
    /// <item>defaults from the <c>Caching</c> section (<see cref="CachingOptions"/>), validated at startup.</item>
    /// </list>
    /// Also calls <c>AddPlatformRedis</c> (idempotent). Redis is never required: when it is down, reads go to the source
    /// and fail-safe serves the last value if the source fails too.
    /// </summary>
    /// <param name="serviceName">Lower case service name, e.g. <c>inventory</c>: part of every key and of the channel.</param>
    public static IServiceCollection AddPlatformCaching(this IServiceCollection services, IConfiguration configuration, string serviceName)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        if (!ServiceNamePattern().IsMatch(serviceName))
        {
            throw new ArgumentException($"Service name '{serviceName}' must be lower case letters, digits and hyphens, starting with a letter.", nameof(serviceName));
        }

        var existing = services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(PlatformCacheRegistration));
        if (existing is not null)
        {
            var registeredFor = ((PlatformCacheRegistration)existing.ImplementationInstance!).ServiceName;
            return registeredFor == serviceName
                ? services
                : throw new InvalidOperationException($"AddPlatformCaching was already called for '{registeredFor}'; one service has one cache.");
        }

        services.AddSingleton(new PlatformCacheRegistration(serviceName));
        services.AddPlatformRedis(configuration);

        services.AddOptions<CachingOptions>()
            .Bind(configuration.GetSection(CachingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<CachingOptions>, CachingOptionsValidator>();

        services.AddFusionCache()
            .WithOptions((provider, options) => Configure(
                options,
                provider.GetRequiredService<IOptions<CachingOptions>>().Value,
                provider.GetRequiredService<RedisKeyspace>(),
                serviceName))
            // IncludeFields: a cached value tuple keeps its items (fields); FusionCache warns at startup without it.
            .WithSerializer(new FusionCacheSystemTextJsonSerializer(new JsonSerializerOptions(JsonSerializerDefaults.General) { IncludeFields = true }))
            .WithDistributedCache(provider =>
            {
                var connections = provider.GetRequiredService<IRedisConnections>();
                // The shared multiplexer of BB.Redis (abortConnect=false, connection log); no InstanceName: the full
                // prefix comes from FusionCache's CacheKeyPrefix, so tag entries carry it too.
                return new RedisCache(Options.Create(new RedisCacheOptions
                {
                    ConnectionMultiplexerFactory = () => Task.FromResult(connections.Cache),
                }));
            })
            .WithBackplane(provider =>
            {
                var connections = provider.GetRequiredService<IRedisConnections>();
                return new RedisBackplane(
                    Options.Create(new RedisBackplaneOptions { ConnectionMultiplexerFactory = () => Task.FromResult(connections.Coordination) }),
                    provider.GetService<ILogger<RedisBackplane>>());
            })
            .AsHybridCache();

        services.AddSingleton<ICacheInvalidator, HybridCacheInvalidator>();
        // Creates the cache when the host starts, so the backplane subscription exists before the first request.
        services.AddHostedService<PlatformCacheStarter>();
        return services;
    }

    internal static void Configure(FusionCacheOptions options, CachingOptions caching, RedisKeyspace keyspace, string serviceName)
    {
        // {env}:cache:{service}: on every key, in memory and in Redis, including FusionCache's tag entries.
        options.CacheKeyPrefix = keyspace.CachePrefix(serviceName);
        // FusionCache marks Redis keys with its wire-format version; as a suffix, so every key still starts with {env}:.
        options.DistributedCacheKeyModifierMode = CacheKeyModifierMode.Suffix;
        options.BackplaneChannelPrefix = keyspace.FusionBackplaneChannel(serviceName);

        options.EnableAutoRecovery = caching.AutoRecovery;
        options.DistributedCacheCircuitBreakerDuration = caching.CircuitBreakerDuration;
        options.BackplaneCircuitBreakerDuration = caching.CircuitBreakerDuration;

        // Rule 7: factory errors and fail-safe activations are warnings (at most once per key per throttle window).
        // Redis errors are not logged per operation: BB.Redis logs the outage once per transition.
        options.FactoryErrorsLogLevel = LogLevel.Warning;
        options.FactorySyntheticTimeoutsLogLevel = LogLevel.Warning;
        options.FailSafeActivationLogLevel = LogLevel.Warning;
        options.DistributedCacheErrorsLogLevel = LogLevel.Debug;
        options.DistributedCacheSyntheticTimeoutsLogLevel = LogLevel.Debug;
        options.BackplaneErrorsLogLevel = LogLevel.Debug;
        options.BackplaneSyntheticTimeoutsLogLevel = LogLevel.Debug;

        // Tag entries (RemoveByTag) live as long in memory as in Redis. After an outage, auto-recovery writes a queued
        // entry back to Redis only if Redis holds nothing newer by timestamp AND by logical expiration. FusionCache's
        // default (1 h in memory, 1 day in Redis) makes the older Redis copy win, so an invalidation made while Redis
        // was down would be lost and stale entries served until they expire in Redis (RedisRecoversTests).
        var tags = options.TagsDefaultEntryOptions;
        var tagLifetime = tags.DistributedCacheDuration ?? tags.Duration;
        if (tagLifetime < caching.DistributedDuration)
        {
            tagLifetime = caching.DistributedDuration;
        }

        tags.Duration = tagLifetime;
        tags.DistributedCacheDuration = tagLifetime;
        if (tags.FailSafeMaxDuration < tagLifetime)
        {
            tags.FailSafeMaxDuration = tagLifetime;
        }

        options.DefaultEntryOptions = new FusionCacheEntryOptions
        {
            Duration = caching.MemoryDuration,
            DistributedCacheDuration = caching.DistributedDuration,
            JitterMaxDuration = caching.JitterMaxDuration,
            IsFailSafeEnabled = caching.FailSafeEnabled,
            FailSafeMaxDuration = caching.FailSafeMaxDuration,
            DistributedCacheFailSafeMaxDuration = caching.FailSafeMaxDuration,
            FailSafeThrottleDuration = caching.FailSafeThrottleDuration,
            FactorySoftTimeout = caching.FactorySoftTimeout,
            FactoryHardTimeout = caching.FactoryHardTimeout,
            DistributedCacheSoftTimeout = caching.DistributedCacheTimeout,
            DistributedCacheHardTimeout = caching.DistributedCacheTimeout,
        };
    }

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex ServiceNamePattern();
}

/// <summary>Marks the registration and remembers the service name (one cache per service).</summary>
internal sealed record PlatformCacheRegistration(string ServiceName);

internal sealed class CachingOptionsValidator : IValidateOptions<CachingOptions>
{
    public ValidateOptionsResult Validate(string? name, CachingOptions options)
    {
        var failures = options.Validate().ToList();
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
