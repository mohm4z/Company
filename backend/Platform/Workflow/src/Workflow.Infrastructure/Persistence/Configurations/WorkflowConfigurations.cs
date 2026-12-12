using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Platform.Audit.Client.Configuration;
using Workflow.Domain;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Definitions;
using Workflow.Domain.Directory;

namespace Workflow.Infrastructure.Persistence.Configurations;

/// <summary>The platform's storage conventions, applied to every column of a table at once.</summary>
internal static class Columns
{
    public const int Code = TextLimits.Code;
    public const int Key = TextLimits.Key;
    public const int Slot = 450;
    public const int Text = TextLimits.Text;

    /// <summary>The column type of a text that has no length of its own.</summary>
    public const string LongText = "NCLOB";

    private static readonly ValueConverter<DateTime, DateTime> Utc = new(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    /// <summary>UPPER_SNAKE column names, UTC dates and enums as text, for every property not named explicitly.</summary>
    public static void Conventions<TEntity>(EntityTypeBuilder<TEntity> builder, params (string Property, string Column)[] names)
        where TEntity : class
    {
        foreach (var property in builder.Metadata.GetProperties())
        {
            var column = names.FirstOrDefault(name => name.Property == property.Name).Column ?? Snake(property.Name);
            property.SetColumnName(column);
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (type == typeof(DateTime))
            {
                property.SetValueConverter(Utc);
            }
            else if (type.IsEnum)
            {
                property.SetProviderClrType(typeof(string));
                property.SetMaxLength(30);
            }
            else if (type == typeof(string) && property.GetMaxLength() is null)
            {
                // A text with no length is a document, a map of values or a payload: a plain column would refuse it
                // beyond 2000 characters.
                property.SetColumnType(LongText);
            }
        }
    }

    public static string Snake(string name)
    {
        var text = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                text.Append('_');
            }

            text.Append(char.ToUpperInvariant(name[i]));
        }

        return text.ToString();
    }
}

internal sealed class DefinitionConfiguration : IEntityTypeConfiguration<Definition>
{
    public void Configure(EntityTypeBuilder<Definition> builder)
    {
        builder.ToTable("DEFINITIONS");
        builder.HasKey(d => d.Id).HasName("PK_DEFINITIONS");
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Key).HasMaxLength(Columns.Key).IsRequired().IsNotAudited();
        builder.Property(d => d.Scope).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(d => d.Owner).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(d => d.LiveSlot).HasMaxLength(Columns.Slot);
        builder.Property(d => d.NameEn).HasMaxLength(Columns.Key).IsRequired();
        builder.Property(d => d.NameAr).HasMaxLength(Columns.Key).IsRequired();
        // Audited: who imported, published and retired a version. The key is the label of the entry; the document
        // and its hash are not copied into it (a version's document never changes after its import).
        builder.IsAuditable(label: d => d.Key);
        builder.Property(d => d.Document).IsRequired().IsNotAudited();
        builder.Property(d => d.DocumentHash).HasMaxLength(DefinitionHash.Length).IsRequired().IsNotAudited();
        builder.Property(d => d.RowVersion).IsConcurrencyToken();
        builder.HasIndex(d => new { d.Key, d.Version, d.Scope }).IsUnique().HasDatabaseName("UX_DEFINITIONS_KEY_VERSION");
        builder.HasIndex(d => d.LiveSlot).IsUnique().HasDatabaseName("UX_DEFINITIONS_LIVE_SLOT");
        Columns.Conventions(builder, (nameof(Definition.Key), "DEF_KEY"));
    }
}

internal sealed class SettingConfiguration : IEntityTypeConfiguration<Setting>
{
    public void Configure(EntityTypeBuilder<Setting> builder)
    {
        builder.ToTable("SETTINGS");
        builder.HasKey(s => new { s.Owner, s.Key, s.Scope }).HasName("PK_SETTINGS");
        builder.Property(s => s.Owner).HasMaxLength(Columns.Code);
        builder.Property(s => s.Key).HasMaxLength(Columns.Key);
        builder.Property(s => s.Scope).HasMaxLength(Columns.Code);
        builder.Property(s => s.Value).HasMaxLength(Columns.Text).IsRequired();
        builder.Property(s => s.RowVersion).IsConcurrencyToken();
        builder.IsAuditable(label: s => s.Key);
        Columns.Conventions(builder, (nameof(Setting.Key), "SETTING_KEY"), (nameof(Setting.Value), "SETTING_VALUE"));
    }
}

internal sealed class MigrationPlanConfiguration : IEntityTypeConfiguration<MigrationPlan>
{
    public void Configure(EntityTypeBuilder<MigrationPlan> builder)
    {
        builder.ToTable("MIGRATION_PLANS");
        builder.HasKey(p => p.Id).HasName("PK_MIGRATION_PLANS");
        builder.Property(p => p.DefinitionKey).HasMaxLength(Columns.Key).IsRequired().IsNotAudited();
        builder.Property(p => p.Scope).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(p => p.StepMap).IsRequired();
        builder.Property(p => p.RowVersion).IsConcurrencyToken();
        builder.HasIndex(p => p.Status).HasDatabaseName("IX_MIGRATION_PLANS_STATUS");
        builder.IsAuditable(label: p => p.DefinitionKey);
        Columns.Conventions(builder, (nameof(MigrationPlan.DefinitionKey), "DEF_KEY"), (nameof(MigrationPlan.Checked), "CHECKED_TREES"));
    }
}

internal sealed class MigrationRefusalConfiguration : IEntityTypeConfiguration<MigrationRefusal>
{
    public void Configure(EntityTypeBuilder<MigrationRefusal> builder)
    {
        builder.ToTable("MIGRATION_REFUSALS");
        builder.HasKey(r => new { r.PlanId, r.RootCaseId }).HasName("PK_MIGRATION_REFUSALS");
        builder.Property(r => r.Reason).HasMaxLength(MigrationRefusal.ReasonLength).IsRequired();
        Columns.Conventions(builder);
    }
}

internal sealed class CalendarRecordConfiguration : IEntityTypeConfiguration<CalendarRecord>
{
    public void Configure(EntityTypeBuilder<CalendarRecord> builder)
    {
        builder.ToTable("CALENDARS");
        builder.HasKey(c => new { c.Owner, c.Code }).HasName("PK_CALENDARS");
        builder.Property(c => c.Owner).HasMaxLength(Columns.Code);
        builder.Property(c => c.Code).HasMaxLength(Columns.Code);
        builder.Property(c => c.TimeZone).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(c => c.Week).IsRequired();
        builder.Property(c => c.Days).IsRequired();
        builder.Property(c => c.RowVersion).IsConcurrencyToken();
        builder.IsAuditable(label: c => c.Code);
        Columns.Conventions(builder, (nameof(CalendarRecord.Week), "WORK_WEEK"), (nameof(CalendarRecord.Days), "WORK_DAYS"));
    }
}

internal sealed class WorkflowCaseConfiguration : IEntityTypeConfiguration<WorkflowCase>
{
    public void Configure(EntityTypeBuilder<WorkflowCase> builder)
    {
        builder.ToTable("CASES");
        builder.HasKey(c => c.Id).HasName("PK_CASES");
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.DefinitionKey).HasMaxLength(Columns.Key).IsRequired();
        builder.Property(c => c.Owner).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(c => c.BusinessKey).HasMaxLength(128);
        builder.Property(c => c.OpenSlot).HasMaxLength(Columns.Slot);
        builder.Property(c => c.Scope).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(c => c.Step).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(c => c.PreviousStep).HasMaxLength(Columns.Code);
        builder.Property(c => c.Outcome).HasMaxLength(Columns.Code);
        builder.Property(c => c.StartedByClient).HasMaxLength(Columns.Code);
        builder.Property(c => c.Data).IsRequired();
        builder.Property(c => c.StepActors).IsRequired();
        builder.Property(c => c.BranchCode).HasMaxLength(Columns.Code);
        builder.Property(c => c.ParentStep).HasMaxLength(Columns.Code);
        builder.Property(c => c.Arrivals).IsRequired();
        builder.Property(c => c.Participants).IsRequired();
        builder.Property(c => c.TreeKey).HasMaxLength(Columns.Slot);
        builder.HasIndex(c => c.RootCaseId).HasDatabaseName("IX_CASES_ROOT");
        builder.Property(c => c.Version).IsConcurrencyToken();
        builder.HasOne<Definition>().WithMany().HasForeignKey(c => c.DefinitionId).HasConstraintName("FK_CASES_DEFINITION").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => c.OpenSlot).IsUnique().HasDatabaseName("UX_CASES_OPEN_SLOT");
        builder.HasIndex(c => new { c.Status, c.DefinitionKey, c.Step }).HasDatabaseName("IX_CASES_STATUS_STEP");
        builder.HasIndex(c => new { c.StartedBy, c.Status }).HasDatabaseName("IX_CASES_STARTED_BY");

        // The retention round asks for the trees that closed longest ago.
        builder.HasIndex(c => c.ClosedAt).HasDatabaseName("IX_CASES_CLOSED");
        Columns.Conventions(builder,
            (nameof(WorkflowCase.DefinitionKey), "DEF_KEY"),
            (nameof(WorkflowCase.DefinitionVersion), "DEF_VERSION"),
            (nameof(WorkflowCase.Version), "ROW_VERSION"));
    }
}

internal sealed class WorkTaskConfiguration : IEntityTypeConfiguration<WorkTask>
{
    public void Configure(EntityTypeBuilder<WorkTask> builder)
    {
        builder.ToTable("TASKS");
        builder.HasKey(t => t.Id).HasName("PK_TASKS");
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.DefinitionKey).HasMaxLength(Columns.Key).IsRequired();
        builder.Property(t => t.Step).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(t => t.TitleEn).HasMaxLength(Columns.Text).IsRequired();
        builder.Property(t => t.TitleAr).HasMaxLength(Columns.Text).IsRequired();
        builder.Property(t => t.QueueCode).HasMaxLength(Columns.Code);
        builder.Property(t => t.Outcome).HasMaxLength(Columns.Code);
        builder.Property(t => t.Version).IsConcurrencyToken();
        builder.HasOne<WorkflowCase>().WithMany().HasForeignKey(t => t.CaseId).HasConstraintName("FK_TASKS_CASE").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(t => t.CaseId).HasDatabaseName("IX_TASKS_CASE");
        builder.HasIndex(t => new { t.Assignee, t.Status }).HasDatabaseName("IX_TASKS_ASSIGNEE");
        builder.HasIndex(t => new { t.Status, t.Priority, t.CreatedAt }).HasDatabaseName("IX_TASKS_STATUS");
        builder.HasIndex(t => new { t.DefinitionKey, t.QueueCode, t.Assignee }).HasDatabaseName("IX_TASKS_QUEUE");
        Columns.Conventions(builder, (nameof(WorkTask.DefinitionKey), "DEF_KEY"), (nameof(WorkTask.Version), "ROW_VERSION"));

        builder.OwnsMany(t => t.Candidates, candidate =>
        {
            candidate.ToTable("TASK_CANDIDATES");
            candidate.WithOwner().HasForeignKey("TaskId").HasConstraintName("FK_TASK_CANDIDATES_TASK");
            candidate.Property<Guid>("TaskId").HasColumnName("TASK_ID");
            candidate.Property(c => c.Kind).HasColumnName("KIND").HasConversion<string>().HasMaxLength(20);
            candidate.Property(c => c.Value).HasColumnName("VALUE").HasMaxLength(Columns.Key);
            candidate.Property(c => c.Scope).HasColumnName("SCOPE").HasMaxLength(Columns.Code).IsRequired();
            candidate.HasKey("TaskId", nameof(TaskCandidate.Kind), nameof(TaskCandidate.Value), nameof(TaskCandidate.Scope)).HasName("PK_TASK_CANDIDATES");
            candidate.HasIndex(nameof(TaskCandidate.Kind), nameof(TaskCandidate.Value), nameof(TaskCandidate.Scope), "TaskId").HasDatabaseName("IX_TASK_CANDIDATES_VALUE");
        });
    }
}

internal sealed class WorkJobConfiguration : IEntityTypeConfiguration<WorkJob>
{
    public void Configure(EntityTypeBuilder<WorkJob> builder)
    {
        builder.ToTable("JOBS");
        builder.HasKey(j => j.Id).HasName("PK_JOBS");
        builder.Property(j => j.Id).ValueGeneratedNever();
        builder.Property(j => j.Step).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(j => j.JobType).HasMaxLength(Columns.Key).IsRequired();
        builder.Property(j => j.Input).IsRequired();
        builder.Property(j => j.ErrorCode).HasMaxLength(Columns.Code);
        builder.Property(j => j.LastError).HasMaxLength(Columns.Text);
        builder.Property(j => j.LeaseOwner).HasMaxLength(Columns.Key);
        builder.Property(j => j.Parked).HasMaxLength(Columns.Code);
        builder.Property(j => j.Version).IsConcurrencyToken();
        builder.HasOne<WorkflowCase>().WithMany().HasForeignKey(j => j.CaseId).HasConstraintName("FK_JOBS_CASE").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(j => new { j.CaseId, j.StepVisit }).IsUnique().HasDatabaseName("UX_JOBS_CASE_VISIT");
        builder.HasIndex(j => new { j.JobType, j.Status }).HasDatabaseName("IX_JOBS_TYPE_STATUS");
        Columns.Conventions(builder, (nameof(WorkJob.Version), "ROW_VERSION"));
    }
}

internal sealed class HistoryEntryConfiguration : IEntityTypeConfiguration<HistoryEntry>
{
    public void Configure(EntityTypeBuilder<HistoryEntry> builder)
    {
        builder.ToTable("HISTORY");
        builder.HasKey(h => h.Id).HasName("PK_HISTORY");
        builder.Property(h => h.Id).ValueGeneratedNever();
        builder.Property(h => h.Transition).HasMaxLength(Columns.Code);
        builder.Property(h => h.FromStep).HasMaxLength(Columns.Code);
        builder.Property(h => h.ToStep).HasMaxLength(Columns.Code);
        builder.Property(h => h.TriggerKind).HasMaxLength(30);
        builder.Property(h => h.Client).HasMaxLength(Columns.Code);
        builder.Property(h => h.CommentText).HasMaxLength(Columns.Text);
        builder.Property(h => h.ReasonCode).HasMaxLength(Columns.Code);
        builder.HasOne<WorkflowCase>().WithMany().HasForeignKey(h => h.CaseId).HasConstraintName("FK_HISTORY_CASE").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(h => new { h.CaseId, h.Seq }).IsUnique().HasDatabaseName("UX_HISTORY_CASE_SEQ");
        Columns.Conventions(builder);
    }
}

internal sealed class PersonConfiguration : IEntityTypeConfiguration<Person>
{
    public void Configure(EntityTypeBuilder<Person> builder)
    {
        builder.ToTable("PEOPLE");
        builder.HasKey(p => p.Subject).HasName("PK_PEOPLE");
        builder.Property(p => p.Subject).ValueGeneratedNever();
        builder.Property(p => p.DisplayName).HasMaxLength(Columns.Key);
        Columns.Conventions(builder);
    }
}

internal sealed class GroupMembershipConfiguration : IEntityTypeConfiguration<GroupMembership>
{
    public void Configure(EntityTypeBuilder<GroupMembership> builder)
    {
        builder.ToTable("PERSON_GROUPS");
        builder.HasKey(m => new { m.Source, m.Subject, m.GroupCode, m.Scope }).HasName("PK_PERSON_GROUPS");
        builder.Property(m => m.Source).HasMaxLength(Columns.Code);
        builder.Property(m => m.GroupCode).HasMaxLength(Columns.Code);
        builder.Property(m => m.Scope).HasMaxLength(Columns.Code);
        builder.Ignore(m => m.Qualified);
        builder.HasIndex(m => m.Subject).HasDatabaseName("IX_PERSON_GROUPS_SUBJECT");
        Columns.Conventions(builder);
    }
}

internal sealed class ManagerRelationConfiguration : IEntityTypeConfiguration<ManagerRelation>
{
    public void Configure(EntityTypeBuilder<ManagerRelation> builder)
    {
        builder.ToTable("PERSON_MANAGERS");
        builder.HasKey(m => new { m.Source, m.Subject, m.Relation }).HasName("PK_PERSON_MANAGERS");
        builder.Property(m => m.Source).HasMaxLength(Columns.Code);
        builder.Property(m => m.Relation).HasMaxLength(Columns.Code);
        Columns.Conventions(builder);
    }
}

internal sealed class IncidentConfiguration : IEntityTypeConfiguration<Incident>
{
    public void Configure(EntityTypeBuilder<Incident> builder)
    {
        builder.ToTable("INCIDENTS");
        builder.HasKey(i => i.Id).HasName("PK_INCIDENTS");
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.Cause).HasMaxLength(Columns.Code);
        builder.Property(i => i.Step).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(i => i.Details).HasMaxLength(Columns.Text);
        builder.Property(i => i.Resolution).HasMaxLength(Columns.Code);
        builder.Property(i => i.Version).IsConcurrencyToken();
        builder.HasOne<WorkflowCase>().WithMany().HasForeignKey(i => i.CaseId).HasConstraintName("FK_INCIDENTS_CASE").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(i => new { i.CaseId, i.Status }).HasDatabaseName("IX_INCIDENTS_CASE");
        builder.HasIndex(i => new { i.Status, i.LastSeenAt }).HasDatabaseName("IX_INCIDENTS_OPEN");
        builder.HasIndex(i => i.ResolvedAt).HasDatabaseName("IX_INCIDENTS_RESOLVED");
        Columns.Conventions(builder, (nameof(Incident.Version), "ROW_VERSION"));
    }
}

internal sealed class WorkTimerConfiguration : IEntityTypeConfiguration<WorkTimer>
{
    public void Configure(EntityTypeBuilder<WorkTimer> builder)
    {
        builder.ToTable("TIMERS");
        builder.HasKey(t => t.Id).HasName("PK_TIMERS");
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.Ref).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(t => t.LastError).HasMaxLength(Columns.Text);
        builder.Property(t => t.LeaseOwner).HasMaxLength(Columns.Key);
        builder.Property(t => t.Version).IsConcurrencyToken();
        builder.HasOne<WorkflowCase>().WithMany().HasForeignKey(t => t.CaseId).HasConstraintName("FK_TIMERS_CASE").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(t => new { t.Status, t.DueAt }).HasDatabaseName("IX_TIMERS_DUE");
        builder.HasIndex(t => t.CaseId).HasDatabaseName("IX_TIMERS_CASE");
        Columns.Conventions(builder, (nameof(WorkTimer.Version), "ROW_VERSION"));
    }
}

internal sealed class KeptMessageConfiguration : IEntityTypeConfiguration<KeptMessage>
{
    public void Configure(EntityTypeBuilder<KeptMessage> builder)
    {
        builder.ToTable("KEPT_MESSAGES");
        builder.HasKey(m => m.Id).HasName("PK_KEPT_MESSAGES");
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Name).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(m => m.DefinitionKey).HasMaxLength(Columns.Key).IsRequired();
        builder.Property(m => m.Scope).HasMaxLength(Columns.Code).IsRequired();
        builder.Property(m => m.BusinessKey).HasMaxLength(128);
        builder.Property(m => m.Payload).IsRequired();
        builder.HasOne<WorkflowCase>().WithMany().HasForeignKey(m => m.CaseId).HasConstraintName("FK_KEPT_MESSAGES_CASE").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(m => m.CaseId).HasDatabaseName("IX_KEPT_MESSAGES_CASE");
        builder.HasIndex(m => new { m.DefinitionKey, m.Scope, m.BusinessKey }).HasDatabaseName("IX_KEPT_MESSAGES_KEY");
        builder.HasIndex(m => m.ExpiresAt).HasDatabaseName("IX_KEPT_MESSAGES_EXPIRES");
        Columns.Conventions(builder);
    }
}

internal sealed class AppliedRequestConfiguration : IEntityTypeConfiguration<AppliedRequest>
{
    public void Configure(EntityTypeBuilder<AppliedRequest> builder)
    {
        builder.ToTable("APPLIED_REQUESTS");
        builder.HasKey(r => r.RequestKey).HasName("PK_APPLIED_REQUESTS");
        builder.Property(r => r.RequestKey).HasMaxLength(Columns.Key);

        // The retention round deletes the oldest receipts first.
        builder.HasIndex(r => r.AppliedAt).HasDatabaseName("IX_APPLIED_REQUESTS_APPLIED");
        Columns.Conventions(builder);
    }
}
