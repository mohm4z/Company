using Audit.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Audit.Client.Capture;
using Platform.Audit.Client.Configuration;
using Platform.Audit.Client.Outbox;

namespace Platform.Audit.Client.Recording;

/// <summary>
/// Records an audit entry that is not an EF change of an <see cref="AuditableAttribute"/> entity: an operator action such
/// as running, pausing or cancelling a background job (docs/plans/BACKGROUND-JOBS-PLAN.md §11). The entry goes into the
/// service's outbox through <paramref name="context"/> like the interceptor's entries, so it is committed by the caller's
/// next <c>SaveChanges</c>, together with whatever else that save holds. Actor and correlation id follow the same rules as
/// <see cref="AuditSaveChangesInterceptor"/>: the signed-in user of the request (or the service as a system actor) and the
/// current trace id.
/// <para>
/// The Audit service stores data changes (<see cref="AuditOperations"/>), so an action is described as one: the entity it
/// acted on, <c>Created</c> / <c>Updated</c>, and its facts as property values (<c>Action</c>, <c>Outcome</c>, ...).
/// </para>
/// Scoped (one per DI scope, it reads the request's user); registered by <c>AddPlatformAudit</c>.
/// </summary>
public sealed class AuditRecorder(
    AuditOutboxWriter writer,
    IOptions<AuditClientOptions> options,
    TimeProvider timeProvider,
    IServiceProvider services)
{
    /// <summary>Longest recorded value; longer values are cut, as for data changes.</summary>
    public const int MaxValueLength = ChangeExtractor.MaxValueLength;

    /// <summary>Adds the entry to <paramref name="context"/>'s outbox; the caller saves.</summary>
    /// <param name="context">The service's DbContext (with the outbox).</param>
    /// <param name="entityType">What was acted on, e.g. <c>JobRun</c>.</param>
    /// <param name="entityId">Its id, e.g. the run id.</param>
    /// <param name="entityLabel">A readable name, e.g. the job definition id.</param>
    /// <param name="operation">One of <see cref="AuditOperations"/>.</param>
    /// <param name="changes">The facts: property → new value (old value for a state that changed).</param>
    /// <param name="entryId">
    /// The entry's id; null: a new one. Give a stable one when the entry may be recorded later than its action (by a
    /// reconciler): Audit stores a record under its entry id, so the entry stays one even if it is ever sent twice.
    /// </param>
    /// <param name="actor">Who acted; null: <see cref="CurrentActor"/>. Give it when the entry is recorded outside the request.</param>
    /// <param name="correlationId">The request's trace id; null: the current one.</param>
    public AuditEntryRecorded Record(
        DbContext context,
        string entityType,
        string entityId,
        string? entityLabel,
        string operation,
        IReadOnlyList<AuditPropertyChange> changes,
        Guid? entryId = null,
        AuditActor? actor = null,
        string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        ArgumentNullException.ThrowIfNull(changes);
        if (operation is not (AuditOperations.Created or AuditOperations.Updated or AuditOperations.Deleted))
        {
            throw new ArgumentException($"'{operation}' is not an audit operation (Created, Updated, Deleted).", nameof(operation));
        }

        var service = options.Value.ServiceName;
        var entry = new AuditEntryRecorded(
            entryId ?? Guid.NewGuid(),
            service,
            entityType,
            entityId,
            ChangeExtractor.Cut(entityLabel, ChangeExtractor.MaxLabelLength),
            operation,
            [.. changes.Select(c => new AuditPropertyChange(c.Property, ChangeExtractor.Cut(c.OldValue, MaxValueLength), ChangeExtractor.Cut(c.NewValue, MaxValueLength)))],
            actor ?? AuditContext.CurrentActor(services, service),
            correlationId ?? AuditContext.CurrentCorrelationId(),
            timeProvider.GetUtcNow().UtcDateTime);
        writer.Write(context, entry);
        return entry;
    }

    /// <summary>The signed-in user of the request (display name copied), or the service as a system actor.</summary>
    public AuditActor CurrentActor() => AuditContext.CurrentActor(services, options.Value.ServiceName);
}
