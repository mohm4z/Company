using Integration.Domain.AsyncRequests;
using Integration.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Audit.Client.Configuration;

namespace Integration.Infrastructure.Persistence.Configurations;

/// <summary>
/// INT_ASYNC_REQUESTS (docs/plans/INTEGRATION-PLAN.md §8, §10). Not audited: the worker changes it on every attempt (the calls
/// log has those); operators' replays and cancels are audited through <see cref="AsyncRequestAction"/>.
/// </summary>
internal sealed class AsyncRequestConfiguration : IEntityTypeConfiguration<AsyncRequest>
{
    public const string Table = "INT_ASYNC_REQUESTS";

    public void Configure(EntityTypeBuilder<AsyncRequest> builder)
    {
        builder.ToTable(Table, t =>
        {
            t.HasCheckConstraint("CK_INT_ASYNC_REQUESTS_PAYLOAD_JSON", "\"PAYLOAD_JSON\" IS JSON");
            t.HasCheckConstraint("CK_INT_ASYNC_REQUESTS_RESULT_JSON", "\"RESULT_JSON\" IS JSON");
        });
        builder.HasKey(r => r.Id).HasName("PK_INT_ASYNC_REQUESTS");
        builder.Property(r => r.Id).HasColumnName("REQUEST_ID").ValueGeneratedNever();
        builder.Property(r => r.Sequence).HasColumnName("SEQ").ValueGeneratedOnAdd().UseIdentityColumn();
        builder.Property(r => r.OperationId).HasColumnName("OPERATION_ID").HasMaxLength(Ids.MaxLength).IsRequired();
        builder.Property(r => r.Caller).HasColumnName("CALLER").HasMaxLength(100).IsRequired();
        builder.Property(r => r.CorrelationId).HasColumnName("CORRELATION_ID").HasMaxLength(100);
        builder.Property(r => r.OrderingKey).HasColumnName("ORDERING_KEY").HasMaxLength(200);
        builder.Property(r => r.Ordered).HasColumnName("ORDERED");
        builder.Property(r => r.PayloadJson).HasColumnName("PAYLOAD_JSON").HasColumnType("CLOB").IsRequired();
        builder.Property(r => r.TraceParent).HasColumnName("TRACE_PARENT").HasMaxLength(64);
        builder.Property(r => r.State).HasColumnName("STATE").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(r => r.Attempts).HasColumnName("ATTEMPTS");
        builder.Property(r => r.RoundStartAttempts).HasColumnName("ROUND_START_ATTEMPTS");
        builder.Property(r => r.NextAttemptAtUtc).HasColumnName("NEXT_ATTEMPT_AT_UTC").AsUtc();
        builder.Property(r => r.LeaseUntilUtc).HasColumnName("LEASE_UNTIL_UTC").AsUtc();
        // A pod saves an attempt's outcome only while it still holds the lease it took (a takeover or a cancel changed it).
        builder.Property(r => r.LeaseToken).HasColumnName("LEASE_TOKEN").IsConcurrencyToken();
        builder.Property(r => r.ConnectionId).HasColumnName("CONNECTION_ID").HasMaxLength(Ids.MaxLength);
        builder.Property(r => r.LastOutcome).HasColumnName("LAST_OUTCOME").HasMaxLength(20);
        builder.Property(r => r.LastDetail).HasColumnName("LAST_DETAIL").HasMaxLength(AsyncRequest.DetailMaxLength);
        builder.Property(r => r.LastErrorId).HasColumnName("LAST_ERROR_ID").HasMaxLength(50);
        builder.Property(r => r.LastCallId).HasColumnName("LAST_CALL_ID");
        builder.Property(r => r.RejectionCode).HasColumnName("REJECTION_CODE").HasMaxLength(100);
        builder.Property(r => r.ResultJson).HasColumnName("RESULT_JSON").HasColumnType("CLOB");
        builder.Property(r => r.CreatedAtUtc).HasColumnName("CREATED_AT_UTC").AsUtc();
        builder.Property(r => r.UpdatedAtUtc).HasColumnName("UPDATED_AT_UTC").AsUtc();
        builder.Property(r => r.CompletedAtUtc).HasColumnName("COMPLETED_AT_UTC").AsUtc();
        builder.Ignore(r => r.RoundAttempts);
        builder.Ignore(r => r.IsFinal);

        // The retry pump: due rows by state and time; ordering per key; the dashboard's filters.
        builder.HasIndex(r => new { r.State, r.NextAttemptAtUtc }).HasDatabaseName("IX_INT_ASYNC_STATE_NEXT");
        builder.HasIndex(r => new { r.OrderingKey, r.CreatedAtUtc }).HasDatabaseName("IX_INT_ASYNC_ORDERING");
        builder.HasIndex(r => new { r.Caller, r.CorrelationId }).HasDatabaseName("IX_INT_ASYNC_CALLER_CORR");
        builder.HasIndex(r => r.Sequence).IsUnique().HasDatabaseName("UX_INT_ASYNC_SEQ");
    }
}

/// <summary>INT_ASYNC_REQUEST_ACTIONS: operators' replays and cancels. Audited.</summary>
internal sealed class AsyncRequestActionConfiguration : IEntityTypeConfiguration<AsyncRequestAction>
{
    public void Configure(EntityTypeBuilder<AsyncRequestAction> builder)
    {
        builder.ToTable("INT_ASYNC_REQUEST_ACTIONS");
        builder.IsAuditable(label: a => a.Action);
        builder.HasKey(a => a.Id).HasName("PK_INT_ASYNC_REQUEST_ACTIONS");
        builder.Property(a => a.Id).HasColumnName("ACTION_ID").ValueGeneratedNever();
        builder.Property(a => a.RequestId).HasColumnName("REQUEST_ID");
        builder.Property(a => a.Action).HasColumnName("ACTION").HasMaxLength(20).IsRequired();
        builder.Property(a => a.FromState).HasColumnName("FROM_STATE").HasMaxLength(20).IsRequired();
        builder.Property(a => a.AtUtc).HasColumnName("AT_UTC").AsUtc();
        builder.HasIndex(a => a.RequestId).HasDatabaseName("IX_INT_ASYNC_ACTIONS_REQUEST");
    }
}
