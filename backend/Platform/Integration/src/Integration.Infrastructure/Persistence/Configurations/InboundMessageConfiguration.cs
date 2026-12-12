using Integration.Domain.InboundMessages;
using Integration.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Audit.Client.Configuration;

namespace Integration.Infrastructure.Persistence.Configurations;

/// <summary>
/// INT_INBOUND_MESSAGES (docs/plans/INTEGRATION-PLAN.md D14, §9, §10). Not audited: the Gateway and the worker change it for
/// every webhook; operators' replays are audited through <see cref="InboundMessageAction"/>.
/// </summary>
internal sealed class InboundMessageConfiguration : IEntityTypeConfiguration<InboundMessage>
{
    public const string Table = "INT_INBOUND_MESSAGES";

    public void Configure(EntityTypeBuilder<InboundMessage> builder)
    {
        builder.ToTable(Table);
        builder.HasKey(m => m.Id).HasName("PK_INT_INBOUND_MESSAGES");
        builder.Property(m => m.Id).HasColumnName("RECEIPT_ID").ValueGeneratedNever();
        builder.Property(m => m.PartnerId).HasColumnName("PARTNER_ID").HasMaxLength(Ids.MaxLength).IsRequired();
        builder.Property(m => m.EventType).HasColumnName("EVENT_TYPE").HasMaxLength(Ids.MaxLength).IsRequired();
        builder.Property(m => m.EventId).HasColumnName("EVENT_ID").HasMaxLength(200).IsRequired();
        builder.Property(m => m.Body).HasColumnName("BODY").HasColumnType("CLOB").IsRequired();
        builder.Property(m => m.State).HasColumnName("STATE").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(m => m.Attempts).HasColumnName("ATTEMPTS");
        builder.Property(m => m.LastErrorId).HasColumnName("LAST_ERROR_ID").HasMaxLength(50);
        builder.Property(m => m.TraceId).HasColumnName("TRACE_ID").HasMaxLength(32);
        builder.Property(m => m.ReceivedAtUtc).HasColumnName("RECEIVED_AT_UTC").AsUtc();
        builder.Property(m => m.ProcessedAtUtc).HasColumnName("PROCESSED_AT_UTC").AsUtc();
        builder.Property(m => m.UpdatedAtUtc).HasColumnName("UPDATED_AT_UTC").AsUtc();
        builder.Property(m => m.CapabilityId).HasColumnName("CAPABILITY_ID").HasMaxLength(Ids.MaxLength);
        builder.Property(m => m.LastDetail).HasColumnName("LAST_DETAIL").HasMaxLength(InboundMessage.DetailMaxLength);

        // A partner that resends an event gets the original receipt (§9 step 3).
        builder.HasIndex(m => new { m.PartnerId, m.EventId }).IsUnique().HasDatabaseName("UX_INT_INBOUND_PARTNER_EVENT");
        builder.HasIndex(m => new { m.State, m.ReceivedAtUtc }).HasDatabaseName("IX_INT_INBOUND_STATE_AT");
    }
}

/// <summary>INT_INBOUND_MESSAGE_ACTIONS: operators' replays. Audited.</summary>
internal sealed class InboundMessageActionConfiguration : IEntityTypeConfiguration<InboundMessageAction>
{
    public void Configure(EntityTypeBuilder<InboundMessageAction> builder)
    {
        builder.ToTable("INT_INBOUND_MESSAGE_ACTIONS");
        builder.IsAuditable(label: a => a.Action);
        builder.HasKey(a => a.Id).HasName("PK_INT_INBOUND_MESSAGE_ACTIONS");
        builder.Property(a => a.Id).HasColumnName("ACTION_ID").ValueGeneratedNever();
        builder.Property(a => a.ReceiptId).HasColumnName("RECEIPT_ID");
        builder.Property(a => a.Action).HasColumnName("ACTION").HasMaxLength(20).IsRequired();
        builder.Property(a => a.FromState).HasColumnName("FROM_STATE").HasMaxLength(20).IsRequired();
        builder.Property(a => a.AtUtc).HasColumnName("AT_UTC").AsUtc();
        builder.HasIndex(a => a.ReceiptId).HasDatabaseName("IX_INT_INBOUND_ACTIONS_RECEIPT");
    }
}
