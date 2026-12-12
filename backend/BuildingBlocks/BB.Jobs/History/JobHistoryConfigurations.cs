using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BB.Jobs.History;

/// <summary>
/// Maps <see cref="JobRun"/> to JOB_RUNS in the DbContext's default schema (D11: the service's own EF migrations create
/// it). A worker's service applies it with the other two through <see cref="JobHistoryModelBuilderExtensions.ApplyJobHistory"/>.
/// </summary>
public sealed class JobRunConfiguration : IEntityTypeConfiguration<JobRun>
{
    public const string TableName = "JOB_RUNS";
    public const int InputJsonMaxLength = 4000;
    public const int ErrorMessageMaxLength = 1000;
    public const int ErrorCodeMaxLength = 20;
    public const int RequestedByMaxLength = 200;
    public const int ServerNameMaxLength = 200;
    public const int ProgressStepMaxLength = 100;

    public void Configure(EntityTypeBuilder<JobRun> builder)
    {
        builder.ToTable(TableName);
        builder.HasKey(r => r.RunId).HasName("PK_JOB_RUNS");
        builder.Property(r => r.RunId).HasColumnName("RUN_ID").HasMaxLength(64).IsUnicode(false).ValueGeneratedNever();
        builder.Property(r => r.DefinitionId).HasColumnName("DEFINITION_ID").HasMaxLength(Definitions.JobDefinition.MaxIdLength).IsUnicode(false).IsRequired();
        builder.Property(r => r.Trigger).HasColumnName("TRIGGER").HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(r => r.State).HasColumnName("STATE").HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(r => r.OperationId).HasColumnName("OPERATION_ID");
        // NCLOB: up to 4,000 characters of any script (an NVARCHAR2 holds 2,000).
        builder.Property(r => r.InputJson).HasColumnName("INPUT_JSON").HasColumnType("NCLOB");
        builder.Property(r => r.RequestedBy).HasColumnName("REQUESTED_BY").HasMaxLength(RequestedByMaxLength);
        builder.Property(r => r.CreatedAtUtc).HasColumnName("CREATED_AT_UTC").HasConversion(v => v, v => Utc(v));
        builder.Property(r => r.ScheduledForUtc).HasColumnName("SCHEDULED_FOR_UTC").HasConversion(v => v, v => Utc(v));
        builder.Property(r => r.StartedAtUtc).HasColumnName("STARTED_AT_UTC").HasConversion(v => v, v => Utc(v));
        builder.Property(r => r.FinishedAtUtc).HasColumnName("FINISHED_AT_UTC").HasConversion(v => v, v => Utc(v));
        builder.Property(r => r.Attempt).HasColumnName("ATTEMPT");
        builder.Property(r => r.ServerName).HasColumnName("SERVER_NAME").HasMaxLength(ServerNameMaxLength);
        builder.Property(r => r.ProgressStep).HasColumnName("PROGRESS_STEP").HasMaxLength(ProgressStepMaxLength);
        builder.Property(r => r.ProgressDone).HasColumnName("PROGRESS_DONE");
        builder.Property(r => r.ProgressTotal).HasColumnName("PROGRESS_TOTAL");
        builder.Property(r => r.ProgressAtUtc).HasColumnName("PROGRESS_AT_UTC").HasConversion(v => v, v => Utc(v));
        builder.Property(r => r.ErrorId).HasColumnName("ERROR_ID").HasMaxLength(20).IsUnicode(false);
        builder.Property(r => r.ErrorMessage).HasColumnName("ERROR_MESSAGE").HasMaxLength(ErrorMessageMaxLength);
        // <CAT>-<SVC>-<NNNN> (docs/plans/ERROR-HANDLING-PLAN.md §7): added in E5, null on older rows.
        builder.Property(r => r.ErrorCode).HasColumnName("ERROR_CODE").HasMaxLength(ErrorCodeMaxLength).IsUnicode(false);
        // A W3C trace id: 32 hex characters.
        builder.Property(r => r.TraceId).HasColumnName("TRACE_ID").HasMaxLength(32).IsUnicode(false);
        builder.Property(r => r.UpdatedAtUtc).HasColumnName("UPDATED_AT_UTC").HasConversion(v => v, v => Utc(v));

        // The management API lists runs by definition or by state, newest first (§8).
        builder.HasIndex(r => new { r.DefinitionId, r.CreatedAtUtc }).HasDatabaseName("IX_JOB_RUNS_DEFINITION");
        builder.HasIndex(r => new { r.State, r.CreatedAtUtc }).HasDatabaseName("IX_JOB_RUNS_STATE");
        // An interrupted submission looks its run up by the operation id it chose before dispatch (§8).
        builder.HasIndex(r => r.OperationId).HasDatabaseName("IX_JOB_RUNS_OPERATION");
    }

    internal static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    internal static DateTime? Utc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : value;
}

/// <summary>Maps <see cref="JobRunEvent"/> to JOB_RUN_EVENTS. No foreign key: the purge deletes events and runs together.</summary>
public sealed class JobRunEventConfiguration : IEntityTypeConfiguration<JobRunEvent>
{
    public const string TableName = "JOB_RUN_EVENTS";
    public const int ReasonMaxLength = 1000;

    public void Configure(EntityTypeBuilder<JobRunEvent> builder)
    {
        builder.ToTable(TableName);
        builder.HasKey(e => e.Id).HasName("PK_JOB_RUN_EVENTS");
        builder.Property(e => e.Id).HasColumnName("ID").ValueGeneratedOnAdd();
        builder.Property(e => e.RunId).HasColumnName("RUN_ID").HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(e => e.AtUtc).HasColumnName("AT_UTC").HasConversion(v => v, v => JobRunConfiguration.Utc(v));
        builder.Property(e => e.State).HasColumnName("STATE").HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.Attempt).HasColumnName("ATTEMPT");
        builder.Property(e => e.Reason).HasColumnName("REASON").HasMaxLength(ReasonMaxLength);
        builder.Property(e => e.ErrorId).HasColumnName("ERROR_ID").HasMaxLength(20).IsUnicode(false);
        builder.HasIndex(e => new { e.RunId, e.Id }).HasDatabaseName("IX_JOB_RUN_EVENTS_RUN");
    }
}

/// <summary>Maps <see cref="JobSchedule"/> to JOB_SCHEDULES.</summary>
public sealed class JobScheduleConfiguration : IEntityTypeConfiguration<JobSchedule>
{
    public const string TableName = "JOB_SCHEDULES";
    public const int ChangedByMaxLength = 200;

    public void Configure(EntityTypeBuilder<JobSchedule> builder)
    {
        builder.ToTable(TableName);
        builder.HasKey(s => s.DefinitionId).HasName("PK_JOB_SCHEDULES");
        builder.Property(s => s.DefinitionId).HasColumnName("DEFINITION_ID").HasMaxLength(Definitions.JobDefinition.MaxIdLength).IsUnicode(false).ValueGeneratedNever();
        builder.Property(s => s.Paused).HasColumnName("PAUSED");
        builder.Property(s => s.ChangedBy).HasColumnName("CHANGED_BY").HasMaxLength(ChangedByMaxLength);
        builder.Property(s => s.ChangedAtUtc).HasColumnName("CHANGED_AT_UTC").HasConversion(v => v, v => JobRunConfiguration.Utc(v));
    }
}

public static class JobHistoryModelBuilderExtensions
{
    /// <summary>
    /// Applies JOB_RUNS, JOB_RUN_EVENTS, JOB_SCHEDULES and JOB_SUBMISSIONS to the service's DbContext (in <c>OnModelCreating</c>), so its
    /// next EF migration creates them. The worker's overlap locks also need JOB_LOCK rows:
    /// <c>modelBuilder.ApplyConfiguration(new JobLockConfiguration(PlatformJobs.LockNames(...)))</c>.
    /// </summary>
    public static ModelBuilder ApplyJobHistory(this ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new JobRunConfiguration());
        modelBuilder.ApplyConfiguration(new JobRunEventConfiguration());
        modelBuilder.ApplyConfiguration(new JobScheduleConfiguration());
        modelBuilder.ApplyConfiguration(new Management.JobSubmissionConfiguration());
        return modelBuilder;
    }
}
