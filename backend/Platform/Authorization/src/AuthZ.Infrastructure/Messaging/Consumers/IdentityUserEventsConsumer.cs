using System.Text.Json;
using AuthZ.Application.IntegrationEventHandlers.Identity;
using AuthZ.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Inbox;
using Identity.Contracts.IntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using IdentityTopics = Identity.Contracts.Topics;

namespace AuthZ.Infrastructure.Messaging.Consumers;

/// <summary>
/// Reads the Identity service's user events (<c>identity.users.v1</c>, consumer group from <c>Kafka:ConsumerGroupId</c>)
/// and hands each one to <see cref="UserEventsHandler"/>. De-duplication, transaction and retries come from the base class.
/// </summary>
internal sealed class IdentityUserEventsConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<IdentityUserEventsConsumer> logger)
    : KafkaInboxConsumer<AuthZDbContext>(scopeFactory, options, timeProvider, logger)
{
    protected override string Topic => IdentityTopics.Users;

    protected override async Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        var handler = services.GetRequiredService<UserEventsHandler>();
        switch (eventType)
        {
            case nameof(UserRegistered):
                await handler.HandleAsync(Read<UserRegistered>(payload), cancellationToken);
                return true;
            case nameof(UserUpdated):
                await handler.HandleAsync(Read<UserUpdated>(payload), cancellationToken);
                return true;
            case nameof(UserDeactivated):
                await handler.HandleAsync(Read<UserDeactivated>(payload), cancellationToken);
                return true;
            case nameof(UserReactivated):
                await handler.HandleAsync(Read<UserReactivated>(payload), cancellationToken);
                return true;
            default:
                return false;
        }
    }

    private static T Read<T>(string payload) =>
        JsonSerializer.Deserialize<T>(payload, MessageHeaders.JsonOptions) ?? throw new JsonException($"Empty {typeof(T).Name} payload.");
}
