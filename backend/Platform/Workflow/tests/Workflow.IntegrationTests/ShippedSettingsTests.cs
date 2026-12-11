using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Workflow.Application.Configuration;
using Workflow.Infrastructure;

namespace Workflow.IntegrationTests;

/// <summary>
/// The settings files the host ships with (copied next to this assembly by the reference to <c>Workflow.Api</c>):
/// the names of docs/WORKFLOW-PLAN.md §0 and every key of §6.7 with its default.
/// </summary>
public class ShippedSettingsTests
{
    private const string MainFile = "appsettings.json";

    private const string DevelopmentFile = "appsettings.Development.json";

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

    private static readonly IConfiguration Shipped = Load(MainFile);

    private static readonly IConfiguration Development = Load(DevelopmentFile);

    [Fact]
    public void The_workflow_section_holds_every_key_of_the_plan_with_its_default()
    {
        // Read as JSON, not as configuration: configuration cannot tell an empty object from a key that is not there.
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, MainFile)));
        var shipped = new Dictionary<string, string>(StringComparer.Ordinal);
        Flatten(file.RootElement.GetProperty(WorkflowOptions.SectionName), string.Empty, shipped);

        Assert.Equal(
            DefaultsOfThePlan.Select(pair => $"{pair.Key} = {pair.Value}").Order(StringComparer.Ordinal),
            shipped.Select(pair => $"{pair.Key} = {pair.Value}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_shipped_values_are_the_defaults_of_the_options_class()
    {
        var bound = Shipped.GetSection(WorkflowOptions.SectionName).Get<WorkflowOptions>();

        Assert.NotNull(bound);
        Assert.Empty(bound.Validate());
        Assert.Equal(JsonSerializer.Serialize(new WorkflowOptions()), JsonSerializer.Serialize(bound));
    }

    [Fact]
    public void The_shipped_calendar_is_every_day_all_day_in_UTC()
    {
        var calendar = Shipped.GetSection(WorkflowOptions.SectionName).Get<WorkflowOptions>()!.Calendars.Default;

        Assert.Equal(TimeZoneInfo.Utc, calendar.GetTimeZone());
        var week = calendar.GetWeek();
        Assert.Equal(7, week.Count);
        Assert.All(week.Values, intervals => Assert.Equal(new[] { (TimeSpan.Zero, TimeSpan.FromHours(24)) }, intervals));
    }

    [Fact]
    public void Development_runs_on_the_same_keys_and_the_same_defaults()
    {
        // The Development file lies over the main one, as the host loads them: it adds no key and changes no default.
        var workflow = Load(MainFile, DevelopmentFile).GetSection(WorkflowOptions.SectionName);
        var keys = workflow.AsEnumerable(makePathsRelative: true)
            .Select(setting => setting.Key)
            .Where(key => key.Length > 0 && !workflow.GetSection(key).GetChildren().Any());

        Assert.Equal(DefaultsOfThePlan.Keys.Order(StringComparer.Ordinal), keys.Order(StringComparer.Ordinal));
        Assert.Equal(JsonSerializer.Serialize(new WorkflowOptions()), JsonSerializer.Serialize(workflow.Get<WorkflowOptions>()));
    }

    [Fact]
    public void No_settings_file_of_the_service_registers_a_client()
    {
        var files = Directory.GetFiles(AppContext.BaseDirectory, "appsettings*.json").Select(Path.GetFileName).ToList();

        Assert.Contains(MainFile, files);
        Assert.Contains(DevelopmentFile, files);
        Assert.All(files, file =>
        {
            // Which system may send commands, and which one is the source of people, is decided where the service is
            // deployed, beside the Kafka ACL of that system (docs/WORKFLOW-PLAN.md §6.7).
            var workflow = Load(file!).GetSection(WorkflowOptions.SectionName);
            Assert.Empty(workflow.GetSection(nameof(WorkflowOptions.Clients)).GetChildren());
            Assert.True(string.IsNullOrEmpty(workflow[$"{nameof(WorkflowOptions.Directory)}:{nameof(WorkflowDirectoryOptions.PersonSource)}"]));
        });
    }

    [Fact]
    public void The_host_carries_the_names_of_the_plan()
    {
        Assert.Equal("workflow-api", Shipped["Kafka:ClientId"]);
        Assert.Equal("workflow-service", Shipped["Kafka:ConsumerGroupId"]);
        // Present and empty: every environment but Development sets it from a secret.
        Assert.Equal(string.Empty, Shipped.GetConnectionString(DependencyInjection.ConnectionStringName));
        Assert.Equal("WorkflowDb", DependencyInjection.ConnectionStringName);
    }

    [Fact]
    public void Development_points_at_the_local_stack_as_the_workflow_user()
    {
        Assert.StartsWith("User Id=WORKFLOW;", Development.GetConnectionString(DependencyInjection.ConnectionStringName), StringComparison.Ordinal);
        Assert.Equal("localhost:9092", Development["Kafka:BootstrapServers"]);
        Assert.Equal("workflow-api", Development["Kafka:ClientId"]);
        Assert.Equal("workflow-service", Development["Kafka:ConsumerGroupId"]);
    }

    [Fact]
    public void The_service_needs_no_redis_settings()
    {
        // The plan keeps every lease and lock in Oracle; a Redis section would mean a building block that needs one.
        Assert.False(Shipped.GetSection("Redis").Exists());
        Assert.False(Development.GetSection("Redis").Exists());
    }

    /// <summary>The files as one configuration, a later one over the ones before it.</summary>
    private static IConfiguration Load(params string[] files)
    {
        var builder = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory);
        foreach (var file in files)
        {
            builder.AddJsonFile(file, optional: false);
        }

        return builder.Build();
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
