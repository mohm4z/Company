using Hangfire;
using Hangfire.Oracle.Core;

namespace BB.Jobs.OracleStorage.Tests.Host;

using OracleStorage = Hangfire.Oracle.Core.OracleStorage;

/// <summary>
/// Runs one Hangfire server on an Oracle storage until the process is killed.
/// Arguments: table prefix, server name, queue. The connection string comes from COMPANY_ORACLE_TEST_CONNECTION.
/// </summary>
public static class Program
{
    public const string ConnectionVariable = "COMPANY_ORACLE_TEST_CONNECTION";
    public const string ReadyLine = "HOST-READY";

    public static int Main(string[] args)
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine("Usage: <table prefix> <server name> <queue>");
            return 2;
        }

        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine($"{ConnectionVariable} is not set.");
            return 2;
        }

        KillTestJobs.InHost = true;
        HostConfiguration.ConfigureSerializer();

        using var storage = new OracleStorage(connectionString, HostConfiguration.ShortTimeouts(args[0]));
        using var server = new BackgroundJobServer(
            new BackgroundJobServerOptions
            {
                ServerName = args[1],
                Queues = new[] { args[2] },
                WorkerCount = 1,
                SchedulePollingInterval = TimeSpan.FromSeconds(1),
                HeartbeatInterval = TimeSpan.FromSeconds(1),
                ServerCheckInterval = TimeSpan.FromSeconds(1),
                CancellationCheckInterval = TimeSpan.FromMilliseconds(500)
            },
            storage);

        Console.WriteLine(ReadyLine);
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }
}

/// <summary>Settings shared by the host and the tests that talk to it.</summary>
public static class HostConfiguration
{
    private static readonly object _sync = new();
    private static bool _configured;

    /// <summary>Hangfire 1.8 serializer settings (once per process).</summary>
    public static void ConfigureSerializer()
    {
        lock (_sync)
        {
            if (_configured)
            {
                return;
            }

            GlobalConfiguration.Configuration
                .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                .UseSimpleAssemblyNameTypeSerializer()
                .UseRecommendedSerializerSettings();
            _configured = true;
        }
    }

    /// <summary>Options with timeouts short enough for tests: a lost fetch is visible again after 10 seconds.</summary>
    public static OracleStorageOptions ShortTimeouts(string prefix) => new()
    {
        TablePrefix = prefix,
        QueuePollInterval = TimeSpan.FromMilliseconds(200),
        InvisibilityTimeout = TimeSpan.FromSeconds(10),
        SlidingInvisibilityTimeout = TimeSpan.FromSeconds(3),
        PrepareSchemaIfNecessary = true
    };
}

/// <summary>The job of the "kill a server mid-job" test.</summary>
public static class KillTestJobs
{
    /// <summary>True in the host process: the job never finishes there.</summary>
    public static bool InHost { get; set; }

    /// <summary>Keys of the jobs completed in this process.</summary>
    public static System.Collections.Concurrent.ConcurrentBag<string> Completed { get; } = new();

    public static void Run(string key)
    {
        if (InHost)
        {
            Thread.Sleep(Timeout.Infinite);
        }

        Completed.Add(key);
    }
}
