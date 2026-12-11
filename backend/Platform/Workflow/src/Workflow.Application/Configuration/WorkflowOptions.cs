using System.Text.RegularExpressions;

namespace Workflow.Application.Configuration;

/// <summary>
/// The <c>Workflow</c> section of the settings (docs/WORKFLOW-PLAN.md §6.7). Every key has a default, so an empty
/// section is valid; a value that cannot work stops the service at start (<see cref="Validate"/>).
/// <code>
/// "Workflow": {
///   "Workers": { "Enabled": false },
///   "Jobs": { "DefaultTimeout": "PT1H" }
/// }
/// </code>
/// </summary>
public sealed partial class WorkflowOptions
{
    public const string SectionName = "Workflow";

    public WorkflowEngineOptions Engine { get; set; } = new();

    public WorkflowWorkerOptions Workers { get; set; } = new();

    public WorkflowJobOptions Jobs { get; set; } = new();

    public WorkflowDistributionOptions Distribution { get; set; } = new();

    public WorkflowMessageOptions Messages { get; set; } = new();

    public WorkflowDefinitionOptions Definitions { get; set; } = new();

    public WorkflowRealtimeOptions Realtime { get; set; } = new();

    public WorkflowRetentionOptions Retention { get; set; } = new();

    public WorkflowCalendarsOptions Calendars { get; set; } = new();

    /// <summary>
    /// The client systems that may send commands, by their code: the <c>owner</c> of their definitions and the source
    /// of the people they write. None by default, and no settings file of the service names one: a client is
    /// registered where the service is deployed, beside the client's Kafka ACL.
    /// <code>
    /// "Clients": { "&lt;code&gt;": { "MayActForPeople": true, "MayWriteDirectory": false } }
    /// </code>
    /// </summary>
    public Dictionary<string, WorkflowClientOptions> Clients { get; set; } = new(StringComparer.Ordinal);

    public WorkflowDirectoryOptions Directory { get; set; } = new();

    /// <summary>What is wrong with the settings, one line for each key; empty when they are valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var failures = new List<string>();

        void AtLeast(int value, int minimum, string section, string name)
        {
            if (value < minimum)
            {
                failures.Add($"{SectionName}:{section}:{name} must be at least {minimum}, not {value}.");
            }
        }

        void PositiveDuration(string? value, string section, string name)
        {
            if (!IsoDuration.TryParse(value, out var duration) || duration <= TimeSpan.Zero)
            {
                failures.Add($"{SectionName}:{section}:{name} must be a positive ISO-8601 duration such as PT30M or P7D, not '{value}'.");
            }
        }

        AtLeast(Engine.MaxAutomaticSteps, 1, nameof(Engine), nameof(Engine.MaxAutomaticSteps));
        AtLeast(Engine.MaxTreeDepth, 1, nameof(Engine), nameof(Engine.MaxTreeDepth));
        AtLeast(Engine.CommandRetries, 0, nameof(Engine), nameof(Engine.CommandRetries));
        AtLeast(Engine.RootLockWaitSeconds, 1, nameof(Engine), nameof(Engine.RootLockWaitSeconds));
        AtLeast(Engine.MaxDataBytes, 1, nameof(Engine), nameof(Engine.MaxDataBytes));
        AtLeast(Engine.MaxEventDataBytes, 1, nameof(Engine), nameof(Engine.MaxEventDataBytes));
        AtLeast(Engine.MaxDefinitionBytes, 1, nameof(Engine), nameof(Engine.MaxDefinitionBytes));

        // Each number is checked on its own. The lease is not tied to the poll period or to the round: a claimed row
        // is read again under the guard of its case tree (docs/WORKFLOW-PLAN.md §5.4), so a short lease costs work,
        // never a second firing.
        AtLeast(Workers.TimerPollSeconds, 1, nameof(Workers), nameof(Workers.TimerPollSeconds));
        AtLeast(Workers.TimerBatch, 1, nameof(Workers), nameof(Workers.TimerBatch));
        AtLeast(Workers.LeaseSeconds, 1, nameof(Workers), nameof(Workers.LeaseSeconds));
        AtLeast(Workers.MaxTimerAttempts, 1, nameof(Workers), nameof(Workers.MaxTimerAttempts));
        AtLeast(Workers.TimerBackoffSeconds, 1, nameof(Workers), nameof(Workers.TimerBackoffSeconds));
        AtLeast(Workers.TimerMaxBackoffSeconds, 1, nameof(Workers), nameof(Workers.TimerMaxBackoffSeconds));
        AtLeast(Workers.RoundBudgetSeconds, 1, nameof(Workers), nameof(Workers.RoundBudgetSeconds));
        AtLeast(Workers.MigrationPassSeconds, 1, nameof(Workers), nameof(Workers.MigrationPassSeconds));
        AtLeast(Workers.MigrationBatch, 1, nameof(Workers), nameof(Workers.MigrationBatch));

        AtLeast(Jobs.DefaultLeaseSeconds, 1, nameof(Jobs), nameof(Jobs.DefaultLeaseSeconds));
        AtLeast(Jobs.DefaultRetries, 0, nameof(Jobs), nameof(Jobs.DefaultRetries));
        PositiveDuration(Jobs.DefaultBackoff, nameof(Jobs), nameof(Jobs.DefaultBackoff));
        PositiveDuration(Jobs.DefaultTimeout, nameof(Jobs), nameof(Jobs.DefaultTimeout));
        AtLeast(Jobs.WatchdogSeconds, 1, nameof(Jobs), nameof(Jobs.WatchdogSeconds));
        PositiveDuration(Jobs.MaxBackoff, nameof(Jobs), nameof(Jobs.MaxBackoff));

        AtLeast(Distribution.PassSeconds, 1, nameof(Distribution), nameof(Distribution.PassSeconds));
        AtLeast(Distribution.BatchPerQueue, 1, nameof(Distribution), nameof(Distribution.BatchPerQueue));
        AtLeast(Distribution.AbsenceSeconds, 1, nameof(Distribution), nameof(Distribution.AbsenceSeconds));

        PositiveDuration(Messages.KeepFor, nameof(Messages), nameof(Messages.KeepFor));
        AtLeast(Messages.PendingPassSeconds, 1, nameof(Messages), nameof(Messages.PendingPassSeconds));

        AtLeast(Definitions.ChainWarningSteps, 1, nameof(Definitions), nameof(Definitions.ChainWarningSteps));
        AtLeast(Definitions.ChainAnalysisBudget, 1, nameof(Definitions), nameof(Definitions.ChainAnalysisBudget));

        AtLeast(Realtime.MaxRecipients, 1, nameof(Realtime), nameof(Realtime.MaxRecipients));

        AtLeast(Retention.HistoryDays, 1, nameof(Retention), nameof(Retention.HistoryDays));
        AtLeast(Retention.MessagingDays, 1, nameof(Retention), nameof(Retention.MessagingDays));
        AtLeast(Retention.IncidentDays, 1, nameof(Retention), nameof(Retention.IncidentDays));

        Calendars.Default.AddProblems(failures);

        foreach (var code in Clients.Keys.Where(code => !ClientCode().IsMatch(code)).Order(StringComparer.Ordinal))
        {
            failures.Add(
                $"{SectionName}:{nameof(Clients)}:{code} is not a client code: write the owner of the client's definitions, "
                + "2 to 30 lower-case letters, digits and hyphens that start with a letter.");
        }

        if (!string.IsNullOrWhiteSpace(Directory.PersonSource) && !Clients.ContainsKey(Directory.PersonSource))
        {
            failures.Add(
                $"{SectionName}:{nameof(Directory)}:{nameof(Directory.PersonSource)} '{Directory.PersonSource}' is not a "
                + $"registered client: add {SectionName}:{nameof(Clients)}:{Directory.PersonSource}, or leave it empty.");
        }

        return failures;
    }

    /// <summary>The owner part of a definition key (docs/WORKFLOW-PLAN.md §3.1): a client is the owner of its definitions.</summary>
    [GeneratedRegex(@"^[a-z][a-z0-9-]{1,29}\z")]
    private static partial Regex ClientCode();
}

/// <summary><c>Workflow:Engine</c>: limits of one trigger.</summary>
public sealed class WorkflowEngineOptions
{
    /// <summary>
    /// Moves one trigger may make without waiting, counted over the whole case tree: automatic, joined and deadlock
    /// transitions and every child case entered. Reaching it is a data error, so a definition that loops cannot run
    /// for ever. At least 1.
    /// </summary>
    public int MaxAutomaticSteps { get; set; } = 64;

    /// <summary>Levels of child cases under a root. A child is never created at this depth: that is a data error. At least 1.</summary>
    public int MaxTreeDepth { get; set; } = 8;

    /// <summary>
    /// Retries after the first attempt, each from a clean read, when another writer changed the case tree first: a
    /// trigger runs 1 + this many times at most. Zero or more.
    /// </summary>
    public int CommandRetries { get; set; } = 3;

    /// <summary>Seconds a trigger waits for the lock on the root case of its tree before it counts as a lost race. At least 1.</summary>
    public int RootLockWaitSeconds { get; set; } = 10;

    /// <summary>
    /// Bytes the data of one case may take when it is written. A write that leaves more is a data error; variables,
    /// form inputs, a message payload or a job result larger than this are refused before they are read. At least 1.
    /// </summary>
    public int MaxDataBytes { get; set; } = 262144;

    /// <summary>
    /// Bytes the data one event carries (the input of a job, the payload of a signal) may take as it is written
    /// inside the event, where a quote or a letter outside ASCII takes six bytes. More is a data error. Keep it
    /// under the message limit of the broker and of the producer (1 MB by default) less a few kilobytes for the rest
    /// of the event: an event the broker refuses stops the outbox of every case. At least 1.
    /// </summary>
    public int MaxEventDataBytes { get; set; } = 786432;

    /// <summary>Bytes a definition document may take when it is imported. A larger one is refused. At least 1.</summary>
    public int MaxDefinitionBytes { get; set; } = 1048576;
}

/// <summary>
/// <c>Workflow:Workers</c>: the background workers of a pod. Any number of pods run them and none leads: timers and
/// migration plans are claimed with a lease, every other pass is settled by the version of the case tree.
/// </summary>
public sealed class WorkflowWorkerOptions
{
    /// <summary>False runs the API alone, with no worker in this pod.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Seconds between two looks for due timers. At least 1.</summary>
    public int TimerPollSeconds { get; set; } = 5;

    /// <summary>Due timers one look claims at most. At least 1.</summary>
    public int TimerBatch { get; set; } = 50;

    /// <summary>Seconds a worker keeps the rows it claimed; after that another pod may take them. At least 1.</summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>Technical failures after which a timer stops being tried and an incident is raised. At least 1.</summary>
    public int MaxTimerAttempts { get; set; } = 5;

    /// <summary>Seconds a timer waits after its first technical failure; the wait doubles with each further one. At least 1.</summary>
    public int TimerBackoffSeconds { get; set; } = 30;

    /// <summary>Seconds a failing timer waits at most between two attempts. At least 1.</summary>
    public int TimerMaxBackoffSeconds { get; set; } = 900;

    /// <summary>Seconds one round may spend on the timers it claimed. At least 1.</summary>
    public int RoundBudgetSeconds { get; set; } = 30;

    /// <summary>Seconds between two looks for a running migration plan whose lease ran out, to continue it. At least 1.</summary>
    public int MigrationPassSeconds { get; set; } = 60;

    /// <summary>How many case trees one pass of a migration plan moves. At least 1.</summary>
    public int MigrationBatch { get; set; } = 100;
}

/// <summary><c>Workflow:Jobs</c>: what applies to a job when its step says nothing, and the watchdog of all jobs.</summary>
public sealed class WorkflowJobOptions
{
    private const string Section = $"{WorkflowOptions.SectionName}:{nameof(WorkflowOptions.Jobs)}";

    /// <summary>Seconds a worker that takes a job over HTTP holds it when it asks for no lease of its own. At least 1.</summary>
    public int DefaultLeaseSeconds { get; set; } = 300;

    /// <summary>Times a failed job is tried again. Zero or more.</summary>
    public int DefaultRetries { get; set; } = 3;

    /// <summary>The wait before the first retry; it doubles with each further one: an ISO-8601 duration.</summary>
    public string DefaultBackoff { get; set; } = "PT1M";

    /// <summary>How long the engine waits for the answer to one attempt before the attempt counts as failed: an ISO-8601 duration.</summary>
    public string DefaultTimeout { get; set; } = "PT30M";

    /// <summary>Seconds between two looks for retries that are due and for leases that ran out. At least 1.</summary>
    public int WatchdogSeconds { get; set; } = 30;

    /// <summary>The longest wait between two attempts of any job, whatever its backoff: an ISO-8601 duration.</summary>
    public string MaxBackoff { get; set; } = "PT1H";

    /// <summary><see cref="DefaultBackoff"/> as a time span.</summary>
    public TimeSpan GetDefaultBackoff() => IsoDuration.Parse(DefaultBackoff, $"{Section}:{nameof(DefaultBackoff)}");

    /// <summary><see cref="DefaultTimeout"/> as a time span.</summary>
    public TimeSpan GetDefaultTimeout() => IsoDuration.Parse(DefaultTimeout, $"{Section}:{nameof(DefaultTimeout)}");

    /// <summary><see cref="MaxBackoff"/> as a time span.</summary>
    public TimeSpan GetMaxBackoff() => IsoDuration.Parse(MaxBackoff, $"{Section}:{nameof(MaxBackoff)}");
}

/// <summary><c>Workflow:Distribution</c>: giving waiting tasks to the people of a queue, and taking them back from people who are gone.</summary>
public sealed class WorkflowDistributionOptions
{
    /// <summary>Seconds between two passes over the tasks that still wait for a person. At least 1.</summary>
    public int PassSeconds { get; set; } = 15;

    /// <summary>Tasks of one queue a pass tries at most; the next pass continues after the last one it tried. At least 1.</summary>
    public int BatchPerQueue { get; set; } = 20;

    /// <summary>Seconds between two looks for held tasks whose holder is away or inactive longer than the queue allows. At least 1.</summary>
    public int AbsenceSeconds { get; set; } = 60;
}

/// <summary><c>Workflow:Messages</c>: messages that arrive before a case waits for them.</summary>
public sealed class WorkflowMessageOptions
{
    /// <summary>
    /// How long an early message is kept for the case that will wait for it, when its declaration names no time of
    /// its own: an ISO-8601 duration.
    /// </summary>
    public string KeepFor { get; set; } = "P7D";

    /// <summary>Seconds between two passes that offer the kept messages to their cases and delete the expired ones. At least 1.</summary>
    public int PendingPassSeconds { get; set; } = 30;

    /// <summary><see cref="KeepFor"/> as a time span.</summary>
    public TimeSpan GetKeepFor() =>
        IsoDuration.Parse(KeepFor, $"{WorkflowOptions.SectionName}:{nameof(WorkflowOptions.Messages)}:{nameof(KeepFor)}");
}

/// <summary><c>Workflow:Definitions</c>: the analysis of automatic chains when a definition is validated.</summary>
public sealed class WorkflowDefinitionOptions
{
    /// <summary>Automatic steps in a row above which validation warns. At least 1.</summary>
    public int ChainWarningSteps { get; set; } = 8;

    /// <summary>Paths the analysis follows before it stops and reports that its result is incomplete. At least 1.</summary>
    public int ChainAnalysisBudget { get; set; } = 20000;
}

/// <summary><c>Workflow:Realtime</c>: the thin "changed" messages that make task lists refetch.</summary>
public sealed class WorkflowRealtimeOptions
{
    /// <summary>
    /// People one change of a task is announced to at most. Above it no message is sent: the task lists refetch on
    /// focus and on their own interval. At least 1.
    /// </summary>
    public int MaxRecipients { get; set; } = 25;
}

/// <summary><c>Workflow:Retention</c>: what the daily retention job deletes.</summary>
public sealed class WorkflowRetentionOptions
{
    /// <summary>Days a closed case and its history are kept, counted from the day it closed. At least 1.</summary>
    public int HistoryDays { get; set; } = 3650;

    /// <summary>
    /// Days the technical messaging rows are kept, the record of applied commands among them. Never set it below the
    /// time a command can stay on its topic (the retention of the topic plus one segment, 7 + 7 days as deployed): a
    /// deleted record then never meets its command again. At least 1.
    /// </summary>
    public int MessagingDays { get; set; } = 14;

    /// <summary>Days a resolved incident is kept. At least 1.</summary>
    public int IncidentDays { get; set; } = 90;
}

/// <summary><c>Workflow:Calendars</c>: the calendar the settings carry.</summary>
public sealed class WorkflowCalendarsOptions
{
    /// <summary>
    /// The calendar of a definition that names the calendar <c>default</c> when none is stored under that code, for
    /// its owner or for every owner.
    /// </summary>
    public WorkflowCalendarOptions Default { get; set; } = new();
}

/// <summary><c>Workflow:Calendars:Default</c>: the working hours that deadlines in business time are counted on.</summary>
public sealed class WorkflowCalendarOptions
{
    private const string Section =
        $"{WorkflowOptions.SectionName}:{nameof(WorkflowOptions.Calendars)}:{nameof(WorkflowCalendarsOptions.Default)}";

    /// <summary>The time zone the working hours are written in: an IANA name such as <c>UTC</c> or <c>Asia/Riyadh</c>.</summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>
    /// The working week: for each working day its English name (<c>Sunday</c> … <c>Saturday</c>, in any letter case)
    /// and the list of its working intervals. An interval is <c>"HH:mm-HH:mm"</c> on the 24-hour clock of
    /// <see cref="TimeZone"/>, from 00:00 to 24:00, its start before its end; the intervals of a day do not overlap
    /// (one may begin where another ends).
    /// <code>
    /// "Week": {
    ///   "Sunday": [ "08:00-12:00", "13:00-16:00" ],
    ///   "Monday": [ "08:00-16:00" ]
    /// }
    /// </code>
    /// A day that is not named is a day off. A week that names no interval at all is the default: every day,
    /// 00:00-24:00. That is why it is empty here and in the settings file: the configuration adds the items of a list
    /// to the ones already there, so a week written in two places would be the sum of both. Write the whole week in
    /// one place. As environment variables an interval is <c>Workflow__Calendars__Default__Week__Sunday__0</c>, the
    /// next one <c>…__1</c>.
    /// </summary>
    public Dictionary<string, string[]> Week { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary><see cref="TimeZone"/> as a time zone.</summary>
    public TimeZoneInfo GetTimeZone() =>
        TryFindTimeZone(out var zone) ? zone : throw new FormatException(UnknownTimeZone());

    /// <summary>
    /// <see cref="Week"/> read: for each of the seven days its working intervals as times since midnight, the earliest
    /// first; an empty list is a day off. The end of the last interval of a day may be 24 hours.
    /// </summary>
    public IReadOnlyDictionary<DayOfWeek, IReadOnlyList<(TimeSpan From, TimeSpan To)>> GetWeek()
    {
        var problems = new List<string>();
        var week = WorkingWeek.Read(Week, $"{Section}:{nameof(Week)}", problems);
        return problems.Count == 0 ? week : throw new FormatException(problems[0]);
    }

    /// <summary>Adds what is wrong with the calendar, one line for each key.</summary>
    internal void AddProblems(List<string> problems)
    {
        if (!TryFindTimeZone(out _))
        {
            problems.Add(UnknownTimeZone());
        }

        WorkingWeek.Read(Week, $"{Section}:{nameof(Week)}", problems);
    }

    private bool TryFindTimeZone(out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(TimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out var found))
        {
            return false;
        }

        zone = found;
        return true;
    }

    private string UnknownTimeZone() =>
        $"{Section}:{nameof(TimeZone)} '{TimeZone}' is not a time zone this machine knows: write an IANA name such as UTC or Asia/Riyadh.";
}

/// <summary><c>Workflow:Clients:&lt;code&gt;</c>: what one registered client system may do beyond sending commands for what it owns.</summary>
public sealed class WorkflowClientOptions
{
    /// <summary>True lets a command of this client name the person it acts for. From any other client that name is ignored.</summary>
    public bool MayActForPeople { get; set; }

    /// <summary>True lets this client write people, with their groups and managers, into the directory under its own code.</summary>
    public bool MayWriteDirectory { get; set; }
}

/// <summary><c>Workflow:Directory</c>: the directory of people the engine resolves its actor rules on.</summary>
public sealed class WorkflowDirectoryOptions
{
    /// <summary>
    /// The code of the one client that may say whether a person is active, away, and who stands in for them. Empty by
    /// default: then only an administrator and the person do. When set it names a client registered under
    /// <c>Workflow:Clients</c>.
    /// </summary>
    public string PersonSource { get; set; } = string.Empty;
}
