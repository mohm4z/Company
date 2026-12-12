namespace BB.Jobs.History;

/// <summary>
/// The paused flag of a recurring definition (JOB_SCHEDULES, D10). Hangfire has no pause and every replica registers
/// the recurring jobs at start, so the flag lives here; <c>RecurringJobRegistrar</c> leaves a paused definition out of
/// Hangfire. A definition without a row is not paused.
/// </summary>
public sealed class JobSchedule
{
    public JobSchedule(string definitionId, bool paused, string? changedBy, DateTime changedAtUtc)
    {
        DefinitionId = definitionId;
        Change(paused, changedBy, changedAtUtc);
    }

    public string DefinitionId { get; private set; }

    public bool Paused { get; private set; }

    /// <summary>The operator who paused or resumed it last.</summary>
    public string? ChangedBy { get; private set; }

    public DateTime ChangedAtUtc { get; private set; }

    public void Change(bool paused, string? changedBy, DateTime changedAtUtc)
    {
        Paused = paused;
        ChangedBy = JobRun.Cut(changedBy, JobScheduleConfiguration.ChangedByMaxLength);
        ChangedAtUtc = changedAtUtc;
    }

#pragma warning disable CS8618 // Used by EF Core only.
    private JobSchedule()
    {
    }
#pragma warning restore CS8618
}
