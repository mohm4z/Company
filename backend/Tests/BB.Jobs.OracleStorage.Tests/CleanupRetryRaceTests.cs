using BB.Jobs.OracleStorage.Tests.Support;
using Hangfire;
using Hangfire.Common;
using Hangfire.Oracle.Core.BackgroundProcesses;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.OracleStorage.Tests;

using OracleStorage = Hangfire.Oracle.Core.OracleStorage;

/// <summary>
/// PR 9 review finding 4: the expiration manager and a retry of the same expired job, on separate connections,
/// meeting at the cleanup's selection boundary. Either the job expires completely or the retry wins and leaves a
/// fetchable queue entry; an Enqueued job without a queue entry is the bug.
/// </summary>
public sealed class CleanupRetryRaceTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The retry commits after the cleanup selected the job and before it locked it (the original race: the cleanup
    /// deleted the new queue row by job id). The cleanup must now recheck under the lock and leave the job alone.
    /// </summary>
    [OracleFact]
    public void A_retry_after_the_cleanup_selected_the_job_keeps_a_fetchable_queue_entry()
    {
        var outcome = Race("selected", retryMustWait: false);

        Assert.Equal(Outcome.Retried, outcome);
    }

    /// <summary>
    /// The retry starts while the cleanup holds the job's row: the retry's commit waits for the lock, then finds the
    /// job gone and leaves nothing behind.
    /// </summary>
    [OracleFact]
    public void A_retry_while_the_cleanup_holds_the_job_waits_and_the_job_expires_completely()
    {
        var outcome = Race("locked", retryMustWait: true);

        Assert.Equal(Outcome.Expired, outcome);
    }

    private enum Outcome
    {
        Expired,
        Retried
    }

    private static Outcome Race(string stage, bool retryMustWait)
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        var queue = "race-" + Guid.NewGuid().ToString("N")[..8];
        var id = CreateCancelledJob(storage, TimeSpan.FromSeconds(1));
        var jobId = long.Parse(id, System.Globalization.CultureInfo.InvariantCulture);
        Thread.Sleep(TimeSpan.FromSeconds(2));

        using var reached = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        var cleanup = new ExpiredRecordsCleanupProcess(storage, TimeSpan.FromMinutes(30), 100)
        {
            BatchHook = (at, ids) =>
            {
                if (at == stage && ids.Contains(jobId))
                {
                    reached.Set();
                    proceed.Wait(Wait);
                }
            }
        };

        var cleanupTask = Task.Run(() => cleanup.RunOnce(CancellationToken.None));
        Assert.True(reached.Wait(Wait), $"the cleanup never reached '{stage}'");

        // The retry on its own connection: Hangfire's state changer (distributed job lock, then a write transaction).
        var retryTask = Task.Run(() => new BackgroundJobClient(storage).ChangeState(id, new EnqueuedState(queue), DeletedState.StateName));
        if (retryMustWait)
        {
            Assert.False(retryTask.Wait(TimeSpan.FromSeconds(2)), "the retry must wait for the cleanup's lock on the job row");
        }
        else
        {
            Assert.True(retryTask.Wait(Wait), "the retry did not finish");
            Assert.True(retryTask.Result, "the retry did not change the state");
        }

        proceed.Set();
        Assert.True(cleanupTask.Wait(Wait), "the cleanup did not finish");
        try
        {
            retryTask.Wait(Wait);
        }
        catch (AggregateException)
        {
            // A retry that lost the race may fail: the job it read is gone. The state below decides the outcome.
        }

        // A later cleanup run changes nothing either way.
        new ExpiredRecordsCleanupProcess(storage, TimeSpan.FromMinutes(30), 100).RunOnce(CancellationToken.None);
        return AssertConsistent(storage, scratch.Prefix, id, queue);
    }

    /// <summary>Either nothing of the job is left, or it is Enqueued, persistent and fetchable from its queue.</summary>
    private static Outcome AssertConsistent(OracleStorage storage, string prefix, string id, string queue)
    {
        var jobId = long.Parse(id, System.Globalization.CultureInfo.InvariantCulture);
        var queueRows = OracleTestDatabase.Count(prefix, "JOB_QUEUE", "JOB_ID = :pId", new { pId = jobId });
        using var connection = storage.GetConnection();
        var data = connection.GetJobData(id);

        if (data == null)
        {
            Assert.Equal(0, queueRows);
            Assert.Equal(0, OracleTestDatabase.Count(prefix, "JOB_STATE", "JOB_ID = :pId", new { pId = jobId }));
            Assert.Equal(0, OracleTestDatabase.Count(prefix, "JOB_PARAMETER", "JOB_ID = :pId", new { pId = jobId }));
            return Outcome.Expired;
        }

        Assert.Equal(EnqueuedState.StateName, data.State);
        Assert.True(queueRows == 1, $"job {id} is {data.State} with {queueRows} queue rows: the cleanup removed the retry's queue entry");
        Assert.Equal(1, OracleTestDatabase.Count(prefix, "JOB", "ID = :pId AND EXPIRE_AT IS NULL", new { pId = jobId }));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var fetched = connection.FetchNextJob(new[] { queue }, cts.Token);
        Assert.Equal(id, fetched.JobId);
        fetched.RemoveFromQueue();
        return Outcome.Retried;
    }

    /// <summary>A cancelled job (Deleted) whose expiration runs out after <paramref name="expireIn"/>.</summary>
    private static string CreateCancelledJob(OracleStorage storage, TimeSpan expireIn)
    {
        using var connection = (JobStorageConnection)storage.GetConnection();
        var id = connection.CreateExpiredJob(
            Job.FromExpression(() => TestJobs.Record("race", "v")),
            new Dictionary<string, string?> { ["p"] = "v" },
            DateTime.UtcNow,
            expireIn);
        using var transaction = connection.CreateWriteTransaction();
        transaction.SetJobState(id, new DeletedState());
        transaction.Commit();
        return id;
    }
}
