using System.Text.Json;
using Audit.Application.IntegrationEventHandlers;
using Audit.Contracts;
using Audit.Contracts.Events;
using Audit.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Inbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Audit.Infrastructure.Messaging.Consumers;

/// <summary>
/// Reads the data changes recorded by every service (<c>audit.entries.v1</c>) and stores each one through
/// <see cref="AuditEntryReceivedHandler"/>. De-duplication, transaction and retries come from the base class.
/// </summary>
internal sealed class AuditEntriesConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<AuditEntriesConsumer> logger)
    : KafkaInboxConsumer<AuditDbContext>(scopeFactory, options, timeProvider, logger)
{
    protected override string Topic => Topics.Entries;

    protected override Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (eventType != nameof(AuditEntryRecorded))
        {
            return Task.FromResult(InboxHandling.UnknownEventType);
        }

        var entry = JsonSerializer.Deserialize<AuditEntryRecorded>(payload, MessageHeaders.JsonOptions)
            ?? throw new JsonException($"Empty {nameof(AuditEntryRecorded)} payload.");
        return Task.FromResult<InboxHandling>(services.GetRequiredService<AuditEntryReceivedHandler>().Handle(entry));
    }
}
