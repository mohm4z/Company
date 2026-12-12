using System.Diagnostics;
using Hangfire;
using Hangfire.Oracle.Core;
using Hangfire.Storage;

namespace BB.Jobs.OracleStorage.Tests.Support;

using OracleStorage = Hangfire.Oracle.Core.OracleStorage;

/// <summary>Hangfire servers with test-friendly intervals, and polling helpers.</summary>
public static class TestServer
{
    public static BackgroundJobServer Start(
        JobStorage storage,
        string? name = null,
        string[]? queues = null,
        int workers = 2,
        Action<BackgroundJobServerOptions>? configure = null)
    {
        var options = new BackgroundJobServerOptions
        {
            ServerName = name ?? "test-" + Guid.NewGuid().ToString("N")[..8],
            Queues = queues ?? new[] { "default" },
            WorkerCount = workers,
            SchedulePollingInterval = TimeSpan.FromSeconds(1),
            HeartbeatInterval = TimeSpan.FromSeconds(1),
            ServerCheckInterval = TimeSpan.FromSeconds(1),
            CancellationCheckInterval = TimeSpan.FromMilliseconds(300),
            ShutdownTimeout = TimeSpan.FromSeconds(15),
            StopTimeout = TimeSpan.FromSeconds(10)
        };
        configure?.Invoke(options);
        return new BackgroundJobServer(options, storage);
    }

    public static string? StateOf(JobStorage storage, string jobId)
    {
        using var connection = storage.GetConnection();
        return connection.GetJobData(jobId)?.State;
    }

    public static void WaitForState(JobStorage storage, string jobId, string state, TimeSpan? timeout = null)
    {
        WaitUntil(
            () => string.Equals(StateOf(storage, jobId), state, StringComparison.Ordinal),
            timeout ?? TimeSpan.FromSeconds(30),
            () => $"Job {jobId} did not reach {state}; it is {StateOf(storage, jobId) ?? "(gone)"}.");
    }

    public static void WaitUntil(Func<bool> condition, TimeSpan timeout, Func<string> message)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > timeout)
            {
                throw new TimeoutException(message());
            }

            Thread.Sleep(100);
        }
    }

    /// <summary>State names of the job, oldest first.</summary>
    public static IReadOnlyList<string> History(OracleStorage storage, string jobId)
    {
        var details = storage.Monitor().JobDetails(jobId);
        return details?.History.Select(x => x.StateName).Reverse().ToList() ?? new List<string>();
    }

    public static IReadOnlyList<Hangfire.Storage.Monitoring.StateHistoryDto> HistoryDetails(OracleStorage storage, string jobId)
    {
        var details = storage.Monitor().JobDetails(jobId);
        return details?.History.AsEnumerable().Reverse().ToList() ?? new List<Hangfire.Storage.Monitoring.StateHistoryDto>();
    }

    public static string NewKey() => Guid.NewGuid().ToString("N");

    public static IStorageConnection Connect(JobStorage storage) => storage.GetConnection();
}
