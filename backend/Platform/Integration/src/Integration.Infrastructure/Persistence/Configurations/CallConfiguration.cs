using Integration.Domain.Calls;
using Integration.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Integration.Infrastructure.Persistence.Configurations;

/// <summary>INT_CALLS (docs/plans/INTEGRATION-PLAN.md D19, §10): one row per call; not audited (it is itself a log).</summary>
internal sealed class CallConfiguration : IEntityTypeConfiguration<Call>
{
    public void Configure(EntityTypeBuilder<Call> builder)
    {
        builder.ToTable("INT_CALLS");
        builder.HasKey(c => c.Id).HasName("PK_INT_CALLS");
        builder.Property(c => c.Id).HasColumnName("CALL_ID").ValueGeneratedNever();
        builder.Property(c => c.Direction).HasColumnName("DIRECTION").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(c => c.Operation).HasColumnName("OPERATION").HasMaxLength(Ids.MaxLength).IsRequired();
        builder.Property(c => c.ConnectionId).HasColumnName("CONNECTION_ID").HasMaxLength(Ids.MaxLength);
        builder.Property(c => c.Caller).HasColumnName("CALLER").HasMaxLength(100);
        builder.Property(c => c.Outcome).HasColumnName("OUTCOME").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(c => c.VendorStatus).HasColumnName("VENDOR_STATUS");
        builder.Property(c => c.DurationMs).HasColumnName("DURATION_MS");
        builder.Property(c => c.Attempt).HasColumnName("ATTEMPT");
        builder.Property(c => c.RequestId).HasColumnName("REQUEST_ID").HasMaxLength(100);
        builder.Property(c => c.CorrelationId).HasColumnName("CORRELATION_ID").HasMaxLength(100);
        builder.Property(c => c.ErrorId).HasColumnName("ERROR_ID").HasMaxLength(50);
        builder.Property(c => c.TraceId).HasColumnName("TRACE_ID").HasMaxLength(32);
        builder.Property(c => c.Detail).HasColumnName("DETAIL").HasMaxLength(1000);
        builder.Property(c => c.RequestPayload).HasColumnName("REQUEST_PAYLOAD").HasColumnType("CLOB");
        builder.Property(c => c.ResponsePayload).HasColumnName("RESPONSE_PAYLOAD").HasColumnType("CLOB");
        builder.Property(c => c.AtUtc).HasColumnName("AT_UTC").AsUtc();

        builder.HasIndex(c => new { c.ConnectionId, c.AtUtc }).HasDatabaseName("IX_INT_CALLS_CONNECTION_AT");
        builder.HasIndex(c => new { c.Outcome, c.AtUtc }).HasDatabaseName("IX_INT_CALLS_OUTCOME_AT");
        builder.HasIndex(c => c.CorrelationId).HasDatabaseName("IX_INT_CALLS_CORRELATION");
        builder.HasIndex(c => c.AtUtc).HasDatabaseName("IX_INT_CALLS_AT");
    }
}
