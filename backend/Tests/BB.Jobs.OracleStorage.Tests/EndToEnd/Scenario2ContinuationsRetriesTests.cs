using BB.Jobs.OracleStorage.Tests.Support;
using Hangfire;
using Hangfire.States;

namespace BB.Jobs.OracleStorage.Tests.EndToEnd;

/// <summary>E2E scenario 2: continuations, retries, requeue, delete and DisableConcurrentExecution.</summary>
public sealed class Scenario2ContinuationsRetriesTests
{
    [OracleFact]
    public void Continuations_wait_in_awaiting_state_and_follow_their_options()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        var client = new BackgroundJobClient(storage);
        var key = TestServer.NewKey();

        var parent = client.Enqueue(() => TestJobs.Record(key, "parent"));
        var child = client.ContinueJobWith(parent, () => TestJobs.Record(key, "child"));
        var failingParent = client.Enqueue(() => TestJobs.Fail(key));
        var onlyOnSuccess = client.ContinueJobWith(failingParent, () => TestJobs.Record(key, "never"), JobContinuationOptions.OnlyOnSucceededState);
        var onAnyFinished = client.ContinueJobWith(failingParent, () => TestJobs.Record(key, "after-failure"), JobContinuationOptions.OnAnyFinishedState);

        Assert.Equal(AwaitingState.StateName, TestServer.StateOf(storage, child));
        var monitoring = storage.Monitor();
        Assert.Equal(3, monitoring.AwaitingCount());
        Assert.Equal(EnqueuedState.StateName, monitoring.AwaitingJobs(0, 10).Single(x => x.Key == child).Value.ParentStateName);

        using (TestServer.Start(storage))
        {
            TestServer.WaitForState(storage, child, SucceededState.StateName);
            TestServer.WaitForState(storage, failingParent, FailedState.StateName);

            // Failed is not a final state: both continuations still wait.
            Thread.Sleep(1500);
            Assert.Equal(AwaitingState.StateName, TestServer.StateOf(storage, onAnyFinished));
            Assert.Equal(AwaitingState.StateName, TestServer.StateOf(storage, onlyOnSuccess));

            // Deleted is final: "any finished" runs, "only on succeeded" is deleted.
            Assert.True(client.Delete(failingParent));
            TestServer.WaitForState(storage, onAnyFinished, SucceededState.StateName);
            TestServer.WaitForState(storage, onlyOnSuccess, DeletedState.StateName);
        }

        var log = TestJobs.Entries(key).ToList();
        Assert.True(log.IndexOf("parent") < log.IndexOf("child"));
        Assert.Contains("after-failure", log);
        Assert.DoesNotContain("never", log);
        Assert.Equal(DeletedState.StateName, TestServer.StateOf(storage, failingParent));
        Assert.Equal(0, monitoring.AwaitingCount());
    }

    [OracleFact]
    public void Automatic_retries_wait_their_delay_and_then_succeed()
    {
        using var scratch = new ScratchStorage();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var id = client.Enqueue(() => TestJobs.FailTimes(key, 2));

        using (TestServer.Start(scratch.Storage))
        {
            TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName, TimeSpan.FromSeconds(45));
        }

        Assert.Equal(3, TestJobs.CountOf(key, "attempt"));
        var history = TestServer.HistoryDetails(scratch.Storage, id);
        var retries = history.Where(x => x.StateName == ScheduledState.StateName).ToList();
        Assert.Equal(2, retries.Count);
        Assert.All(retries, x => Assert.StartsWith("Retry attempt", x.Reason, StringComparison.Ordinal));
        Assert.Equal(2, history.Count(x => x.StateName == FailedState.StateName));
        using var connection = scratch.Storage.GetConnection();
        Assert.Equal("2", connection.GetJobParameter(id, "RetryCount"));
    }

    [OracleFact]
    public void A_failed_job_runs_again_after_Requeue()
    {
        using var scratch = new ScratchStorage();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var id = client.Enqueue(() => TestJobs.FailOnce(key));

        using (TestServer.Start(scratch.Storage))
        {
            TestServer.WaitForState(scratch.Storage, id, FailedState.StateName);
            Assert.Equal(1, scratch.Storage.Monitor().FailedCount());

            Assert.True(client.Requeue(id));
            TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName);
        }

        Assert.Equal(new[] { "attempt", "attempt", "done" }, TestJobs.Entries(key));
        Assert.Equal(0, scratch.Storage.Monitor().FailedCount());
    }

    [OracleFact]
    public void Deleting_scheduled_enqueued_and_processing_jobs_stops_them()
    {
        using var scratch = new ScratchStorage();
        var storage = scratch.Storage;
        var client = new BackgroundJobClient(storage);
        var key = TestServer.NewKey();

        var scheduled = client.Schedule(() => TestJobs.Record(key, "scheduled"), TimeSpan.FromSeconds(3));
        Assert.True(client.Delete(scheduled));

        var enqueued = client.Enqueue(() => TestJobs.Record(key, "enqueued"));
        Assert.True(client.Delete(enqueued));

        var processing = client.Enqueue(() => TestJobs.Cancellable(key, 60, JobCancellationToken.Null));

        using (TestServer.Start(storage))
        {
            TestServer.WaitUntil(() => TestJobs.CountOf(key, "started") == 1, TimeSpan.FromSeconds(30), () => "The long job did not start.");
            Assert.Equal(ProcessingState.StateName, TestServer.StateOf(storage, processing));

            Assert.True(client.Delete(processing));
            TestServer.WaitUntil(() => TestJobs.CountOf(key, "canceled") == 1, TimeSpan.FromSeconds(20), () => "The token did not fire.");

            // Let the scheduler pass the deleted job's due time and the worker drain the deleted queue row.
            Thread.Sleep(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(DeletedState.StateName, TestServer.StateOf(storage, scheduled));
        Assert.Equal(DeletedState.StateName, TestServer.StateOf(storage, enqueued));
        Assert.Equal(DeletedState.StateName, TestServer.StateOf(storage, processing));
        Assert.DoesNotContain("scheduled", TestJobs.Entries(key));
        Assert.DoesNotContain("enqueued", TestJobs.Entries(key));
        Assert.DoesNotContain("finished", TestJobs.Entries(key));
        Assert.Equal(0, OracleTestDatabase.Count(scratch.Prefix, "JOB_QUEUE"));
        Assert.Equal(3, storage.Monitor().DeletedListCount());
    }

    [OracleFact]
    public void DisableConcurrentExecution_never_overlaps_runs_across_workers_and_servers()
    {
        using var scratch = new ScratchStorage();
        var second = scratch.Another();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var ids = Enumerable.Range(0, 6).Select(_ => client.Enqueue(() => TestJobs.Exclusive(key))).ToList();

        using (TestServer.Start(scratch.Storage, workers: 3))
        using (TestServer.Start(second, workers: 3))
        {
            foreach (var id in ids)
            {
                TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName, TimeSpan.FromSeconds(60));
            }
        }

        var spans = new List<(long Start, long End)>();
        long? start = null;
        foreach (var entry in TestJobs.Entries(key))
        {
            var ticks = long.Parse(entry[(entry.IndexOf(':', StringComparison.Ordinal) + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            if (entry.StartsWith("start:", StringComparison.Ordinal))
            {
                Assert.Null(start);
                start = ticks;
            }
            else
            {
                spans.Add((start!.Value, ticks));
                start = null;
            }
        }

        Assert.Equal(6, spans.Count);
    }
}
