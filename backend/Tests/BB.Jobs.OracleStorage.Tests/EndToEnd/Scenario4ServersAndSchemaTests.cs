using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using BB.Jobs.OracleStorage.Tests.Host;
using BB.Jobs.OracleStorage.Tests.Support;
using Dapper;
using Hangfire;
using Hangfire.Common;
using Hangfire.Oracle.Core;
using Hangfire.Oracle.Core.Schema;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.OracleStorage.Tests.EndToEnd;

/// <summary>
/// E2E scenario 4: several servers, isolation, crash recovery, sliding invisibility, graceful shutdown, stress,
/// schema install and upgrade.
/// </summary>
public sealed class Scenario4ServersAndSchemaTests
{
    [OracleFact]
    public void Two_servers_on_one_schema_run_every_job_exactly_once()
    {
        using var scratch = new ScratchStorage();
        var second = scratch.Another();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var ids = new ConcurrentBag<string>();
        Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ => ids.Add(client.Enqueue(() => TestJobs.RecordJobId(key, null!))));

        using (TestServer.Start(scratch.Storage, "server-a", workers: 5))
        using (TestServer.Start(second, "server-b", workers: 5))
        {
            TestServer.WaitUntil(
                () => scratch.Storage.Monitor().SucceededListCount() == 200,
                TimeSpan.FromSeconds(120),
                () => $"{scratch.Storage.Monitor().SucceededListCount()} of 200 succeeded.");
        }

        var executed = TestJobs.Entries(key);
        Assert.Equal(200, executed.Count);
        Assert.Equal(ids.OrderBy(x => x), executed.OrderBy(x => x));

        var servers = ids.Select(id => TestServer.HistoryDetails(scratch.Storage, id)
                .Single(x => x.StateName == ProcessingState.StateName).Data["ServerId"])
            .Select(x => x.Split(':')[0])
            .Distinct()
            .ToList();
        Assert.Contains("server-a", servers);
        Assert.Contains("server-b", servers);
    }

    [TwoSchemaOracleFact]
    public void Two_schemas_are_isolated_even_with_the_same_prefix()
    {
        var prefix = OracleTestDatabase.NewPrefix();
        using var first = OracleTestDatabase.CreateStorage(prefix);
        using var second = OracleTestDatabase.CreateStorage(prefix, connectionString: OracleTestDatabase.SecondConnectionString);
        try
        {
            var key = TestServer.NewKey();
            var inFirst = new BackgroundJobClient(first).Enqueue(() => TestJobs.Record(key, "first"));
            var inSecond = new BackgroundJobClient(second).Enqueue(() => TestJobs.Record(key, "second"));
            using (var connection = first.GetConnection())
            using (connection.AcquireDistributedLock("shared-name", TimeSpan.FromSeconds(5)))
            using (var other = second.GetConnection())
            using (other.AcquireDistributedLock("shared-name", TimeSpan.FromSeconds(1)))
            {
                // The same lock name in two schemas does not block.
            }

            using (TestServer.Start(first))
            {
                TestServer.WaitForState(first, inFirst, SucceededState.StateName);
                Thread.Sleep(1500);
            }

            Assert.Equal(new[] { "first" }, TestJobs.Entries(key));
            Assert.Equal(EnqueuedState.StateName, TestServer.StateOf(second, inSecond));
            Assert.Equal(1, second.Monitor().GetStatistics().Enqueued);
            Assert.Equal(0, second.Monitor().GetStatistics().Succeeded);
            Assert.Equal(0, second.Monitor().GetStatistics().Servers);
        }
        finally
        {
            OracleTestDatabase.Drop(prefix);
            OracleTestDatabase.Drop(prefix, OracleTestDatabase.SecondConnectionString);
        }
    }

    [OracleFact]
    public void A_job_of_a_killed_server_is_recovered_after_the_invisibility_timeout()
    {
        using var scratch = new ScratchStorage();
        var queue = "kill";
        var key = TestServer.NewKey();
        var id = new BackgroundJobClient(scratch.Storage).Enqueue(queue, () => KillTestJobs.Run(key));
        var hostName = "host-" + key[..8];

        using (var host = StartHost(scratch.Prefix, hostName, queue))
        {
            try
            {
                TestServer.WaitUntil(
                    () => TestServer.StateOf(scratch.Storage, id) == ProcessingState.StateName,
                    TimeSpan.FromSeconds(60),
                    () => "The host did not start the job.");
            }
            finally
            {
                host.Kill(entireProcessTree: true);
                host.WaitForExit(10_000);
            }
        }

        var killedAt = Stopwatch.StartNew();
        using (TestServer.Start(scratch.Storage, "rescuer", queues: new[] { queue }))
        {
            TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName, TimeSpan.FromSeconds(60));
        }

        // InvisibilityTimeout is 10 seconds: the job was not taken again before it.
        Assert.True(killedAt.Elapsed >= TimeSpan.FromSeconds(7), $"recovered after {killedAt.Elapsed}");
        Assert.Contains(key, KillTestJobs.Completed);
        var processing = TestServer.HistoryDetails(scratch.Storage, id).Where(x => x.StateName == ProcessingState.StateName).ToList();
        Assert.Equal(2, processing.Count);
        Assert.StartsWith(hostName, processing[0].Data["ServerId"], StringComparison.Ordinal);
        Assert.StartsWith("rescuer", processing[1].Data["ServerId"], StringComparison.Ordinal);
    }

    [OracleFact]
    public void A_long_job_keeps_its_fetch_alive_beyond_the_invisibility_timeout()
    {
        using var scratch = new ScratchStorage(o =>
        {
            o.InvisibilityTimeout = TimeSpan.FromSeconds(4);
            o.SlidingInvisibilityTimeout = TimeSpan.FromSeconds(1);
        });
        var second = scratch.Another();
        var key = TestServer.NewKey();
        var id = new BackgroundJobClient(scratch.Storage).Enqueue(() => TestJobs.Sleep(key, 12_000, null!));

        using (TestServer.Start(scratch.Storage, "first", workers: 1))
        {
            TestServer.WaitUntil(() => TestJobs.Entries(key).Count == 1, TimeSpan.FromSeconds(30), () => "The job did not start.");
            using (TestServer.Start(second, "second", workers: 2))
            {
                TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName, TimeSpan.FromSeconds(40));
            }
        }

        Assert.Equal(new[] { "start:" + id, "end:" + id }, TestJobs.Entries(key));
        Assert.Single(TestServer.History(scratch.Storage, id), ProcessingState.StateName);
    }

    [OracleFact]
    public void Graceful_shutdown_lets_a_short_job_finish_before_the_server_leaves()
    {
        using var scratch = new ScratchStorage();
        var key = TestServer.NewKey();
        var id = new BackgroundJobClient(scratch.Storage).Enqueue(() => TestJobs.Cancellable(key, 3, JobCancellationToken.Null));

        var server = TestServer.Start(scratch.Storage, "stopping", configure: o => o.StopTimeout = TimeSpan.FromSeconds(15));
        TestServer.WaitUntil(() => TestJobs.CountOf(key, "started") == 1, TimeSpan.FromSeconds(30), () => "The job did not start.");
        server.SendStop();
        server.Dispose();

        Assert.Equal(1, TestJobs.CountOf(key, "finished"));
        Assert.Equal(0, TestJobs.CountOf(key, "canceled"));
        Assert.Equal(SucceededState.StateName, TestServer.StateOf(scratch.Storage, id));
        Assert.Equal(0, OracleTestDatabase.Count(scratch.Prefix, "JOB_QUEUE"));
        Assert.Empty(scratch.Storage.Monitor().Servers());
    }

    [OracleFact]
    public void Graceful_shutdown_cancels_a_long_job_requeues_it_and_another_server_finishes_it()
    {
        using var scratch = new ScratchStorage();
        var key = TestServer.NewKey();
        var id = new BackgroundJobClient(scratch.Storage).Enqueue(() => TestJobs.CancellableOnce(key, JobCancellationToken.Null));

        var server = TestServer.Start(scratch.Storage, "stopping", configure: o =>
        {
            o.StopTimeout = TimeSpan.FromSeconds(1);
            o.ShutdownTimeout = TimeSpan.FromSeconds(15);
        });
        TestServer.WaitUntil(() => TestJobs.CountOf(key, "started") == 1, TimeSpan.FromSeconds(30), () => "The job did not start.");
        server.SendStop();
        server.Dispose();

        Assert.Equal(1, TestJobs.CountOf(key + ":first", "canceled"));
        Assert.Equal(ProcessingState.StateName, TestServer.StateOf(scratch.Storage, id));
        Assert.Equal(1, OracleTestDatabase.Count(scratch.Prefix, "JOB_QUEUE", "FETCHED_AT IS NULL"));
        Assert.Empty(scratch.Storage.Monitor().Servers());

        using (TestServer.Start(scratch.Storage, "next"))
        {
            TestServer.WaitForState(scratch.Storage, id, SucceededState.StateName, TimeSpan.FromSeconds(30));
        }

        Assert.Equal(1, TestJobs.CountOf(key, "finished"));
        Assert.Equal(0, TestJobs.CountOf(key, "finished-first"));
    }

    [OracleFact]
    public void Stress_1200_jobs_on_two_servers()
    {
        const int count = 1200;
        using var scratch = new ScratchStorage(o => o.QueuePollInterval = TimeSpan.FromMilliseconds(100));
        var second = scratch.Another();
        var client = new BackgroundJobClient(scratch.Storage);
        var key = TestServer.NewKey();
        var watch = Stopwatch.StartNew();
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 10 }, _ => client.Enqueue(() => TestJobs.RecordJobId(key, null!)));
        var enqueued = watch.Elapsed;

        using (TestServer.Start(scratch.Storage, "stress-a", workers: 10))
        using (TestServer.Start(second, "stress-b", workers: 10))
        {
            TestServer.WaitUntil(
                () => TestJobs.Entries(key).Count >= count && scratch.Storage.Monitor().SucceededListCount() == count,
                TimeSpan.FromMinutes(5),
                () => $"{TestJobs.Entries(key).Count} of {count} ran.");
        }

        var executed = TestJobs.Entries(key);
        Assert.Equal(count, executed.Count);
        Assert.Equal(count, executed.Distinct().Count());
        Assert.Equal(0, OracleTestDatabase.Count(scratch.Prefix, "JOB_QUEUE"));
        Assert.Equal(count, scratch.Storage.Monitor().GetStatistics().Succeeded);
        Console.WriteLine($"Stress: enqueued {count} in {enqueued}, all done in {watch.Elapsed}.");
    }

    [OracleFact]
    public void The_schema_install_is_idempotent()
    {
        var prefix = OracleTestDatabase.NewPrefix();
        try
        {
            using (var connection = OracleTestDatabase.Open())
            {
                OracleSchemaManager.EnsureSchemaCreated(connection, prefix);
            }

            var objects = OracleTestDatabase.Objects(prefix);
            using (var connection = OracleTestDatabase.Open())
            {
                OracleSchemaManager.EnsureSchemaCreated(connection, prefix);
                OracleSchemaManager.EnsureSchemaCreated(connection, prefix);
                Assert.Equal(OracleSchemaManager.CurrentSchemaVersion, OracleSchemaManager.GetSchemaVersion(connection, prefix));
            }

            Assert.Equal(objects, OracleTestDatabase.Objects(prefix));
            Assert.Contains("INDEX UX_" + prefix + "JOB_PARAMETER_JOB_NAME", objects);
            Assert.Contains("INDEX IX_" + prefix + "JOB_QUEUE_JOB_ID", objects);

            using var storage = OracleTestDatabase.CreateStorage(prefix);
            using var again = OracleTestDatabase.CreateStorage(prefix);
            Assert.Equal(objects, OracleTestDatabase.Objects(prefix));
        }
        finally
        {
            OracleTestDatabase.Drop(prefix);
        }

        Assert.Empty(OracleTestDatabase.Objects(prefix));
    }

    [OracleFact]
    public void A_103_schema_with_data_is_upgraded_in_place()
    {
        var prefix = OracleTestDatabase.NewPrefix();
        try
        {
            string oldJob;
            using (var connection = OracleTestDatabase.Open())
            {
                foreach (var statement in OracleSchemaManager.SplitStatements(Load103Script().Replace("HF_", prefix, StringComparison.Ordinal)))
                {
                    connection.Execute(statement);
                }

                // A job as 1.0.3 wrote it: the whole invocation data with arguments, and duplicate parameters.
                var job = Job.FromExpression(() => TestJobs.Echo("upgrade", "مرحبا"));
                var invocation = InvocationData.SerializeJob(job);
                oldJob = connection.ExecuteScalar<long>($"SELECT {prefix}JOB_SEQ.NEXTVAL FROM DUAL").ToString(System.Globalization.CultureInfo.InvariantCulture);
                connection.Execute(
                    $@"INSERT INTO {prefix}JOB (ID, INVOCATION_DATA, ARGUMENTS, CREATED_AT)
                       VALUES (:pId, :pData, :pArgs, SYS_EXTRACT_UTC(SYSTIMESTAMP))",
                    new { pId = long.Parse(oldJob), pData = SerializationHelper.Serialize(invocation, SerializationOption.User), pArgs = invocation.Arguments });
                for (var i = 0; i < 2; i++)
                {
                    connection.Execute(
                        $@"INSERT INTO {prefix}JOB_PARAMETER (ID, JOB_ID, NAME, VALUE)
                           VALUES ({prefix}JOB_PARAMETER_SEQ.NEXTVAL, :pId, 'dup', :pValue)",
                        new { pId = long.Parse(oldJob), pValue = "v" + i });
                }

                connection.Execute(
                    $"INSERT INTO {prefix}DISTRIBUTED_LOCK (RESOURCE_NAME, CREATED_AT) VALUES ('old-lock', SYS_EXTRACT_UTC(SYSTIMESTAMP))");
            }

            using var storage = OracleTestDatabase.CreateStorage(prefix);

            using (var connection = OracleTestDatabase.Open())
            {
                Assert.Equal(OracleSchemaManager.CurrentSchemaVersion, OracleSchemaManager.GetSchemaVersion(connection, prefix));
                Assert.Equal(200, connection.ExecuteScalar<int>(
                    "SELECT CHAR_LENGTH FROM USER_TAB_COLUMNS WHERE TABLE_NAME = :pTable AND COLUMN_NAME = 'ID'",
                    new { pTable = prefix + "SERVER" }));
                Assert.Equal(255, connection.ExecuteScalar<int>(
                    "SELECT CHAR_LENGTH FROM USER_TAB_COLUMNS WHERE TABLE_NAME = :pTable AND COLUMN_NAME = 'RESOURCE_NAME'",
                    new { pTable = prefix + "DISTRIBUTED_LOCK" }));
            }

            Assert.Contains("INDEX UX_" + prefix + "JOB_PARAMETER_JOB_NAME", OracleTestDatabase.Objects(prefix));
            using (var connection = storage.GetConnection())
            {
                Assert.Equal("v1", connection.GetJobParameter(oldJob, "dup"));
                var data = connection.GetJobData(oldJob)!;
                Assert.Equal(nameof(TestJobs.Echo), data.Job.Method.Name);
                Assert.Equal("مرحبا", data.Job.Args[1]);
            }

            var key = TestServer.NewKey();
            var fresh = new BackgroundJobClient(storage).Enqueue(() => TestJobs.Record(key, "after-upgrade"));
            new BackgroundJobClient(storage).Requeue(oldJob);
            using (TestServer.Start(storage))
            {
                TestServer.WaitForState(storage, fresh, SucceededState.StateName);
                TestServer.WaitForState(storage, oldJob, SucceededState.StateName);
            }

            Assert.Equal(new[] { "after-upgrade" }, TestJobs.Entries(key));
            Assert.Contains("مرحبا", TestJobs.Entries("upgrade"));
        }
        finally
        {
            OracleTestDatabase.Drop(prefix);
        }
    }

    private static string Load103Script()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BB.Jobs.OracleStorage.Tests.Install-1.0.3.sql")
            ?? throw new InvalidOperationException("The 1.0.3 script is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static Process StartHost(string prefix, string serverName, string queue)
    {
        // The host runs on the test assembly's runtime config and dependencies (it is referenced by this project).
        var directory = AppContext.BaseDirectory;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--runtimeconfig");
        start.ArgumentList.Add(Path.Combine(directory, "BB.Jobs.OracleStorage.Tests.runtimeconfig.json"));
        start.ArgumentList.Add("--depsfile");
        start.ArgumentList.Add(Path.Combine(directory, "BB.Jobs.OracleStorage.Tests.deps.json"));
        start.ArgumentList.Add(Path.Combine(directory, "BB.Jobs.OracleStorage.Tests.Host.dll"));
        start.ArgumentList.Add(prefix);
        start.ArgumentList.Add(serverName);
        start.ArgumentList.Add(queue);
        start.Environment[Program.ConnectionVariable] = OracleTestDatabase.ConnectionString;

        var process = Process.Start(start) ?? throw new InvalidOperationException("The host did not start.");
        var ready = process.StandardOutput.ReadLine();
        if (ready != Program.ReadyLine)
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"The host failed to start: {ready}");
        }

        return process;
    }
}
