using BB.Application.Idempotency;
using BB.Application.Jobs;
using BB.Application.Messaging;
using BB.Infrastructure.Health;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Platform.Audit.Client.Capture;
using Workflow.Application;
using Workflow.Application.Configuration;
using Workflow.Infrastructure;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// What <c>AddWorkflowInfrastructure</c> registers, checked on a container built the way the host builds it. Nothing
/// here opens a connection: Oracle and Kafka are named in the settings but never reached.
/// </summary>
public class InfrastructureRegistrationTests
{
    [Fact]
    public void The_settings_are_bound_with_the_defaults_of_the_plan()
    {
        using var provider = Build();

        var options = provider.GetRequiredService<IOptions<WorkflowOptions>>().Value;

        Assert.Equal(64, options.Engine.MaxAutomaticSteps);
        Assert.True(options.Workers.Enabled);
        Assert.Equal("PT30M", options.Jobs.DefaultTimeout);
        Assert.Empty(options.Validate());
        // The application layer takes the settings themselves, with no options wrapper.
        Assert.Same(options, provider.GetRequiredService<WorkflowOptions>());
    }

    [Fact]
    public void A_setting_from_configuration_replaces_its_default()
    {
        using var provider = Build(("Workflow:Workers:Enabled", "false"), ("Workflow:Jobs:DefaultTimeout", "PT1H"));

        var options = provider.GetRequiredService<WorkflowOptions>();

        Assert.False(options.Workers.Enabled);
        Assert.Equal(TimeSpan.FromHours(1), options.Jobs.GetDefaultTimeout());
        Assert.Equal(50, options.Workers.TimerBatch);
    }

    [Fact]
    public void A_wrong_setting_stops_the_start_and_names_its_key()
    {
        using var provider = Build(("Workflow:Workers:TimerBatch", "0"), ("Workflow:Messages:KeepFor", "a week"));

        // What the host runs before it accepts a request (ValidateOnStart).
        var exception = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains(exception.Failures, failure => failure.StartsWith("Workflow:Workers:TimerBatch ", StringComparison.Ordinal));
        Assert.Contains(exception.Failures, failure => failure.StartsWith("Workflow:Messages:KeepFor ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Workflow:Workers:TimerBatch", "fifty")]
    [InlineData("Workflow:Engine:MaxTreeDepth", "2.5")]
    [InlineData("Workflow:Retention:HistoryDays", "")]
    [InlineData("Workflow:Workers:Enabled", "yes")]
    public void A_value_that_is_not_a_number_or_a_flag_stops_the_start_and_names_its_key(string key, string value)
    {
        using var provider = Build((key, value));

        // Such a value never reaches the options: reading the settings fails, in the same check at start.
        var exception = Assert.ThrowsAny<Exception>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains($"'{key}'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_settings_pass_the_check_at_start()
    {
        using var provider = Build();

        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    [Fact]
    public void The_clients_and_the_week_of_a_deployment_are_read_from_its_settings()
    {
        // The form of environment variables: Workflow__Clients__buying__MayActForPeople, ...__Week__Sunday__0.
        using var provider = Build(
            ("Workflow:Clients:buying:MayActForPeople", "true"),
            ("Workflow:Clients:people:MayWriteDirectory", "true"),
            ("Workflow:Directory:PersonSource", "people"),
            ("Workflow:Calendars:Default:Week:Sunday:0", "08:00-12:00"),
            ("Workflow:Calendars:Default:Week:Sunday:1", "13:00-16:00"),
            ("Workflow:Calendars:Default:Week:Monday:0", "08:00-16:00"));

        provider.GetRequiredService<IStartupValidator>().Validate();
        var options = provider.GetRequiredService<WorkflowOptions>();

        Assert.Equal(new[] { "buying", "people" }, options.Clients.Keys.Order(StringComparer.Ordinal));
        Assert.True(options.Clients["buying"].MayActForPeople);
        Assert.False(options.Clients["buying"].MayWriteDirectory);
        Assert.True(options.Clients["people"].MayWriteDirectory);
        Assert.Equal("people", options.Directory.PersonSource);
        var week = options.Calendars.Default.GetWeek();
        Assert.Equal(
            new[] { (TimeSpan.FromHours(8), TimeSpan.FromHours(12)), (TimeSpan.FromHours(13), TimeSpan.FromHours(16)) },
            week[DayOfWeek.Sunday]);
        Assert.Equal(new[] { (TimeSpan.FromHours(8), TimeSpan.FromHours(16)) }, week[DayOfWeek.Monday]);
        Assert.Empty(week[DayOfWeek.Friday]);
    }

    [Theory]
    // The binder leaves such an entry out without a word: the client would not be registered, and the week would
    // count as every day, all day.
    [InlineData("Workflow:Clients:buying:MayActForPeople", "yes", "Workflow:Clients:buying:MayActForPeople")]
    [InlineData("Workflow:Clients:buying:MayActForEveryone", "true", "Workflow:Clients:buying:MayActForEveryone")]
    [InlineData("Workflow:Clients:buying", "true", "Workflow:Clients:buying")]
    [InlineData("Workflow:Calendars:Default:Week:Sunday", "08:00-16:00", "Workflow:Calendars:Default:Week:Sunday")]
    [InlineData("Workflow:Calendars:Default:Week:Sunday:0:From", "08:00", "Workflow:Calendars:Default:Week:Sunday:0")]
    public void An_entry_that_cannot_be_read_stops_the_start_and_names_its_key(string key, string value, string reported)
    {
        using var provider = Build((key, value));

        var exception = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        var failure = Assert.Single(exception.Failures);
        Assert.StartsWith(reported + " ", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void A_day_with_an_empty_list_is_a_day_off_like_a_day_that_is_not_named()
    {
        using var provider = Build(
            ("Workflow:Calendars:Default:Week:Sunday:0", "08:00-16:00"),
            // What "Friday": [] is in a settings file.
            ("Workflow:Calendars:Default:Week:Friday", ""));

        provider.GetRequiredService<IStartupValidator>().Validate();
        var week = provider.GetRequiredService<WorkflowOptions>().Calendars.Default.GetWeek();

        Assert.Single(week[DayOfWeek.Sunday]);
        Assert.Empty(week[DayOfWeek.Friday]);
    }

    [Fact]
    public void Readiness_waits_for_the_database_and_for_the_schema()
    {
        using var provider = Build();

        var ready = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Where(check => check.Tags.Contains(PlatformHealth.ReadinessTag))
            .Select(check => check.Name);

        // GET /health/ready runs the checks with this tag: the platform's connection check and the plan's schema check (§6.7).
        Assert.Equal(new[] { "database", "schema" }, ready.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Time_is_the_system_clock_until_a_test_replaces_it()
    {
        using var provider = Build();

        Assert.Same(TimeProvider.System, provider.GetRequiredService<TimeProvider>());
    }

    [Fact]
    public void The_platform_services_are_registered_on_the_workflow_database()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();

        Assert.NotNull(provider.GetRequiredService<IJobLock>());
        Assert.NotNull(provider.GetRequiredService<IIdempotencyStore>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOutbox>());
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        Assert.Contains("Oracle", db.Database.ProviderName, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_entries_are_added_before_the_outbox_looks_for_new_rows()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();

        var interceptors = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()!.Interceptors!.ToList();

        // The audit interceptor writes outbox rows; the outbox interceptor, which wakes the publisher, must see them.
        Assert.Equal(
            new[] { typeof(AuditSaveChangesInterceptor), typeof(OutboxSaveChangesInterceptor) },
            interceptors.Select(interceptor => interceptor.GetType()));
    }

    [Fact]
    public void A_missing_connection_string_is_refused_at_registration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Kafka:BootstrapServers"] = "localhost:9092" })
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddWorkflowInfrastructure(configuration));

        Assert.Contains("WorkflowDb", exception.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider Build(params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>
        {
            // Never opened: the registration needs the two values, not the servers behind them.
            ["ConnectionStrings:WorkflowDb"] = "User Id=WORKFLOW;Password=never-used;Data Source=localhost:1521/FREEPDB1",
            ["Kafka:BootstrapServers"] = "localhost:9092",
        };
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkflowApplication();
        services.AddWorkflowInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        return services.BuildServiceProvider(validateScopes: true);
    }
}
