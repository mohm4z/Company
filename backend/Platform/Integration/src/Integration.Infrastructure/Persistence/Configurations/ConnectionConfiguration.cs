using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;
using Integration.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Audit.Client.Configuration;

namespace Integration.Infrastructure.Persistence.Configurations;

/// <summary>INT_CONNECTIONS and INT_CONNECTION_POLICIES (docs/plans/INTEGRATION-PLAN.md §10). Audited, with the policies as children.</summary>
internal sealed class ConnectionConfiguration : IEntityTypeConfiguration<Connection>
{
    public void Configure(EntityTypeBuilder<Connection> builder)
    {
        builder.ToTable("INT_CONNECTIONS", t => t.HasCheckConstraint("CK_INT_CONNECTIONS_SETTINGS_JSON", "\"SETTINGS_JSON\" IS JSON"));
        builder.IsAuditable(label: c => c.Name);

        builder.HasKey(c => c.Id).HasName("PK_INT_CONNECTIONS");
        builder.Property(c => c.Id).HasColumnName("CONNECTION_ID").HasMaxLength(Ids.MaxLength).ValueGeneratedNever();
        builder.Property(c => c.ConnectorId).HasColumnName("CONNECTOR_ID").HasMaxLength(Ids.MaxLength).IsRequired();
        builder.Property(c => c.Name).HasColumnName("NAME").HasMaxLength(ConnectionErrors.NameMaxLength).IsRequired();
        builder.Property(c => c.Enabled).HasColumnName("ENABLED").IsRequired();
        builder.Property(c => c.SettingsJson).HasColumnName("SETTINGS_JSON").HasColumnType("CLOB").IsRequired();
        builder.Property(c => c.LogLevel).HasColumnName("LOG_LEVEL").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(c => c.CreatedAtUtc).HasColumnName("CREATED_AT_UTC").AsUtc().IsNotAudited();
        builder.Property(c => c.ChangedAtUtc).HasColumnName("CHANGED_AT_UTC").AsUtc().IsNotAudited();
        builder.Property(c => c.ChangedBy).HasColumnName("CHANGED_BY").HasMaxLength(100).IsRequired().IsNotAudited();
        // Optimistic concurrency (If-Match): the UPDATE only matches while the row has the version that was read.
        builder.Property(c => c.Version).HasColumnName("ROW_VERSION").IsConcurrencyToken().IsNotAudited();

        builder.HasMany(c => c.Policies).WithOne().HasForeignKey(p => p.ConnectionId)
            .HasConstraintName("FK_INT_CONN_POLICIES_CONN").OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(c => c.Policies).HasField("_policies").UsePropertyAccessMode(PropertyAccessMode.Field).HasAuditName("Policies");
        builder.Ignore(c => c.DomainEvents);
    }
}

internal sealed class ConnectionPolicyConfiguration : IEntityTypeConfiguration<ConnectionPolicy>
{
    public void Configure(EntityTypeBuilder<ConnectionPolicy> builder)
    {
        builder.ToTable("INT_CONNECTION_POLICIES");
        builder.HasKey(p => new { p.ConnectionId, p.OperationId }).HasName("PK_INT_CONNECTION_POLICIES");
        builder.Property(p => p.ConnectionId).HasColumnName("CONNECTION_ID").HasMaxLength(Ids.MaxLength);
        builder.Property(p => p.OperationId).HasColumnName("OPERATION_ID").HasMaxLength(Ids.MaxLength);
        builder.Property(p => p.TimeoutMs).HasColumnName("TIMEOUT_MS");
        builder.Property(p => p.MaxAttempts).HasColumnName("MAX_ATTEMPTS");
        builder.Property(p => p.RetryInitialDelayMs).HasColumnName("RETRY_INITIAL_DELAY_MS");
        builder.Property(p => p.RetryMaxDelayMs).HasColumnName("RETRY_MAX_DELAY_MS");
        builder.Property(p => p.BreakerFailureRatioPercent).HasColumnName("BREAKER_FAILURE_PERCENT");
        builder.Property(p => p.BreakerMinimumThroughput).HasColumnName("BREAKER_MIN_THROUGHPUT");
        builder.Property(p => p.BreakerBreakSeconds).HasColumnName("BREAKER_BREAK_SECONDS");
        builder.Property(p => p.ConcurrencyLimit).HasColumnName("CONCURRENCY_LIMIT");
        builder.Property(p => p.RateLimitPerSecond).HasColumnName("RATE_LIMIT_PER_SECOND");
        builder.Property(p => p.Ordered).HasColumnName("ORDERED");
        builder.Ignore(p => p.Values);
    }
}
