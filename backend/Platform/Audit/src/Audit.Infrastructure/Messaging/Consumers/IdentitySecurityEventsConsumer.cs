using System.Text.Json;
using Audit.Application.IntegrationEventHandlers.Identity;
using Audit.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Inbox;
using Identity.Contracts.SecurityEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using IdentityTopics = Identity.Contracts.Topics;

namespace Audit.Infrastructure.Messaging.Consumers;

/// <summary>
/// Reads Identity's security events (<c>identity.security-events.v1</c>) and stores each one as an audit record through
/// <see cref="SecurityEventsHandler"/>. De-duplication, transaction and retries come from the base class.
/// </summary>
internal sealed class IdentitySecurityEventsConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<IdentitySecurityEventsConsumer> logger)
    : KafkaInboxConsumer<AuditDbContext>(scopeFactory, options, timeProvider, logger)
{
    protected override string Topic => IdentityTopics.SecurityEvents;

    protected override async Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        var handler = services.GetRequiredService<SecurityEventsHandler>();
        switch (eventType)
        {
            case nameof(SignInSucceeded):
                await handler.HandleAsync(Read<SignInSucceeded>(payload), cancellationToken);
                return true;
            case nameof(SignInFailed):
                await handler.HandleAsync(Read<SignInFailed>(payload), cancellationToken);
                return true;
            case nameof(UserLockedOut):
                await handler.HandleAsync(Read<UserLockedOut>(payload), cancellationToken);
                return true;
            case nameof(PasswordChanged):
                await handler.HandleAsync(Read<PasswordChanged>(payload), cancellationToken);
                return true;
            case nameof(SessionRevoked):
                await handler.HandleAsync(Read<SessionRevoked>(payload), cancellationToken);
                return true;
            default:
                return false;
        }
    }

    private static T Read<T>(string payload) =>
        JsonSerializer.Deserialize<T>(payload, MessageHeaders.JsonOptions) ?? throw new JsonException($"Empty {typeof(T).Name} payload.");
}
