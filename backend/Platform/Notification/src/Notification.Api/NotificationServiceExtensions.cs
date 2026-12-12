using BB.Messaging;
using BB.Redis;
using BB.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Notification.Api.Backplane;
using Notification.Api.Hubs;
using Notification.Api.Messaging;
using Notification.Api.Messaging.Consumers;
using Notification.Api.Topics;
using Notification.Contracts.Hub;
using Platform.Authorization.Client;
using SignalRRedisOptions = Microsoft.AspNetCore.SignalR.StackExchangeRedis.RedisOptions;

namespace Notification.Api;

/// <summary>
/// The Notification service's composition (docs/plans/CACHING-REALTIME-PLAN.md §6), shared by <c>Program.cs</c> and the
/// integration tests (which start several hosts on one Redis).
/// </summary>
public static class NotificationServiceExtensions
{
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ClientTimeoutInterval = TimeSpan.FromSeconds(30);

    public static IServiceCollection AddNotificationService(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<NotificationOptions>().Bind(configuration.GetSection(NotificationOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);

        // Access tokens from Identity (BB.Security); under /hubs/ also from the access_token query parameter.
        services.AddPlatformAuthentication(configuration);
        services.AddSingleton<IPostConfigureOptions<JwtBearerOptions>, HubAccessTokenFromQuery>();
        // The permission cache (Kafka snapshot topic) for subscription checks; Notification declares no permissions in v1.
        services.AddPlatformAuthorization(configuration);
        services.AddPlatformRedis(configuration);

        services.AddSingleton<RealtimeTopicCatalog>();
        services.AddSingleton<TopicSubscriptionPolicy>();
        services.AddSingleton<LocalConnectionRegistry>();
        services.AddSingleton<BackplaneResync>();
        services.AddSingleton<RealtimeDispatcher>();
        services.AddSingleton<IUserIdProvider, SubjectUserIdProvider>();
        services.AddHostedService<RealtimeTopicManifestsConsumer>();
        services.AddHostedService<RealtimeChangesConsumer>();
        // Its group commits offsets: report its lag (round-3 A-08). The topic-manifest consumer commits none.
        services.AddKafkaConsumerLag(provider => provider.GetRequiredService<IOptions<NotificationOptions>>().Value.ConsumerGroupId);

        services.AddSignalR(hub =>
            {
                hub.KeepAliveInterval = KeepAliveInterval;
                hub.ClientTimeoutInterval = ClientTimeoutInterval;
            })
            .AddStackExchangeRedis();
        services.AddSingleton<IConfigureOptions<SignalRRedisOptions>, SignalRBackplaneOptionsSetup>();

        // Readiness = permission cache warm (added by AddPlatformAuthorization) + topic manifests caught up. Not Redis (D10).
        services.AddHealthChecks()
            .AddCheck<RealtimeTopicCatalogHealthCheck>(RealtimeTopicCatalogHealthCheck.Name, tags: [Platform.Authorization.Client.DependencyInjection.ReadinessTag]);
        return services;
    }

    public static WebApplication MapNotificationEndpoints(this WebApplication app)
    {
        app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "notification" })).AllowAnonymous();
        app.MapPlatformReadiness();
        app.MapHub<NotificationHub>(NotificationHubContract.Path, connection =>
        {
            // No sticky sessions (D8): WebSockets only, so a connection never needs a second request to the same pod.
            connection.Transports = HttpTransportType.WebSockets;
            // The connection ends when the access token expires; the client reconnects with a fresh one (permissions re-checked).
            connection.CloseOnAuthenticationExpiration = true;
        });
        return app;
    }
}
