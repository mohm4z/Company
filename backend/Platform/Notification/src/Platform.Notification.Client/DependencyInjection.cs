using BB.Application.Realtime;
using BB.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Notification.Client.Manifest;
using Platform.Notification.Client.Outbox;
using Platform.Notification.Client.Topics;

namespace Platform.Notification.Client;

/// <summary>
/// Realtime changes for a business service (docs/plans/CACHING-REALTIME-PLAN.md §6 "Client package"):
/// <code>
/// services.AddPlatformRealtime(configuration, serviceName: "inventory", topics => topics
///     .Topic("inventory.warehouses", InventoryPermissions.WarehousesView, InventoryPermissions.WarehousesManage));
///
/// // in a command handler, before the unit of work saves:
/// realtime.Changed("inventory.warehouses", "Warehouse", id.ToString(), RealtimeKind.Updated);
/// </code>
/// <list type="bullet">
/// <item><see cref="IRealtimeNotifier"/> (scoped) writes the change to the service's outbox: the service must have the
/// transactional outbox (<c>AddKafkaOutbox&lt;TDbContext&gt;()</c>, BB.Messaging).</item>
/// <item>The topic manifest is published to Notification at startup.</item>
/// </list>
/// Needs the "Kafka" section. One service name per host.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddPlatformRealtime(
        this IServiceCollection services, IConfiguration configuration, string serviceName, Action<RealtimeTopicsRegistry> declareTopics)
    {
        services.AddPlatformRealtimeNotifier(configuration, serviceName, declareTopics);
        services.AddHostedService<RealtimeTopicManifestPublisher>();
        return services;
    }

    /// <summary>
    /// <see cref="IRealtimeNotifier"/> only, without publishing the topic manifest: for a second host of the same
    /// service (<c>Sales.Worker</c>, docs/plans/BACKGROUND-JOBS-PLAN.md D13). Its use cases write realtime changes through the
    /// outbox like the API's, but only the API publishes the manifest (keyed by service name: a second publisher would
    /// overwrite it). Declare the same topics as the API.
    /// </summary>
    public static IServiceCollection AddPlatformRealtimeNotifier(
        this IServiceCollection services, IConfiguration configuration, string serviceName, Action<RealtimeTopicsRegistry> declareTopics)
    {
        ArgumentNullException.ThrowIfNull(declareTopics);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RealtimeTopicsRegistry)))
        {
            throw new InvalidOperationException("AddPlatformRealtime is called once per host.");
        }

        var registry = new RealtimeTopicsRegistry(serviceName);
        declareTopics(registry);
        if (registry.Topics.Count == 0)
        {
            throw new InvalidOperationException($"{serviceName} declares no realtime topic.");
        }

        services.AddSingleton(registry);
        services.AddKafkaMessaging(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IRealtimeNotifier, RealtimeOutboxNotifier>();
        return services;
    }
}
