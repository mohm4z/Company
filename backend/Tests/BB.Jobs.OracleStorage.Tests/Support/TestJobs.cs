using System.Collections.Concurrent;
using System.Globalization;
using Hangfire;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.OracleStorage.Tests.Support;

/// <summary>
/// Jobs the end-to-end tests run. Each call records into <see cref="Log"/> under the test's own key.
/// </summary>
public static class TestJobs
{
    public static ConcurrentDictionary<string, ConcurrentQueue<string>> Log { get; } = new(StringComparer.Ordinal);

    public static IReadOnlyList<string> Entries(string key) =>
        Log.TryGetValue(key, out var entries) ? entries.ToArray() : Array.Empty<string>();

    public static int CountOf(string key, string value) => Entries(key).Count(x => x == value);

    public static void Add(string key, string value) => Log.GetOrAdd(key, _ => new ConcurrentQueue<string>()).Enqueue(value);

    public static void Record(string key, string value) => Add(key, value);

    /// <summary>Records the id of the running job.</summary>
    public static void RecordJobId(string key, PerformContext context) => Add(key, context.BackgroundJob.Id);

    [AutomaticRetry(Attempts = 0)]
    public static void Fail(string key)
    {
        Add(key, "fail");
        throw new InvalidOperationException("Failing on purpose.");
    }

    /// <summary>Fails the first <paramref name="failures"/> times, retried after one second each time.</summary>
    [AutomaticRetry(Attempts = 3, DelaysInSeconds = new[] { 1, 1, 1 })]
    public static void FailTimes(string key, int failures)
    {
        Add(key, "attempt");
        if (CountOf(key, "attempt") <= failures)
        {
            throw new InvalidOperationException("Failing on purpose.");
        }

        Add(key, "done");
    }

    /// <summary>Fails the first time only, without automatic retries (for Requeue).</summary>
    [AutomaticRetry(Attempts = 0)]
    public static void FailOnce(string key)
    {
        Add(key, "attempt");
        if (CountOf(key, "attempt") == 1)
        {
            throw new InvalidOperationException("Failing on purpose.");
        }

        Add(key, "done");
    }

    /// <summary>Runs for up to <paramref name="seconds"/>, recording "canceled" when the token fires.</summary>
    [AutomaticRetry(Attempts = 0)]
    public static void Cancellable(string key, int seconds, IJobCancellationToken token)
    {
        Add(key, "started");
        var until = DateTime.UtcNow.AddSeconds(seconds);
        try
        {
            while (DateTime.UtcNow < until)
            {
                token.ThrowIfCancellationRequested();
                Thread.Sleep(100);
            }
        }
        catch (OperationCanceledException)
        {
            Add(key, "canceled");
            throw;
        }

        Add(key, "finished");
    }

    /// <summary>
    /// The first run waits (up to a minute) for its token and records "canceled"; later runs finish at once.
    /// </summary>
    [AutomaticRetry(Attempts = 0)]
    public static void CancellableOnce(string key, IJobCancellationToken token)
    {
        Add(key, "started");
        if (CountOf(key, "started") > 1)
        {
            Add(key, "finished");
            return;
        }

        Cancellable(key + ":first", 60, token);
        Add(key, "finished-first");
    }

    /// <summary>Sleeps, recording start and end with the job id.</summary>
    public static void Sleep(string key, int milliseconds, PerformContext context)
    {
        Add(key, "start:" + context.BackgroundJob.Id);
        Thread.Sleep(milliseconds);
        Add(key, "end:" + context.BackgroundJob.Id);
    }

    /// <summary>Never runs twice at the same time (DisableConcurrentExecution takes a distributed lock).</summary>
    [DisableConcurrentExecution(60)]
    public static void Exclusive(string key)
    {
        Add(key, "start:" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
        Thread.Sleep(300);
        Add(key, "end:" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Records the job parameters the job sees.</summary>
    public static void ReadParameters(string key, PerformContext context)
    {
        Add(key, "tenant=" + context.GetJobParameter<string>("tenant"));
        Add(key, "label=" + context.GetJobParameter<string>("label"));
    }

    /// <summary>Records its argument (large and Unicode arguments).</summary>
    public static void Echo(string key, string value) => Add(key, value);

    [RecordStates]
    public static void Filtered(string key) => Add(key, "ran");
}

/// <summary>A custom state filter: records elections and writes a hash in the same transaction as the state.</summary>
public sealed class RecordStatesAttribute : JobFilterAttribute, IElectStateFilter, IApplyStateFilter
{
    public static ConcurrentDictionary<string, ConcurrentQueue<string>> Seen { get; } = new(StringComparer.Ordinal);

    public void OnStateElection(ElectStateContext context)
    {
        Seen.GetOrAdd(context.BackgroundJob.Id, _ => new ConcurrentQueue<string>()).Enqueue("elect:" + context.CandidateState.Name);
    }

    public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        Seen.GetOrAdd(context.BackgroundJob.Id, _ => new ConcurrentQueue<string>()).Enqueue("applied:" + context.NewState.Name);
        transaction.SetRangeInHash(
            "test-filter:" + context.BackgroundJob.Id,
            new[] { new KeyValuePair<string, string>("last", context.NewState.Name) });
    }

    public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        Seen.GetOrAdd(context.BackgroundJob.Id, _ => new ConcurrentQueue<string>()).Enqueue("unapplied:" + context.OldStateName);
    }
}

/// <summary>Client filter that adds job parameters while the job is created (Transaction.SetJobParameter path).</summary>
public sealed class TenantClientFilter : Hangfire.Client.IClientFilter
{
    public void OnCreating(Hangfire.Client.CreatingContext context)
    {
        context.SetJobParameter("tenant", "t-42");
    }

    public void OnCreated(Hangfire.Client.CreatedContext context)
    {
    }
}

/// <summary>States the tests set directly (Hangfire's ProcessingState constructor is internal).</summary>
public static class TestStates
{
    public static IState Processing(string serverId, string workerId = "worker-1") => new RawState(
        ProcessingState.StateName,
        new Dictionary<string, string>
        {
            ["StartedAt"] = JobHelper.SerializeDateTime(DateTime.UtcNow),
            ["ServerId"] = serverId,
            ["WorkerId"] = workerId
        });

    private sealed class RawState : IState
    {
        private readonly Dictionary<string, string> _data;

        public RawState(string name, Dictionary<string, string> data)
        {
            Name = name;
            _data = data;
        }

        public string Name { get; }

        public string? Reason => null;

        public bool IsFinal => false;

        public bool IgnoreJobLoadException => false;

        public Dictionary<string, string> SerializeData() => _data;
    }
}

/// <summary>Typed access to the 1.8 storage API.</summary>
public static class StorageApi
{
    public static Hangfire.Storage.JobStorageMonitor Monitor(this JobStorage storage) =>
        (Hangfire.Storage.JobStorageMonitor)storage.GetMonitoringApi();

    public static JobStorageConnection Connection(this JobStorage storage) => (JobStorageConnection)storage.GetConnection();
}
