using System.Collections.Concurrent;
using BB.Domain.Errors;
using System.Net;
using BB.Grpc.Client;
using BB.Grpc.Tests.Support;
using BB.Grpc.Tests.V1;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BB.Grpc.Tests;

/// <summary>
/// The client side of BB.Grpc against three real "pods" (Kestrel on 127.0.0.1-3, one shared gRPC port), as a caller
/// sees a headless Service (docs/plans/INTEGRATION-PLAN.md §5.2, §5.3).
/// <para>
/// Category <c>Timing</c>: real servers, deadlines and load in wall-clock time. CI runs them in their own step, alone,
/// after the other tests, so the load they make is the only load on the runner.
/// </para>
/// </summary>
[Trait("Category", "Timing")]
public sealed class ClientTests : IAsyncLifetime
{
    private readonly List<TestGrpcServer> _pods = [];
    private readonly FakeServiceTokenProvider _tokens = new();
    private int _grpcPort;

    public async Task InitializeAsync()
    {
        _grpcPort = TestGrpcServer.FreePort();
        foreach (var n in new[] { 1, 2, 3 })
        {
            _pods.Add(await TestGrpcServer.StartAsync($"pod-{n}", IPAddress.Parse($"127.0.0.{n}"), _grpcPort));
        }
    }

    public async Task DisposeAsync()
    {
        foreach (var pod in _pods)
        {
            await pod.DisposeAsync();
        }
    }

    private string Address => $"static:///echo-target:{_grpcPort}";

    private IReadOnlyList<IPEndPoint> Endpoints() => [.. _pods.Select(p => new IPEndPoint(p.Address, p.GrpcPort))];

    [Fact]
    public async Task Calls_are_spread_round_robin_over_every_pod_not_stuck_to_one_connection()
    {
        await using var provider = TestClient.Create(Address, _tokens, Endpoints);
        var client = provider.GetRequiredService<Echo.EchoClient>();
        await WarmUp(client);

        var served = new ConcurrentDictionary<string, int>();
        for (var i = 0; i < 300; i++)
        {
            var reply = await client.WhoAsync(new WhoRequest());
            served.AddOrUpdate(reply.Server, 1, (_, n) => n + 1);
        }

        Assert.Equal(3, served.Count);
        // Round-robin over ready pods: 100 each, give or take the warm-up.
        Assert.All(served.Values, count => Assert.InRange(count, 90, 110));
    }

    [Fact]
    public async Task Every_call_carries_a_service_token_from_the_provider()
    {
        await using var provider = TestClient.Create(Address, _tokens, Endpoints);
        var client = provider.GetRequiredService<Echo.EchoClient>();

        var reply = await client.WhoAsync(new WhoRequest());

        Assert.Equal("caller-api", reply.Caller);
        Assert.True(_tokens.Requests >= 1);
    }

    [Fact]
    public async Task A_call_without_a_deadline_gets_the_target_timeout()
    {
        await using var provider = TestClient.Create(Address, _tokens, Endpoints, settings: new Dictionary<string, string?>
        {
            [$"Grpc:Clients:{TestClient.Target}:Timeout"] = "00:00:00.300",
        });
        var client = provider.GetRequiredService<Echo.EchoClient>();

        var error = await Assert.ThrowsAsync<RpcException>(() => client.SlowAsync(new WhoRequest { DelayMs = 3000 }).ResponseAsync);

        Assert.Equal(StatusCode.DeadlineExceeded, error.StatusCode);
    }

    /// <summary>
    /// A stopping pod keeps its sub-connection Ready while its old connection finishes the calls running on it (the
    /// client sees open streams, not the GOAWAY), but it refuses new connections. Calls picked for it in that window
    /// wait in the pod's HTTP/2 connection queue, where SocketsHttpHandler makes one connect attempt at a time and fails
    /// one call per failed attempt: the k-th call waited k connect timeouts (1 s each on Windows, where a refused
    /// loopback connect takes ~2 s), so with 5 or more of them several calls ran out of their 5 s deadline at once.
    /// 32 callers put enough calls in that window to show it (each of 5 runs on Windows failed). A call now waits for a
    /// connection at most the connect timeout (<see cref="ConnectTimeoutHandler"/>); the next test covers the retries.
    /// </summary>
    [Fact]
    public async Task Idempotent_calls_do_not_fail_when_a_pod_stops_under_load()
    {
        await using var provider = TestClient.Create(Address, _tokens, Endpoints);
        var client = provider.GetRequiredService<Echo.EchoClient>();
        await WarmUp(client);

        var failures = new ConcurrentBag<StatusCode>();
        var calls = 0;
        using var stop = new CancellationTokenSource();
        var load = Enumerable.Range(0, 32).Select(async _ =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await client.WhoAsync(new WhoRequest { DelayMs = 5 });
                }
                catch (RpcException e)
                {
                    failures.Add(e.StatusCode);
                }

                Interlocked.Increment(ref calls);
            }
        }).ToList();

        // Every caller has finished calls, the pod to stop among those that served them.
        await WaitUntilAsync(() => Volatile.Read(ref calls) >= 64 && _pods[1].Served > 0, "the load running on every pod");
        var beforeStop = Volatile.Read(ref calls);
        // Graceful stop, as on SIGTERM: GOAWAY, running calls finish, new connections are refused.
        await _pods[1].StopAsync();
        var atStop = Volatile.Read(ref calls);
        await Task.Delay(1500);
        await WaitUntilAsync(() => Volatile.Read(ref calls) - atStop >= 64, "the load running after the stop");
        stop.Cancel();
        await Task.WhenAll(load);

        // The load must have run through the stop and after it, whatever the speed of the machine.
        var summary = $"{beforeStop} calls before the stop, {atStop - beforeStop} while stopping, {calls - atStop} after";
        Assert.True(beforeStop >= 32, summary);
        Assert.True(calls - atStop >= 32, summary);
        Assert.Empty(failures);
    }

    /// <summary>
    /// The retry of <c>UNAVAILABLE</c> must go to another pod. Round-robin alone does not ensure it: while a stopping
    /// pod's old connection drains, its sub-connection stays Ready, so every third pick still lands there and a call
    /// whose three attempts all land there fails (seen on Linux, where the refusal is immediate). After the first
    /// refused connection the client picks the other pods until the stopping one has connected again.
    /// </summary>
    [Fact]
    public async Task A_pod_that_refused_a_new_connection_gets_no_more_calls_while_its_old_connection_drains()
    {
        var logs = new CapturingLoggerProvider();
        await using var provider = TestClient.Create(Address, _tokens, Endpoints, logs: logs);
        var client = provider.GetRequiredService<Echo.EchoClient>();
        await WarmUp(client);

        // Three picks in a row cover every ready pod: one long call on each keeps pod-2's old connection open while it stops.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var slow = Enumerable.Range(0, 3).Select(_ => client.SlowAsync(new WhoRequest { DelayMs = 4000 }, deadline: deadline).ResponseAsync).ToList();
        await WaitUntilAsync(() => _pods.All(p => p.SlowStarted > 0), "a long call running on every pod");
        var stopping = _pods[1].StopAsync();
        await WaitUntilAsync(async () => !await _pods[1].AcceptsConnectionsAsync(), "pod-2 refusing new connections");

        for (var i = 0; i < 30; i++)
        {
            await client.WhoAsync(new WhoRequest());
        }

        // Each attempt sent to pod-2 fails at its connect ("Error starting gRPC call" with pod-2's address).
        var pod2 = $"{_pods[1].Address}:{_grpcPort}";
        var refused = logs.Lines.Count(l => l.EventId.Name == "GrpcStatusError" && l.Message.Contains(pod2, StringComparison.Ordinal));
        Assert.True(refused <= 1, $"{refused} attempts went to the stopping pod after it refused a connection");
        await Task.WhenAll(slow);
        await stopping;
    }

    [Fact]
    public async Task The_circuit_opens_when_the_target_keeps_failing()
    {
        // Nothing listens there: every call fails with UNAVAILABLE.
        var dead = new IPEndPoint(IPAddress.Parse("127.0.0.9"), TestGrpcServer.FreePort());
        await using var provider = TestClient.Create($"static:///dead:{dead.Port}", _tokens, () => [dead], settings: new Dictionary<string, string?>
        {
            [$"Grpc:Clients:{TestClient.Target}:CircuitBreaker:MinimumThroughput"] = "5",
        });
        var client = provider.GetRequiredService<Echo.EchoClient>();

        RpcException? last = null;
        for (var i = 0; i < 10; i++)
        {
            last = await Assert.ThrowsAsync<RpcException>(() => client.WriteAsync(new WhoRequest()).ResponseAsync);
        }

        Assert.Equal(StatusCode.Unavailable, last!.StatusCode);
        Assert.Contains("circuit", last.Status.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_target_that_does_not_answer_is_dependency_unavailable_with_the_logged_error_id()
    {
        var logs = new CapturingLoggerProvider();
        var dead = new IPEndPoint(IPAddress.Parse("127.0.0.9"), TestGrpcServer.FreePort());
        await using var provider = TestClient.Create($"static:///dead:{dead.Port}", _tokens, () => [dead], logs: logs);
        var client = provider.GetRequiredService<Echo.EchoClient>();

        var exception = await Assert.ThrowsAsync<RpcException>(() => client.WriteAsync(new WhoRequest()).ResponseAsync);

        Assert.Equal(StatusCode.Unavailable, exception.StatusCode);
        var error = exception.ToError();
        Assert.Equal(PlatformErrorCodes.Dependency.Unavailable.Code, error.Code);
        Assert.Equal(BB.Domain.ErrorType.Unavailable, error.Type);
        Assert.True(BB.Observability.Errors.ErrorId.IsValid(error.ErrorId), error.ErrorId);
        var line = Assert.Single(logs.Lines, l => l.Category == "BB.Grpc.Client");
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, line.Level);
        Assert.Equal(error.ErrorId, line.Fields[BB.Observability.LogFields.ErrorId]);
    }

    [Fact]
    public async Task A_call_past_its_deadline_is_dependency_unavailable()
    {
        var logs = new CapturingLoggerProvider();
        await using var provider = TestClient.Create(Address, _tokens, Endpoints, logs: logs);
        var client = provider.GetRequiredService<Echo.EchoClient>();

        var exception = await Assert.ThrowsAsync<RpcException>(() => client.SlowAsync(
            new WhoRequest { DelayMs = 5_000 }, deadline: DateTime.UtcNow.AddMilliseconds(200)).ResponseAsync);

        Assert.Equal(StatusCode.DeadlineExceeded, exception.StatusCode);
        var error = exception.ToError();
        Assert.Equal(PlatformErrorCodes.Dependency.Unavailable.Code, error.Code);
        Assert.Equal(error.ErrorId, Assert.Single(logs.Lines, l => l.Category == "BB.Grpc.Client").Fields[BB.Observability.LogFields.ErrorId]);
    }

    [Fact]
    public async Task A_server_failure_keeps_the_server_error_id_and_the_client_logs_nothing_more()
    {
        var logs = new CapturingLoggerProvider();
        await using var provider = TestClient.Create(Address, _tokens, Endpoints, logs: logs);
        var client = provider.GetRequiredService<Echo.EchoClient>();

        var exception = await Assert.ThrowsAsync<RpcException>(() => client.FailAsync(new WhoRequest()).ResponseAsync);

        var error = exception.ToError();
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, error.Code);
        Assert.Equal(exception.Trailers.GetValue(GrpcErrors.ErrorIdTrailer), error.ErrorId);
        Assert.DoesNotContain(logs.Lines, l => l.Category == "BB.Grpc.Client");
    }

    [Fact]
    public async Task A_refusal_reaches_the_caller_through_the_client_pipeline_with_its_code()
    {
        await using var provider = TestClient.Create(Address, _tokens, Endpoints);
        var client = provider.GetRequiredService<Echo.EchoClient>();

        var exception = await Assert.ThrowsAsync<RpcException>(() => client.WhoAsync(new WhoRequest { Note = "refuse" }).ResponseAsync);

        var result = exception.ToResult<WhoResponse>();
        Assert.True(result.IsFailure);
        Assert.Contains(result.Errors, e => e.Code == EchoService.LimitExceeded.Code && e.Field == "amount" && (string)e.Params["limit"] == "250");
    }

    [Theory]
    [InlineData("not-a-code")]
    [InlineData("BUS-sal-0001")]
    [InlineData("XYZ-SAL-0001")]
    [InlineData("BUS-SAL-001")]
    [InlineData("")]
    public void A_received_entry_without_a_well_formed_code_is_not_an_error(string reason)
    {
        var status = new Google.Rpc.Status { Code = (int)StatusCode.FailedPrecondition, Message = "refused" };
        status.Details.Add(Google.Protobuf.WellKnownTypes.Any.Pack(new Google.Rpc.ErrorInfo { Reason = reason }));

        Assert.Empty(GrpcErrors.ErrorsOf(status));
        // A status that carries no error of ours falls back to the transport's meaning.
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, status.ToRpcException().ToError().Code);
    }

    [Fact]
    public void Every_error_kind_has_a_gRPC_status()
    {
        foreach (var kind in Enum.GetValues<BB.Domain.ErrorType>())
        {
            Assert.True(GrpcErrors.Statuses.ContainsKey(kind), kind.ToString());
        }
    }

    [Fact]
    public void Idempotent_methods_are_read_from_the_proto_options()
    {
        var registration = new GrpcClientRegistration("echo", "test", "test.internal");

        registration.AddIdempotentMethodsOf(typeof(Echo.EchoClient));

        Assert.Equal(
            [("test.v1.Echo", "Slow"), ("test.v1.Echo", "Who")],
            registration.IdempotentMethods.Order().ToList());
    }

    [Fact]
    public void The_balancing_is_round_robin_and_the_retry_policy_covers_only_idempotent_methods_and_only_UNAVAILABLE()
    {
        var registration = new GrpcClientRegistration("echo", "test", "test.internal");
        registration.AddIdempotentMethodsOf(typeof(Echo.EchoClient));

        var config = PlatformGrpcChannels.CreateServiceConfig(registration, new GrpcClientOptions());

        Assert.Equal(SkipRefusingRoundRobinBalancer.PolicyName, Assert.Single(config.LoadBalancingConfigs).PolicyName);
        var method = Assert.Single(config.MethodConfigs);
        Assert.Equal(["Slow", "Who"], method.Names.Select(n => n.Method).Order());
        Assert.Equal([StatusCode.Unavailable], method.RetryPolicy!.RetryableStatusCodes);
    }

    [Theory]
    [InlineData("Production", "http://sales-api:8081", false)]
    [InlineData("Production", "dns:///sales-api-grpc.company.svc.cluster.local:8081", true)]
    [InlineData("Staging", "static:///sales-api:8081", false)]
    [InlineData("Development", "http://localhost:5086", true)]
    public void Outside_Development_only_a_dns_address_is_accepted(string environment, string address, bool accepted)
    {
        using var provider = TestClient.Create(address, _tokens, environment: environment);

        if (accepted)
        {
            Assert.Equal(address, provider.ValidatedOptions().Address);
        }
        else
        {
            var error = Assert.Throws<OptionsValidationException>(() => provider.ValidatedOptions());
            Assert.Contains("dns:///", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("00:00:05", "00:00:01", true)]
    [InlineData("00:00:05", "00:00:02.500", true)]
    [InlineData("00:00:05", "00:00:05", false)]
    [InlineData("00:00:01", "00:00:01", false)]
    [InlineData("00:00:05", "00:00:00", false)]
    public void The_connect_timeout_must_leave_time_for_a_retry_on_another_pod(string timeout, string connectTimeout, bool accepted)
    {
        using var provider = TestClient.Create(Address, _tokens, settings: new Dictionary<string, string?>
        {
            [$"Grpc:Clients:{TestClient.Target}:Timeout"] = timeout,
            [$"Grpc:Clients:{TestClient.Target}:ConnectTimeout"] = connectTimeout,
        });

        if (accepted)
        {
            Assert.Equal(TimeSpan.Parse(connectTimeout, System.Globalization.CultureInfo.InvariantCulture), provider.ValidatedOptions().EffectiveConnectTimeout);
        }
        else
        {
            var error = Assert.Throws<OptionsValidationException>(() => provider.ValidatedOptions());
            Assert.Contains("ConnectTimeout must be positive and at most half of Timeout", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_handler_with_several_HTTP2_connections_keep_alive_pings_and_a_short_connect_timeout_is_used()
    {
        using var handler = PlatformGrpcChannels.CreateHandler(new GrpcClientOptions());
        using var configured = PlatformGrpcChannels.CreateHandler(new GrpcClientOptions { ConnectTimeout = TimeSpan.FromMilliseconds(300) });
        using var shortCalls = PlatformGrpcChannels.CreateHandler(new GrpcClientOptions { Timeout = TimeSpan.FromMilliseconds(600) });

        // Well below the 5 s call deadline, so a call that met a pod that went away is retried on another pod in time.
        Assert.Equal(TimeSpan.FromSeconds(1), handler.ConnectTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(300), configured.ConnectTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(300), shortCalls.ConnectTimeout);
        Assert.True(handler.EnableMultipleHttp2Connections);
        Assert.Equal(TimeSpan.FromSeconds(60), handler.KeepAlivePingDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), handler.KeepAlivePingTimeout);
        Assert.Equal(Timeout.InfiniteTimeSpan, handler.PooledConnectionIdleTimeout);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what) =>
        await WaitUntilAsync(() => Task.FromResult(condition()), what);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < limit, $"waited 10 s for {what}");
            await Task.Delay(10);
        }
    }

    /// <summary>Until every pod has a ready sub-connection (they connect in the background after the first call).</summary>
    private async Task WarmUp(Echo.EchoClient client)
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 200 && seen.Count < _pods.Count; i++)
        {
            seen.Add((await client.WhoAsync(new WhoRequest())).Server);
            await Task.Delay(5);
        }
    }
}
