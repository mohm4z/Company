using Integration.Domain.Bindings;
using Integration.Domain.Connections;
using Integration.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Audit.Client.Configuration;

namespace Integration.Infrastructure.Persistence.Configurations;

/// <summary>INT_BINDINGS (docs/plans/INTEGRATION-PLAN.md §10). Audited.</summary>
internal sealed class BindingConfiguration : IEntityTypeConfiguration<Binding>
{
    public void Configure(EntityTypeBuilder<Binding> builder)
    {
        builder.ToTable("INT_BINDINGS");
        builder.IsAuditable(label: b => b.Id);

        builder.HasKey(b => b.Id).HasName("PK_INT_BINDINGS");
        builder.Property(b => b.Id).HasColumnName("CAPABILITY_ID").HasMaxLength(Ids.MaxLength).ValueGeneratedNever();
        builder.Property(b => b.ConnectionId).HasColumnName("CONNECTION_ID").HasMaxLength(Ids.MaxLength).IsRequired();
        builder.Property(b => b.Enabled).HasColumnName("ENABLED").IsRequired();
        builder.Property(b => b.CreatedAtUtc).HasColumnName("CREATED_AT_UTC").AsUtc().IsNotAudited();
        builder.Property(b => b.ChangedAtUtc).HasColumnName("CHANGED_AT_UTC").AsUtc().IsNotAudited();
        builder.Property(b => b.ChangedBy).HasColumnName("CHANGED_BY").HasMaxLength(100).IsRequired().IsNotAudited();
        builder.Property(b => b.Version).HasColumnName("ROW_VERSION").IsConcurrencyToken().IsNotAudited();
        builder.Ignore(b => b.CapabilityId);
        builder.Ignore(b => b.DomainEvents);

        builder.HasOne<Connection>().WithMany().HasForeignKey(b => b.ConnectionId)
            .HasConstraintName("FK_INT_BINDINGS_CONNECTION").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(b => b.ConnectionId).HasDatabaseName("IX_INT_BINDINGS_CONNECTION");
    }
}
