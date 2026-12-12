using BB.Jobs.OracleStorage.Tests.Support;
using Hangfire;
using Hangfire.Client;
using Hangfire.Common;
using Hangfire.Oracle.Core.BackgroundProcesses;
using Hangfire.States;

namespace BB.Jobs.OracleStorage.Tests.EndToEnd;

/// <summary>E2E scenario 3: queues and their order, job parameters, a custom state filter, expiration, large and Arabic arguments.</summary>
public sealed class Scenario3QueuesParametersTests
{
    private const string Arabic = "فاتورة رقم ١٢٣ — عميل: شركة الرياض للتجارة";

    [OracleFact]
    public void A_server_takes_its_queues_in_order_and_ignores_other_queues()
    {
        using var scratch = new ScratchStorage();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();

        var low = client.Enqueue("low", () => TestJobs.Record(key, "low"));
        var normal = client.Enqueue("default", () => TestJobs.Record(key, "default"));
        var critical = client.Enqueue("critical", () => TestJobs.Record(key, "critical"));
        var other = client.Enqueue("other", () => TestJobs.Record(key, "other"));

        using (TestServer.Start(scratch.Storage, queues: new[] { "critical", "default", "low" }, workers: 1))
        {
            TestServer.WaitForState(scratch.Storage, low, SucceededState.StateName);
            Thread.Sleep(1000);
        }

        Assert.Equal(new[] { "critical", "default", "low" }, TestJobs.Entries(key));
        Assert.Equal(EnqueuedState.StateName, TestServer.StateOf(scratch.Storage, other));
        Assert.Equal(1, scratch.Storage.Monitor().EnqueuedCount("other"));
        using var connection = scratch.Storage.GetConnection();
        Assert.Equal("critical", connection.GetJobData(critical)!.Job.Queue);
        Assert.Equal(SucceededState.StateName, TestServer.StateOf(scratch.Storage, normal));
    }

    [OracleFact]
    public void Job_parameters_set_at_creation_and_later_reach_the_job()
    {
        using var scratch = new ScratchStorage();
        var filters = new JobFilterCollection();
        filters.Add(new TenantClientFilter());
        var client = new BackgroundJobClient(scratch.Storage, filters);
        var key = TestServer.NewKey();

        var id = client.Create(() => TestJobs.ReadParameters(key, null!), new ScheduledState(TimeSpan.FromSeconds(2)));
        using (var connection = scratch.Storage.GetConnection())
        {
            Assert.Equal("\"t-42\"", connection.GetJobParameter(id, "tenant"));
            connection.SetJobParameter(id, "label", SerializationHelper.Serialize(Arabic));
        }

        using (TestServer.Start(scratch.Storage))
        {
            TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName);
        }

        Assert.Equal(new[] { "tenant=t-42", "label=" + Arabic }, TestJobs.Entries(key));
        Assert.Equal(Arabic, SerializationHelper.Deserialize<string>(scratch.Storage.Monitor().JobDetails(id)!.Properties["label"]));
    }

    [OracleFact]
    public void A_custom_state_filter_sees_every_state_and_writes_in_the_state_transaction()
    {
        using var scratch = new ScratchStorage();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var id = client.Enqueue(() => TestJobs.Filtered(key));

        using (TestServer.Start(scratch.Storage))
        {
            TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName);
        }

        var seen = RecordStatesAttribute.Seen[id].ToArray();
        Assert.Equal(
            new[] { "applied:Enqueued", "applied:Processing", "applied:Succeeded" },
            seen.Where(x => x.StartsWith("applied:", StringComparison.Ordinal)));
        Assert.Contains("elect:Processing", seen);
        Assert.Contains("unapplied:Processing", seen);
        Assert.True(Array.IndexOf(seen, "elect:Succeeded") < Array.IndexOf(seen, "applied:Succeeded"));
        using var connection = scratch.Storage.Connection();
        Assert.Equal(SucceededState.StateName, connection.GetValueFromHash("test-filter:" + id, "last"));
    }

    [OracleFact]
    public void Finished_jobs_expire_and_are_removed_by_the_expiration_manager()
    {
        using var scratch = new ScratchStorage();
        scratch.Storage.JobExpirationTimeout = TimeSpan.FromSeconds(2);
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var succeeded = client.Enqueue(() => TestJobs.Record(key, "ok"));
        var deleted = client.Schedule(() => TestJobs.Record(key, "never"), TimeSpan.FromHours(1));
        client.Delete(deleted);
        var failed = client.Enqueue(() => TestJobs.Fail(key));

        using (TestServer.Start(scratch.Storage))
        {
            TestServer.WaitForState(scratch.Storage, succeeded, SucceededState.StateName);
            TestServer.WaitForState(scratch.Storage, failed, FailedState.StateName);
        }

        var details = scratch.Storage.Monitor().JobDetails(succeeded)!;
        Assert.NotNull(details.ExpireAt);
        Assert.Null(scratch.Storage.Monitor().JobDetails(failed)!.ExpireAt);

        Thread.Sleep(TimeSpan.FromSeconds(3));
        new ExpiredRecordsCleanupProcess(scratch.Storage, TimeSpan.FromMinutes(30), 100).RunOnce(CancellationToken.None);

        using var connection = scratch.Storage.GetConnection();
        Assert.Null(connection.GetJobData(succeeded));
        Assert.Null(connection.GetJobData(deleted));
        Assert.NotNull(connection.GetJobData(failed));
        Assert.Equal(0, OracleTestDatabase.Count(scratch.Prefix, "JOB_STATE", "JOB_ID IN (:pA, :pB)", new { pA = long.Parse(succeeded), pB = long.Parse(deleted) }));
    }

    [OracleFact]
    public void Large_and_Arabic_arguments_reach_the_job_unchanged()
    {
        using var scratch = new ScratchStorage();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var large = string.Concat(Enumerable.Repeat("0123456789", 1200)) + Arabic;
        var arabicLarge = string.Concat(Enumerable.Repeat(Arabic, 300));
        var emoji = "مرحبا 👋🏽 عالم 𝔘𝔫𝔦𝔠𝔬𝔡𝔢";

        var ids = new[]
        {
            client.Enqueue(() => TestJobs.Echo(key, large)),
            client.Enqueue(() => TestJobs.Echo(key, arabicLarge)),
            client.Enqueue(() => TestJobs.Echo(key, emoji))
        };

        using (TestServer.Start(scratch.Storage, workers: 1))
        {
            foreach (var id in ids)
            {
                TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName);
            }
        }

        Assert.True(large.Length > 12000);
        Assert.Equal(new[] { large, arabicLarge, emoji }.OrderBy(x => x, StringComparer.Ordinal), TestJobs.Entries(key).OrderBy(x => x, StringComparer.Ordinal));
        using var connection = scratch.Storage.GetConnection();
        Assert.Equal(arabicLarge, connection.GetJobData(ids[1])!.Job.Args[1]);
    }
}
