using System.Runtime.CompilerServices;
using Audit.Contracts.Events;
using BB.Application.Security;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Platform.Audit.Client.Configuration;
using Platform.Audit.Client.Outbox;

namespace Platform.Audit.Client.Capture;

/// <summary>
/// EF Core interceptor that records the changes of audited entities (docs/plans/AUDIT-PLAN.md §5). When a context starts saving,
/// it asks <see cref="ChangeExtractor"/> what changed and adds one <see cref="AuditEntryRecorded"/> per aggregate to the
/// outbox through <see cref="AuditOutboxWriter"/>, inside the same SaveChanges and so the same transaction.
/// <list type="bullet">
/// <item>Actor: the signed-in user (<see cref="ICurrentUser"/>), with their display name copied; otherwise the service
/// itself as a system actor (Kafka consumers, start-up seeding, background jobs).</item>
/// <item>Correlation id: the trace id of the current activity (the HTTP request), shared by every change of the request.</item>
/// <item>A save that fails takes its audit entries back out of the context, so a retried save does not record them twice.</item>
/// </list>
/// Scoped (one per DI scope): register with <c>AddPlatformAudit</c> and add it to the DbContext before the outbox interceptor.
/// </summary>
public sealed class AuditSaveChangesInterceptor(
    ChangeExtractor extractor,
    AuditOutboxWriter writer,
    IOptions<AuditClientOptions> options,
    TimeProvider timeProvider,
    IServiceProvider services) : SaveChangesInterceptor
{
    public const int MaxActorNameLength = 300;

    // Audit rows added by the save in progress, per context (weak: a context that never finishes is not kept alive).
    private readonly ConditionalWeakTable<DbContext, List<OutboxMessage>> _pending = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Record(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Forget(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Discard(eventData.Context);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Discard(eventData.Context);
        return Task.CompletedTask;
    }

    public override void SaveChangesCanceled(DbContextEventData eventData) => Discard(eventData.Context);

    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        Discard(eventData.Context);
        return Task.CompletedTask;
    }

    private void Record(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        // A save that failed earlier and is tried again: its entries were taken out, they are made again from the tracker.
        Discard(context);

        var changes = extractor.Extract(context);
        if (changes.Count == 0)
        {
            return;
        }

        var service = options.Value.ServiceName;
        var actor = AuditContext.CurrentActor(services, service);
        var correlationId = AuditContext.CurrentCorrelationId();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var written = new List<OutboxMessage>(changes.Count);
        foreach (var change in changes)
        {
            var entry = new AuditEntryRecorded(Guid.NewGuid(), service, change.EntityType, change.EntityId, change.EntityLabel,
                change.Operation, change.Changes, actor, correlationId, now);
            written.Add(writer.Write(context, entry));
        }

        _pending.AddOrUpdate(context, written);
    }

    private void Forget(DbContext? context)
    {
        if (context is not null)
        {
            _pending.Remove(context);
        }
    }

    private void Discard(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var written))
        {
            return;
        }

        foreach (var message in written)
        {
            var entry = context.Entry(message);
            if (entry.State == EntityState.Added)
            {
                entry.State = EntityState.Detached;
            }
        }

        _pending.Remove(context);
    }
}
