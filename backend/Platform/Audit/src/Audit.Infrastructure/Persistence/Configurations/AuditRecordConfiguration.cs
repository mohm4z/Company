using System.Text.Json;
using Audit.Domain.AuditRecords;
using Audit.Domain.AuditRecords.Enums;
using Audit.Domain.AuditRecords.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Audit.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="AuditRecord"/> to AUDIT_RECORDS (docs/plans/AUDIT-PLAN.md §7). The entity and the actor are flattened into
/// columns; the changes and details are JSON text in CLOB columns checked with <c>IS JSON</c> (shown, never searched).
/// SEQ is a growing number given by the database: the tie-breaker of the paging order when two records have the same time.
/// </summary>
internal sealed class AuditRecordConfiguration : IEntityTypeConfiguration<AuditRecord>
{
    public const string PositionProperty = "Position";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<AuditRecord> builder)
    {
        builder.ToTable("AUDIT_RECORDS", table =>
        {
            table.HasCheckConstraint("CK_AUDIT_RECORDS_CHANGES_JSON", "\"CHANGES\" IS JSON");
            table.HasCheckConstraint("CK_AUDIT_RECORDS_DETAILS_JSON", "\"DETAILS\" IS JSON");
        });

        builder.HasKey(r => r.Id).HasName("PK_AUDIT_RECORDS");
        builder.Property(r => r.Id).HasColumnName("ID").HasConversion(id => id.Value, value => new AuditRecordId(value)).ValueGeneratedNever();
        builder.Property<long>(PositionProperty).HasColumnName("SEQ").ValueGeneratedOnAdd();

        builder.Property(r => r.Category).HasColumnName("CATEGORY").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(r => r.Service).HasColumnName("SERVICE").HasMaxLength(AuditRecord.ServiceMaxLength).IsRequired();
        builder.Property(r => r.Action).HasColumnName("ACTION").HasMaxLength(AuditRecord.ActionMaxLength).IsRequired();
        builder.Property(r => r.CorrelationId).HasColumnName("CORRELATION_ID").HasMaxLength(AuditRecord.CorrelationIdMaxLength);
        builder.Property(r => r.OccurredAtUtc).HasColumnName("OCCURRED_AT_UTC").HasConversion(v => v, v => Utc.As(v));
        builder.Property(r => r.ReceivedAtUtc).HasColumnName("RECEIVED_AT_UTC").HasConversion(v => v, v => Utc.As(v));

        builder.ComplexProperty(r => r.Entity, entity =>
        {
            entity.Property(e => e.Type).HasColumnName("ENTITY_TYPE").HasMaxLength(EntityReference.TypeMaxLength).IsRequired();
            entity.Property(e => e.Id).HasColumnName("ENTITY_ID").HasMaxLength(EntityReference.IdMaxLength);
            entity.Property(e => e.Label).HasColumnName("ENTITY_LABEL").HasMaxLength(EntityReference.LabelMaxLength);
        });

        builder.ComplexProperty(r => r.Actor, actor =>
        {
            actor.Property(a => a.Type).HasColumnName("ACTOR_TYPE").HasConversion<string>().HasMaxLength(20).IsRequired();
            actor.Property(a => a.UserId).HasColumnName("ACTOR_ID");
            actor.Property(a => a.Name).HasColumnName("ACTOR_NAME").HasMaxLength(Actor.NameMaxLength);
        });

        builder.Property(r => r.Changes).HasColumnName("CHANGES").HasColumnType("CLOB").IsRequired()
            .HasConversion(
                v => JsonSerializer.Serialize(v, Json),
                v => JsonSerializer.Deserialize<List<PropertyChange>>(v, Json) ?? new List<PropertyChange>(),
                new ValueComparer<IReadOnlyList<PropertyChange>>(
                    (a, b) => a!.SequenceEqual(b!),
                    v => v.Aggregate(0, (hash, c) => HashCode.Combine(hash, c.GetHashCode())),
                    v => v.ToList()));

        builder.Property(r => r.Details).HasColumnName("DETAILS").HasColumnType("CLOB").IsRequired()
            .HasConversion(
                v => JsonSerializer.Serialize(v, Json),
                v => JsonSerializer.Deserialize<Dictionary<string, string?>>(v, Json) ?? new Dictionary<string, string?>(),
                new ValueComparer<IReadOnlyDictionary<string, string?>>(
                    (a, b) => a!.Count == b!.Count && !a.Except(b).Any(),
                    v => v.Aggregate(0, (hash, d) => HashCode.Combine(hash, d.Key, d.Value)),
                    v => v.ToDictionary(d => d.Key, d => d.Value)));

        // §7: every search is by time plus one filter. The first index also serves the default list and keyset paging.
        // Each filter index ends with (OCCURRED_AT_UTC, SEQ), the full paging order, so Oracle reads one page straight
        // from the index and stops, instead of sorting every match (measured in phase D: a user with 100k records).
        builder.HasIndex(nameof(AuditRecord.OccurredAtUtc), PositionProperty).HasDatabaseName("IX_AUDIT_RECORDS_OCCURRED")
            .IsDescending(true, true).IsUnique();
        builder.HasIndex(nameof(AuditRecord.Category), nameof(AuditRecord.Action), nameof(AuditRecord.OccurredAtUtc), PositionProperty)
            .HasDatabaseName("IX_AUDIT_RECORDS_ACTION");
        builder.HasIndex(r => r.CorrelationId).HasDatabaseName("IX_AUDIT_RECORDS_CORRELATION");
        // EF Core cannot declare an index on complex-property columns, so IX_AUDIT_RECORDS_ACTOR (ACTOR_ID, OCCURRED_AT_UTC,
        // SEQ) and IX_AUDIT_RECORDS_ENTITY (SERVICE, ENTITY_TYPE, ENTITY_ID, OCCURRED_AT_UTC, SEQ) are created by the
        // migrations themselves (InitialAudit, then AuditIndexesEndWithSeq). Model diffs do not see them, so they are
        // never dropped by one.
        builder.Ignore(r => r.DomainEvents);
    }
}

internal static class Utc
{
    public static DateTime As(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
