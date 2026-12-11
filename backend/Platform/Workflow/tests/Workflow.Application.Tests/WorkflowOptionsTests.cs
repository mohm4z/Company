using System.Text.Json;
using Workflow.Application.Configuration;

namespace Workflow.Application.Tests;

/// <summary>
/// The <c>Workflow</c> settings: the keys and the defaults are the ones of docs/WORKFLOW-PLAN.md §6.7, and a wrong value
/// is named with its key so the service can refuse to start with a message an operator can act on.
/// </summary>
public class WorkflowOptionsTests
{
    /// <summary>docs/WORKFLOW-PLAN.md §6.7, key by key: no key more, no key less.</summary>
    private static readonly Dictionary<string, string> DefaultsOfThePlan = new(StringComparer.Ordinal)
    {
        ["Engine:MaxAutomaticSteps"] = "64",
        ["Engine:MaxTreeDepth"] = "8",
        ["Engine:CommandRetries"] = "3",
        ["Engine:RootLockWaitSeconds"] = "10",
        ["Engine:MaxDataBytes"] = "262144",
        ["Engine:MaxEventDataBytes"] = "786432",
        ["Engine:MaxDefinitionBytes"] = "1048576",
        ["Workers:Enabled"] = "true",
        ["Workers:TimerPollSeconds"] = "5",
        ["Workers:TimerBatch"] = "50",
        ["Workers:LeaseSeconds"] = "60",
        ["Workers:MaxTimerAttempts"] = "5",
        ["Workers:TimerBackoffSeconds"] = "30",
        ["Workers:TimerMaxBackoffSeconds"] = "900",
        ["Workers:RoundBudgetSeconds"] = "30",
        ["Workers:MigrationPassSeconds"] = "60",
        ["Workers:MigrationBatch"] = "100",
        ["Jobs:DefaultLeaseSeconds"] = "300",
        ["Jobs:DefaultRetries"] = "3",
        ["Jobs:DefaultBackoff"] = "PT1M",
        ["Jobs:DefaultTimeout"] = "PT30M",
        ["Jobs:WatchdogSeconds"] = "30",
        ["Jobs:MaxBackoff"] = "PT1H",
        ["Distribution:PassSeconds"] = "15",
        ["Distribution:BatchPerQueue"] = "20",
        ["Distribution:AbsenceSeconds"] = "60",
        ["Messages:KeepFor"] = "P7D",
        ["Messages:PendingPassSeconds"] = "30",
        ["Definitions:ChainWarningSteps"] = "8",
        ["Definitions:ChainAnalysisBudget"] = "20000",
        ["Realtime:MaxRecipients"] = "25",
        ["Retention:HistoryDays"] = "3650",
        ["Retention:MessagingDays"] = "14",
        ["Retention:IncidentDays"] = "90",
        ["Calendars:Default:TimeZone"] = "UTC",
        // Every day 00:00-24:00 is a week that names no day: WorkflowCalendarOptions.Week says why.
        ["Calendars:Default:Week"] = "{}",
        // No client and no source of people: those are values of a deployment.
        ["Clients"] = "{}",
        ["Directory:PersonSource"] = "",
    };

    public static TheoryData<string> NumberKeys() => new(Numbers().Select(number => number.Key));

    [Fact]
    public void The_options_hold_exactly_the_keys_of_the_plan_with_their_defaults()
    {
        using var written = JsonSerializer.SerializeToDocument(new WorkflowOptions());
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        Flatten(written.RootElement, string.Empty, defaults);

        Assert.Equal(
            DefaultsOfThePlan.Select(pair => $"{pair.Key} = {pair.Value}").Order(StringComparer.Ordinal),
            defaults.Select(pair => $"{pair.Key} = {pair.Value}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_defaults_are_valid() => Assert.Empty(new WorkflowOptions().Validate());

    [Theory]
    [MemberData(nameof(NumberKeys))]
    public void A_number_below_zero_is_reported_with_its_key(string key)
    {
        var options = new WorkflowOptions();
        Set(options, key, -1);

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith(key + " ", failure, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(NumberKeys))]
    public void Zero_is_reported_with_its_key_unless_it_counts_retries(string key)
    {
        var options = new WorkflowOptions();
        Set(options, key, 0);

        if (key is "Workflow:Engine:CommandRetries" or "Workflow:Jobs:DefaultRetries")
        {
            // No retry at all is a choice: the first attempt is the only one.
            Assert.Empty(options.Validate());
            return;
        }

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith(key + " ", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_number_of_the_plan_is_checked()
    {
        var planned = DefaultsOfThePlan.Where(pair => int.TryParse(pair.Value, out _)).Select(pair => $"Workflow:{pair.Key}");

        Assert.Equal(planned.Order(StringComparer.Ordinal), Numbers().Select(number => number.Key).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(60, 60)]
    [InlineData(120, 60)]
    [InlineData(5, 1)]
    public void A_number_is_not_tied_to_another_number(int pollSeconds, int leaseSeconds)
    {
        var options = new WorkflowOptions();
        options.Workers.TimerPollSeconds = pollSeconds;
        options.Workers.LeaseSeconds = leaseSeconds;

        // The plan relates no key to another: a deployment that looks for timers once a minute keeps the default lease.
        // A lease that runs out early costs work only, since a claimed timer is read again before it fires.
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Every_wrong_value_is_reported_not_only_the_first()
    {
        var options = new WorkflowOptions();
        options.Workers.TimerBatch = 0;
        options.Retention.HistoryDays = -1;
        options.Messages.KeepFor = "a week";
        options.Calendars.Default.TimeZone = "Nowhere/Never";
        options.Directory.PersonSource = "people";

        Assert.Equal(5, options.Validate().Count);
    }

    [Fact]
    public void Durations_are_read_as_ISO_8601()
    {
        var options = new WorkflowOptions();
        options.Messages.KeepFor = "P1DT12H";

        Assert.Equal(TimeSpan.FromMinutes(1), options.Jobs.GetDefaultBackoff());
        Assert.Equal(TimeSpan.FromMinutes(30), options.Jobs.GetDefaultTimeout());
        Assert.Equal(TimeSpan.FromHours(1), options.Jobs.GetMaxBackoff());
        Assert.Equal(TimeSpan.FromHours(36), options.Messages.GetKeepFor());
    }

    [Theory]
    [InlineData("Workflow:Jobs:DefaultBackoff")]
    [InlineData("Workflow:Jobs:DefaultTimeout")]
    [InlineData("Workflow:Jobs:MaxBackoff")]
    [InlineData("Workflow:Messages:KeepFor")]
    public void A_duration_that_cannot_be_read_is_reported_with_its_key(string key)
    {
        var options = new WorkflowOptions();
        SetDuration(options, key, "half an hour");

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith(key + " ", failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("30m")]
    [InlineData("00:30:00")]
    [InlineData("PT0S")]
    [InlineData("-PT5M")]
    public void A_duration_must_be_ISO_8601_and_positive(string value)
    {
        var options = new WorkflowOptions();
        options.Jobs.DefaultTimeout = value;

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith("Workflow:Jobs:DefaultTimeout ", failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Workflow:Jobs:DefaultBackoff")]
    [InlineData("Workflow:Jobs:DefaultTimeout")]
    [InlineData("Workflow:Jobs:MaxBackoff")]
    [InlineData("Workflow:Messages:KeepFor")]
    public void Reading_a_duration_that_was_never_checked_says_which_key_is_wrong(string key)
    {
        var options = new WorkflowOptions();
        SetDuration(options, key, "soon");

        var exception = Assert.Throws<FormatException>(() => key switch
        {
            "Workflow:Jobs:DefaultBackoff" => options.Jobs.GetDefaultBackoff(),
            "Workflow:Jobs:DefaultTimeout" => options.Jobs.GetDefaultTimeout(),
            "Workflow:Jobs:MaxBackoff" => options.Jobs.GetMaxBackoff(),
            _ => options.Messages.GetKeepFor(),
        });
        Assert.StartsWith(key + " ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_default_calendar_is_every_day_all_day_in_UTC()
    {
        var calendar = new WorkflowOptions().Calendars.Default;

        Assert.Equal(TimeZoneInfo.Utc, calendar.GetTimeZone());
        var week = calendar.GetWeek();
        Assert.Equal(Enum.GetValues<DayOfWeek>(), week.Keys.Order());
        Assert.All(week.Values, intervals => Assert.Equal(new[] { (TimeSpan.Zero, TimeSpan.FromHours(24)) }, intervals));
    }

    [Fact]
    public void A_week_is_the_intervals_of_its_days_and_a_day_that_is_not_named_is_a_day_off()
    {
        var options = new WorkflowOptions();
        options.Calendars.Default.Week = new Dictionary<string, string[]>
        {
            // Written in any sequence and in any letter case; read with the earliest interval first.
            ["Sunday"] = ["13:00-16:30", "08:00-12:00"],
            ["monday"] = ["00:00-24:00"],
        };

        Assert.Empty(options.Validate());
        var week = options.Calendars.Default.GetWeek();
        Assert.Equal(
            new[] { (TimeSpan.FromHours(8), TimeSpan.FromHours(12)), (TimeSpan.FromHours(13), new TimeSpan(16, 30, 0)) },
            week[DayOfWeek.Sunday]);
        Assert.Equal(new[] { (TimeSpan.Zero, TimeSpan.FromHours(24)) }, week[DayOfWeek.Monday]);
        Assert.All(
            new[] { DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday },
            day => Assert.Empty(week[day]));
    }

    [Fact]
    public void Intervals_of_a_day_may_touch()
    {
        var options = new WorkflowOptions();
        options.Calendars.Default.Week = new Dictionary<string, string[]> { ["Sunday"] = ["08:00-12:00", "12:00-16:00"] };

        Assert.Empty(options.Validate());
        Assert.Equal(2, options.Calendars.Default.GetWeek()[DayOfWeek.Sunday].Count);
    }

    [Theory]
    [InlineData("08:00-12:00", "11:00-13:00")]
    [InlineData("08:00-12:00", "08:00-12:00")]
    [InlineData("09:00-10:00", "08:00-12:00")]
    [InlineData("00:00-24:00", "23:59-24:00")]
    public void Intervals_of_a_day_that_overlap_are_reported_with_the_key_of_the_day(string first, string second)
    {
        var options = new WorkflowOptions();
        options.Calendars.Default.Week = new Dictionary<string, string[]> { ["Sunday"] = [first, second] };

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith("Workflow:Calendars:Default:Week:Sunday ", failure, StringComparison.Ordinal);
        Assert.Throws<FormatException>(() => options.Calendars.Default.GetWeek());
    }

    [Theory]
    [InlineData("Sunday", "8-12")]
    [InlineData("Sunday", "8:00-12:00")]
    [InlineData("Sunday", "08:00 - 12:00")]
    [InlineData("Sunday", "08:00-12:60")]
    [InlineData("Sunday", "08:00-25:00")]
    [InlineData("Sunday", "23:00-24:30")]
    [InlineData("Sunday", "12:00-08:00")]
    [InlineData("Sunday", "08:00-08:00")]
    [InlineData("Sunday", "08:00-12:00\n")]
    [InlineData("Sunday", "")]
    [InlineData("Restday", "08:00-12:00")]
    [InlineData("0", "08:00-12:00")]
    [InlineData("", "08:00-12:00")]
    public void A_day_that_cannot_be_read_is_reported_with_its_key(string day, string interval)
    {
        var options = new WorkflowOptions();
        options.Calendars.Default.Week = new Dictionary<string, string[]> { [day] = [interval] };

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith($"Workflow:Calendars:Default:Week:{day} ", failure, StringComparison.Ordinal);
        Assert.Throws<FormatException>(() => options.Calendars.Default.GetWeek());
    }

    [Fact]
    public void A_day_is_named_once()
    {
        var options = new WorkflowOptions();
        options.Calendars.Default.Week = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Sunday"] = ["08:00-12:00"],
            ["SUNDAY"] = ["13:00-16:00"],
        };

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith("Workflow:Calendars:Default:Week:Sunday ", failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Nowhere/Never")]
    public void A_time_zone_that_is_not_known_is_reported_with_its_key(string timeZone)
    {
        var options = new WorkflowOptions();
        options.Calendars.Default.TimeZone = timeZone;

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith("Workflow:Calendars:Default:TimeZone ", failure, StringComparison.Ordinal);
        Assert.Throws<FormatException>(() => options.Calendars.Default.GetTimeZone());
    }

    [Fact]
    public void A_client_may_do_nothing_more_until_its_registration_says_so()
    {
        var options = new WorkflowOptions();
        options.Clients["buying"] = new WorkflowClientOptions();

        Assert.Empty(options.Validate());
        Assert.False(options.Clients["buying"].MayActForPeople);
        Assert.False(options.Clients["buying"].MayWriteDirectory);
    }

    [Theory]
    [InlineData("")]
    [InlineData("b")]
    [InlineData("Buying")]
    [InlineData("9-to-5")]
    [InlineData("buying.approvals")]
    [InlineData("two words")]
    [InlineData("a-code-that-is-longer-than-thirty")]
    public void A_client_code_that_cannot_own_a_definition_is_reported_with_its_key(string code)
    {
        var options = new WorkflowOptions();
        options.Clients[code] = new WorkflowClientOptions();

        // A client is the owner of its definitions, so its code has the form of the owner part of a definition key.
        var failure = Assert.Single(options.Validate());
        Assert.StartsWith($"Workflow:Clients:{code} ", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void The_source_of_people_must_be_a_registered_client()
    {
        var options = new WorkflowOptions();
        options.Directory.PersonSource = "people";

        var failure = Assert.Single(options.Validate());
        Assert.StartsWith("Workflow:Directory:PersonSource ", failure, StringComparison.Ordinal);

        options.Clients["people"] = new WorkflowClientOptions { MayWriteDirectory = true };
        Assert.Empty(options.Validate());
    }

    /// <summary>Every whole-number setting of the section, found on the options themselves so that a new one cannot be left unchecked.</summary>
    private static IEnumerable<(string Key, Action<WorkflowOptions, int> Set)> Numbers() =>
        from section in typeof(WorkflowOptions).GetProperties()
        where section.PropertyType.Namespace == typeof(WorkflowOptions).Namespace
        from setting in section.PropertyType.GetProperties()
        where setting.PropertyType == typeof(int)
        select (
            $"{WorkflowOptions.SectionName}:{section.Name}:{setting.Name}",
            (Action<WorkflowOptions, int>)((options, value) => setting.SetValue(section.GetValue(options), value)));

    private static void Set(WorkflowOptions options, string key, int value) =>
        Numbers().Single(number => number.Key == key).Set(options, value);

    private static void SetDuration(WorkflowOptions options, string key, string value)
    {
        switch (key)
        {
            case "Workflow:Jobs:DefaultBackoff": options.Jobs.DefaultBackoff = value; break;
            case "Workflow:Jobs:DefaultTimeout": options.Jobs.DefaultTimeout = value; break;
            case "Workflow:Jobs:MaxBackoff": options.Jobs.MaxBackoff = value; break;
            case "Workflow:Messages:KeepFor": options.Messages.KeepFor = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(key), key, "No duration is written under this key.");
        }
    }

    /// <summary>A group is an object that has members; anything else is a value, an empty object too.</summary>
    private static void Flatten(JsonElement element, string path, Dictionary<string, string> values)
    {
        if (element.ValueKind == JsonValueKind.Object && element.EnumerateObject().Any())
        {
            foreach (var member in element.EnumerateObject())
            {
                Flatten(member.Value, path.Length == 0 ? member.Name : $"{path}:{member.Name}", values);
            }

            return;
        }

        values[path] = element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText();
    }
}
