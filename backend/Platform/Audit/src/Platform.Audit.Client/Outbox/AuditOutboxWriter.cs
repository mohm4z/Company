using System.Text.Json;
using Audit.Contracts;
using Audit.Contracts.Events;
using BB.Messaging;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Platform.Audit.Client.Outbox;

/// <summary>
/// Puts an <see cref="AuditEntryRecorded"/> into the service's outbox (OUTBOX_MESSAGES, the table behind
/// <c>IOutbox</c>) through the very context that is saving, so the change and its audit entry commit or roll back
/// together (docs/plans/AUDIT-PLAN.md, decision A4). The service's outbox publisher sends it to <see cref="Topics.Entries"/>.
/// </summary>
/// <remarks>
/// It writes the row itself instead of resolving <c>IOutbox</c>: <c>IOutbox</c> is bound to the DbContext instance
/// of the DI scope, which may not be the context being saved (a context from a factory, or a second one), and an entry
/// added to another context would never be saved with the change.
/// </remarks>
public sealed class AuditOutboxWriter
{
    public OutboxMessage Write(DbContext context, AuditEntryRecorded entry)
    {
        if (context.Model.FindEntityType(typeof(OutboxMessage)) is null)
        {
            throw new InvalidOperationException(
                $"Audit: {context.GetType().Name} has audited entities but no outbox. Apply OutboxMessageConfiguration in its "
                + "model and register AddKafkaOutbox<TDbContext>() (BB.Messaging).");
        }

        var payload = JsonSerializer.Serialize(entry, MessageHeaders.JsonOptions);
        var key = AuditEntryRecorded.MessageKey(entry.Service, entry.EntityType, entry.EntityId);
        // The current trace goes with it, so the Audit service's consumer logs under the same trace id as the change.
        var message = OutboxMessage.Create(
            Topics.Entries, key, nameof(AuditEntryRecorded), payload, entry.OccurredAtUtc, MessageHeaders.CurrentTraceParent());
        context.Set<OutboxMessage>().Add(message);
        return message;
    }
}
