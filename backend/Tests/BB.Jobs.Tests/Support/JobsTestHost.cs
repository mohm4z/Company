using BB.Jobs.Definitions;
using BB.Jobs.History;
using BB.Jobs.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Oracle.EntityFrameworkCore.Infrastructure;
using Xunit.Abstractions;

namespace BB.Jobs.Tests.Support;

/// <summary>
/// A worker of the test service <c>test</c> on the scratch Oracle user, as a <c>&lt;Service&gt;.Worker</c> would be
/// (<c>AddPlatformJobs</c>, a DbContext with the BB.Jobs tables and JOB_LOCK), on its own table prefix and with fast
/// polling. Disposing it stops the worker and drops every object of the prefix.
/// </summary>
public sealed class JobsTestHost : IAsyncDisposable
{
    public const string ServiceName = "test";

    private readonly ITestOutputHelper? _output;
    private readonly bool _ownsPrefix;
    private bool _started;

    private JobsTestHost(IHost host, string prefix, CapturingLoggerProvider logs, ITestOutputHelper? output, bool ownsPrefix)
    {
        Host = host;
        Prefix = prefix;
        Logs = logs;
        _output = output;
        _ownsPrefix = ownsPrefix;
    }

    public IHost Host { get; }

    public string Prefix { get; }

    public CapturingLoggerProvider Logs { get; }

    public IServiceProvider Services => Host.Services;

    public JobRecorder Recorder => Services.GetRequiredService<JobRecorder>();

    /// <param name="configure">The test definitions.</param>
    /// <param name="settings">Extra configuration (keys under <c>Jobs:</c>, ...).</param>
    /// <param name="migrate">Create the Hangfire objects and the BB.Jobs tables first.</param>
    /// <param name="start">Start the worker (the Hangfire server, the registrar, the sampler).</param>
    /// <param name="output">Receives the worker's log (Information and above, and BB.Jobs' Debug lines) when the host is disposed.</param>
    /// <param name="sharedPrefix">Another host's prefix: this host is a second replica on the same tables, which it does not drop.</param>
    public static async Task<JobsTestHost> CreateAsync(
        Action<JobsBuilder> configure,
        Dictionary<string, string?>? settings = null,
        bool migrate = true,
        bool start = true,
        ITestOutputHelper? output = null,
        string? sharedPrefix = null)
    {
        var prefix = sharedPrefix ?? OracleJobsDatabase.NewPrefix();
        var logs = new CapturingLoggerProvider();
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Production" });

        var values = Settings();
        foreach (var (key, value) in settings ?? [])
        {
            values[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(values);
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddProvider(logs);

        AddTestWorker(builder, prefix, configure);

        var host = builder.Build();
        var testHost = new JobsTestHost(host, prefix, logs, output, ownsPrefix: sharedPrefix is null);
        try
        {
            if (migrate)
            {
                await testHost.MigrateAsync();
            }

            if (start)
            {
                await testHost.StartAsync();
            }
        }
        catch
        {
            await testHost.DisposeAsync();
            throw;
        }

        return testHost;
    }

    /// <summary>The configuration of every test worker: the scratch user, fast polling, progress written at once.</summary>
    public static Dictionary<string, string?> Settings() => new()
    {
        ["ConnectionStrings:TestDb"] = OracleJobsDatabase.ConnectionString,
        ["Jobs:Storage:QueuePollInterval"] = "00:00:00.200",
        ["Jobs:Storage:MaxPoolSize"] = "10",
        ["Jobs:Server:WorkerCount"] = "4",
        ["Jobs:Server:SchedulePollingInterval"] = "00:00:01",
        ["Jobs:Server:CancellationCheckInterval"] = "00:00:01",
        ["Jobs:Server:StopTimeout"] = "00:00:03",
        ["Jobs:Server:ShutdownTimeout"] = "00:00:10",
        ["Jobs:Server:StatisticsInterval"] = "00:00:01",
        ["Jobs:Server:RegistrationRetryDelay"] = "00:00:02",
        ["Jobs:History:ProgressInterval"] = "00:00:00",
    };

    /// <summary>The test service's DbContext on the prefix, the recorder and <c>AddPlatformJobs</c>.</summary>
    public static void AddTestWorker(IHostApplicationBuilder builder, string prefix, Action<JobsBuilder> configure)
    {
        builder.Services.AddSingleton<JobRecorder>();
        builder.Services.AddSingleton(new TestTablePrefix(prefix));
        builder.Services.AddSingleton(sp => new TestLockNames(
            PlatformJobs.LockNames(ServiceName, sp.GetRequiredService<JobDefinitionRegistry>().Definitions)));
        builder.Services.AddDbContext<TestJobsDbContext>(options => options
            .UseOracle(OracleJobsDatabase.ConnectionString, oracle => oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23))
            .ReplaceService<IModelCacheKeyFactory, TestJobsDbContext.ModelCacheKeys>());

        builder.AddPlatformJobs<TestJobsDbContext>(ServiceName, configure);
        builder.Services.PostConfigure<JobsOptions>(options => options.Storage.TablePrefix = prefix);
    }

    /// <summary>The Hangfire objects and the test context's tables of a prefix.</summary>
    public static async Task MigrateAsync(IServiceProvider services)
    {
        await services.MigrateJobStorageAsync(CancellationToken.None);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestJobsDbContext>();
        await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
    }

    /// <summary>What <c>--migrate</c> does for a worker: the HF_ objects, then (EF migrations in a service) the JOB_* tables.</summary>
    public Task MigrateAsync() => MigrateAsync(Services);

    public async Task StartAsync()
    {
        await Host.StartAsync();
        _started = true;
    }

    /// <summary>A DbContext on the test's tables, for arranging and checking rows.</summary>
    public async Task<T> WithDbAsync<T>(Func<TestJobsDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TestJobsDbContext>());
    }

    public Task<JobRun?> RunAsync(string runId) =>
        WithDbAsync(db => db.Set<JobRun>().AsNoTracking().SingleOrDefaultAsync(r => r.RunId == runId));

    public Task<List<JobRun>> RunsAsync(string definitionId) =>
        WithDbAsync(db => db.Set<JobRun>().AsNoTracking().Where(r => r.DefinitionId == definitionId).OrderBy(r => r.CreatedAtUtc).ToListAsync());

    public Task<List<JobRunEvent>> EventsAsync(string runId) =>
        WithDbAsync(db => db.Set<JobRunEvent>().AsNoTracking().Where(e => e.RunId == runId).OrderBy(e => e.Id).ToListAsync());

    /// <summary>Waits until the run is in <paramref name="state"/>, and returns it.</summary>
    public async Task<JobRun> WaitForRunAsync(string runId, JobRunState state, TimeSpan? timeout = null)
    {
        JobRun? run = null;
        await Eventually.WaitAsync(
            async () => (run = await RunAsync(runId))?.State == state,
            timeout,
            () => $"run {runId} to be {state} (it is {run?.State.ToString() ?? "not recorded"})");
        return run!;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_started)
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await Host.StopAsync(stop.Token);
            }
        }
        finally
        {
            Host.Dispose();
            HangfireLogs.Reset();
            if (_ownsPrefix)
            {
                OracleJobsDatabase.Drop(Prefix);
            }

            WriteLog();
        }
    }

    private void WriteLog()
    {
        if (_output is null)
        {
            return;
        }

        foreach (var entry in Logs.Entries.Where(e => e.Level >= LogLevel.Information || (e.Level == LogLevel.Debug && e.Category.StartsWith("BB.Jobs", StringComparison.Ordinal))))
        {
            _output.WriteLine($"{entry.Level,-11} {entry.Category}: {entry.Message}{(entry.Exception is null ? string.Empty : " | " + entry.Exception)}");
        }
    }
}

/// <summary>
/// Hangfire keeps its log provider in a static: after a test host is disposed it still points at that host's disposed
/// logger factory, and anything that asks Hangfire for a logger (an <c>AutomaticRetryAttribute</c>, the next host's
/// startup) throws <see cref="ObjectDisposedException"/>. Disposing a host resets it (a worker has one host, so only
/// tests need this).
/// </summary>
public static class HangfireLogs
{
    public static void Reset() => Hangfire.Logging.LogProvider.SetCurrentLogProvider(null);
}

/// <summary>Polls a condition with a deadline.</summary>
public static class Eventually
{
    public static async Task WaitAsync(Func<Task<bool>> condition, TimeSpan? timeout = null, Func<string>? waitingFor = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (true)
        {
            if (await condition())
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {waitingFor?.Invoke() ?? "the condition"}.");
            }

            await Task.Delay(200);
        }
    }

    public static Task WaitAsync(Func<bool> condition, TimeSpan? timeout = null, Func<string>? waitingFor = null) =>
        WaitAsync(() => Task.FromResult(condition()), timeout, waitingFor);
}
