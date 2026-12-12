using System.Diagnostics.Metrics;
using BB.Infrastructure.Health;
using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Hosting;
using BB.Jobs.Metrics;
using BB.Jobs.Scheduling;
using BB.Jobs.Tests.Support;
using Hangfire;
using Hangfire.Common;
using Hangfire.Logging;
using Hangfire.Oracle.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Jobs.Tests;

/// <summary>What <c>AddPlatformJobs</c> wires, without a database: §4 storage values, Hangfire through DI, options checks, metrics.</summary>
public sealed class HostingTests : IDisposable
{
    private const string ConnectionString = "User Id=sales;Password=x;Data Source=localhost:1521/FREEPDB1";

    [Fact]
    public void The_storage_uses_the_section_4_values_its_own_pool_and_the_schema_owner()
    {
        using var host = Build();

        var storage = Assert.IsType<OracleStorage>(host.Services.GetRequiredService<JobStorage>());

        Assert.Equal("SALES", storage.Options.SchemaName);
        Assert.Equal("HF_", storage.Options.TablePrefix);
        Assert.False(storage.Options.PrepareSchemaIfNecessary);
        Assert.Equal(TimeSpan.FromMinutes(5), storage.Options.InvisibilityTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), storage.Options.SlidingInvisibilityTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), storage.Options.DistributedLockTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), storage.Options.QueuePollInterval);
        Assert.Equal(TimeSpan.FromDays(7), storage.JobExpirationTimeout);
        Assert.Contains("Min Pool Size=1", storage.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Max Pool Size=20", storage.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Connection Lifetime=120", storage.ConnectionString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Configuration_names_the_connection_string_schema_and_pool()
    {
        using var host = Build(new()
        {
            ["ConnectionStrings:OtherDb"] = "User Id=other;Password=x;Data Source=db;Max Pool Size=99",
            ["Jobs:Storage:ConnectionStringName"] = "OtherDb",
            ["Jobs:Storage:SchemaName"] = "sales",
            ["Jobs:Storage:MaxPoolSize"] = "7",
        });

        var storage = (OracleStorage)host.Services.GetRequiredService<JobStorage>();

        Assert.Equal("SALES", storage.Options.SchemaName);
        Assert.Contains("Data Source=db", storage.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Max Pool Size=7", storage.ConnectionString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_missing_connection_string_is_named()
    {
        using var host = Build(new() { ["ConnectionStrings:TestDb"] = null });

        var exception = Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<JobStorage>());

        Assert.Contains("'TestDb' is not configured", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Hangfire_runs_on_the_hosts_filters_and_logs_through_ILogger()
    {
        var logs = new CapturingLoggerProvider();
        using var host = Build(logs: logs);

        host.Services.GetRequiredService<IGlobalConfiguration>();
        var filters = host.Services.GetRequiredService<IJobFilterProvider>();

        LogProvider.GetLogger("BB.Jobs.Tests.Bridge").Log(Hangfire.Logging.LogLevel.Warn, () => "bridged to ILogger");
        Assert.Contains(logs.Entries, e => e.Category == "BB.Jobs.Tests.Bridge" && e.Message == "bridged to ILogger");
        Assert.IsType<PlatformJobFilterProvider>(filters);
        var instances = filters.GetFilters(DispatcherJob.Create("test.a.one", "{}", "default")).Select(f => f.Instance).ToList();
        Assert.Contains(instances, f => f is DefinitionRetryFilter);
        Assert.Contains(instances, f => f is JobRunCreationFilter);
        Assert.IsType<JobHistoryStateFilter>(instances[^1]);
        Assert.DoesNotContain(instances, f => f is AutomaticRetryAttribute);
        Assert.Contains(instances, f => f is ContinuationsSupportAttribute);
    }

    [Fact]
    public void The_worker_gets_its_services_readiness_and_shutdown_time()
    {
        using var host = Build();

        using (var scope = host.Services.CreateScope())
        {
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<JobDispatcher>());
        }

        Assert.IsType<JobScheduler>(host.Services.GetRequiredService<IJobScheduler>());
        Assert.Contains(host.Services.GetServices<IHostedService>(), s => s is RecurringJobRegistrar);
        Assert.True(host.Services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout >= TimeSpan.FromSeconds(35));
        var readiness = Assert.Single(
            host.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations,
            r => r.Name == "jobs-storage");
        Assert.Contains(PlatformHealth.ReadinessTag, readiness.Tags);
        Assert.True(host.Services.GetRequiredService<Definitions.JobDefinitionRegistry>().TryGet("test.jobs.history-purge", out var purge));
        Assert.Equal("30 2 * * *", purge.Cron);
    }

    [Fact]
    public async Task Storage_options_the_provider_refuses_stop_the_worker_at_start()
    {
        using var host = Build(new()
        {
            ["Jobs:Storage:InvisibilityTimeout"] = "00:01:00",
            ["Jobs:Storage:SlidingInvisibilityTimeout"] = "00:01:00",
            ["Jobs:Server:WorkerCount"] = "0",
        });

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains(exception.Failures, f => f.Contains("SlidingInvisibilityTimeout", StringComparison.Ordinal));
        Assert.Contains(exception.Failures, f => f.Contains("WorkerCount", StringComparison.Ordinal));
    }

    [Fact]
    public void The_plan_defaults_pass_the_checks()
    {
        Assert.True(new JobsOptionsValidator().Validate(null, new JobsOptions()).Succeeded);
    }

    [Fact]
    public void A_broken_definition_stops_the_registration()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });

        var exception = Assert.Throws<InvalidOperationException>(() => builder.AddPlatformJobs<EmptyDbContext>(
            "test", jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work("other.a.one"))));

        Assert.Contains("must start with the service name 'test.'", exception.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => builder.AddPlatformJobs<EmptyDbContext>("Sales"));
    }

    [Fact]
    public void Runs_and_statistics_are_measured_per_service()
    {
        var measurements = new List<(string Name, double Value, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == JobsMetrics.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((i, v, tags, _) => measurements.Add((i.Name, v, Tags(tags))));
        listener.SetMeasurementEventCallback<double>((i, v, tags, _) => measurements.Add((i.Name, v, Tags(tags))));
        listener.Start();

        JobsMetrics.RecordRun("metrics-test", "metrics-test.a.one", JobsMetrics.Outcomes.Skipped, TimeSpan.FromSeconds(2));
        JobsMetrics.RecordStatistics("metrics-test", queued: 4, failed: 1, servers: 2);
        listener.RecordObservableInstruments();

        var run = Assert.Single(measurements, m => m.Name == "company.jobs.runs" && Equals(m.Tags["service"], "metrics-test"));
        Assert.Equal("skipped", run.Tags["outcome"]);
        Assert.Equal("metrics-test.a.one", run.Tags["definition"]);
        Assert.Equal(2, Assert.Single(measurements, m => m.Name == "company.jobs.run.duration" && Equals(m.Tags["service"], "metrics-test")).Value);
        Assert.Equal(4, Assert.Single(measurements, m => m.Name == "company.jobs.queued" && Equals(m.Tags["service"], "metrics-test")).Value);
        Assert.Equal(1, Assert.Single(measurements, m => m.Name == "company.jobs.failed.current" && Equals(m.Tags["service"], "metrics-test")).Value);
        Assert.Equal(2, Assert.Single(measurements, m => m.Name == "company.jobs.servers" && Equals(m.Tags["service"], "metrics-test")).Value);
    }

    private static Dictionary<string, object?> Tags(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            result[tag.Key] = tag.Value;
        }

        return result;
    }

    public void Dispose() => HangfireLogs.Reset();

    private static IHost Build(Dictionary<string, string?>? settings = null, CapturingLoggerProvider? logs = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Production" });
        var values = new Dictionary<string, string?> { ["ConnectionStrings:TestDb"] = ConnectionString };
        foreach (var (key, value) in settings ?? [])
        {
            values[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddLogging();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.AddPlatformJobs<EmptyDbContext>("test", jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work("test.a.one")));
        return builder.Build();
    }

    private sealed class EmptyDbContext(DbContextOptions<EmptyDbContext> options) : DbContext(options);
}
