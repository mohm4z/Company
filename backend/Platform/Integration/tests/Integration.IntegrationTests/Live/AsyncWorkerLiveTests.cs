using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BB.Application.Messaging;
using BB.Messaging;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Google.Protobuf;
using Integration.Application;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Contracts.Messaging;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Integration.Infrastructure;
using Integration.Infrastructure.Async;
using Integration.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Phase I4 of docs/plans/INTEGRATION-PLAN.md: the async path through real Integration.Worker hosts (Oracle INTEGRATION,
/// Kafka, Redis), the CRM upsert going to the real MockPartner app (in memory), and the operator endpoints of
/// Integration.Api. Every test runs on topics of its own (Kafka auto-create is off: the test creates and deletes them)
/// and a consumer group of its own, so nothing else on the shared broker sees its requests. Exit: the CRM upsert reaches
/// the mock partner once per change, through failures and restarts.
/// </summary>
[Collection(LiveCollection.Name)]
public sealed class AsyncWorkerLiveTests(LiveStack stack)
{
    private const string Connection = "/integration/connections/mockpartner";
    private const string Caller = "sales-api";

    [IntegrationLiveFact]
    public async Task A_request_reaches_the_CRM_once_and_its_success_is_published_to_the_callers_results_topic()
    {
        await using var run = await AsyncRun.StartAsync(stack, workers: 1);

        var id = await run.EnqueueAsync("c-" + run.Tag, "Sara Hassan");

        var request = await run.WaitForStateAsync(id, "Succeeded");
        Assert.Equal(1, request.GetProperty("attempts").GetInt32());
        var result = await run.WaitForResultAsync(id);
        Assert.Equal(AsyncOutcomes.Succeeded, result.Outcome);
        Assert.Equal("c-" + run.Tag, result.CorrelationId);
        var crmId = UpsertCustomerResult.Parser.ParseJson(result.Payload).CrmCustomerId;
        Assert.Equal((await run.CrmAsync("c-" + run.Tag)).GetProperty("crmCustomerId").GetString(), crmId);
        Assert.Equal(1, await run.CounterAsync("crm.upsert.applied"));
        Assert.Equal(1, await run.KeyCountAsync(id));

        var details = await run.DetailsAsync(id);
        var attempt = Assert.Single(details.GetProperty("attemptCalls").EnumerateArray());
        Assert.Equal(("AsyncAttempt", "Success", 1), (attempt.GetProperty("direction").GetString(), attempt.GetProperty("outcome").GetString(), attempt.GetProperty("attempt").GetInt32()));
        Console.WriteLine($"[I4] success: request {id} applied once, result published to {run.ResultsTopic}");
    }

    [IntegrationLiveFact]
    public async Task Transient_failures_are_retried_with_back_off_and_then_succeed_once()
    {
        await using var run = await AsyncRun.StartAsync(stack, workers: 1);
        await run.ModeAsync("all503");

        var id = await run.EnqueueAsync("c-" + run.Tag, "Sara Hassan");
        await run.WaitUntilAsync(async () => (await run.RequestAsync(id)).GetProperty("attempts").GetInt32() >= 2);
        Assert.Equal("WaitingRetry", (await run.RequestAsync(id)).GetProperty("state").GetString());
        await run.ModeAsync("normal");

        var request = await run.WaitForStateAsync(id, "Succeeded");
        Assert.InRange(request.GetProperty("attempts").GetInt32(), 3, 4);
        Assert.Equal(1, await run.CounterAsync("crm.upsert.applied"));
        Assert.Equal(1, (await run.WaitForResultAsync(id)).Outcome == AsyncOutcomes.Succeeded ? 1 : 0);
        var calls = (await run.DetailsAsync(id)).GetProperty("attemptCalls").EnumerateArray().ToList();
        Assert.Equal(Enumerable.Range(1, calls.Count), calls.Select(c => c.GetProperty("attempt").GetInt32()));
        Assert.All(calls[..^1], c => Assert.Equal("Unavailable", c.GetProperty("outcome").GetString()));
        Console.WriteLine($"[I4] transient: {calls.Count} attempts (503 ×{calls.Count - 1}), applied once");
    }

    [IntegrationLiveFact]
    public async Task A_permanent_refusal_fails_and_an_operator_replay_succeeds_with_the_same_request_id()
    {
        await using var run = await AsyncRun.StartAsync(stack, workers: 1);
        await run.ModeAsync("reject");

        var id = await run.EnqueueAsync("c-" + run.Tag, "Sara Hassan");
        var failed = await run.WaitForStateAsync(id, "Failed");
        Assert.Equal(1, failed.GetProperty("attempts").GetInt32());
        Assert.Equal("crm.refused", failed.GetProperty("rejectionCode").GetString());
        var rejected = await run.WaitForResultAsync(id);
        Assert.Equal(AsyncOutcomes.Rejected, rejected.Outcome);
        Assert.NotNull(rejected.ErrorId);

        // Replay needs an Idempotency-Key; cancel of a failed request is a conflict.
        using (var noKey = await run.SendAsync(HttpMethod.Post, $"/integration/async-requests/{id}/replay", null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        }

        using (var cancel = await run.SendAsync(HttpMethod.Post, $"/integration/async-requests/{id}/cancel", Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        }

        await run.ModeAsync("normal");
        using (var replay = await run.SendAsync(HttpMethod.Post, $"/integration/async-requests/{id}/replay", Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        }

        var succeeded = await run.WaitForStateAsync(id, "Succeeded");
        Assert.Equal(2, succeeded.GetProperty("attempts").GetInt32());
        Assert.Equal(AsyncOutcomes.Succeeded, (await run.WaitForResultAsync(id, AsyncOutcomes.Succeeded)).Outcome);
        Assert.Equal(1, await run.KeyCountAsync(id));

        using (var again = await run.SendAsync(HttpMethod.Post, $"/integration/async-requests/{id}/replay", Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }

        using (var missing = await run.SendAsync(HttpMethod.Post, $"/integration/async-requests/{Guid.NewGuid()}/replay", Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        Console.WriteLine($"[I4] refused → Failed (crm.refused) → replay → Succeeded, same request id {id}");
    }

    [IntegrationLiveFact]
    public async Task A_disabled_connection_pauses_requests_without_attempts_and_enabling_it_resumes_them()
    {
        await using var run = await AsyncRun.StartAsync(stack, workers: 1);
        await run.ToggleAsync(enable: false);
        try
        {
            var id = await run.EnqueueAsync("c-" + run.Tag, "Sara Hassan");
            var paused = await run.WaitForStateAsync(id, "Paused");
            Assert.Equal(0, paused.GetProperty("attempts").GetInt32());
            Assert.Equal(0, await run.CounterAsync("crm.upsert"));

            await run.ToggleAsync(enable: true);
            var resumed = await run.WaitForStateAsync(id, "Succeeded");
            Assert.Equal(1, resumed.GetProperty("attempts").GetInt32());
            Assert.Equal(1, await run.CounterAsync("crm.upsert.applied"));
            Console.WriteLine($"[I4] disabled → Paused (0 attempts) → enabled → Succeeded");
        }
        finally
        {
            await run.ToggleAsync(enable: true);
        }
    }

    [IntegrationLiveFact]
    public async Task Requests_with_one_ordering_key_reach_the_CRM_in_order_even_when_the_first_one_fails()
    {
        await using var run = await AsyncRun.StartAsync(stack, workers: 2);
        var key = "c-" + run.Tag;

        // The first change keeps failing (tax number ending 503) until it fails for good; the next ones wait behind it.
        var first = await run.EnqueueAsync(key, "Name 0", taxNumber: "300123456700503");
        var rest = new List<Guid>();
        for (var i = 1; i <= 5; i++)
        {
            rest.Add(await run.EnqueueAsync(key, $"Name {i}"));
        }

        await run.WaitUntilAsync(async () => (await run.RequestAsync(first)).GetProperty("attempts").GetInt32() >= 1);
        Assert.Equal(404, await run.CrmStatusAsync(key));

        await run.WaitForStateAsync(first, "Failed");
        foreach (var id in rest)
        {
            await run.WaitForStateAsync(id, "Succeeded");
        }

        var record = await run.CrmAsync(key);
        Assert.Equal(["Name 1", "Name 2", "Name 3", "Name 4", "Name 5"], record.GetProperty("names").EnumerateArray().Select(n => n.GetString()));
        Console.WriteLine($"[I4] ordering: the failing head held the key, then Name 1..5 applied in order by 2 workers");
    }

    [IntegrationLiveFact]
    public async Task A_worker_killed_mid_attempt_is_taken_over_after_its_lease_and_the_change_happens_once()
    {
        await using var run = await AsyncRun.StartAsync(stack, workers: 1);
        await run.ModeAsync("slow");

        var id = await run.EnqueueAsync("c-" + run.Tag, "Sara Hassan");
        // The CRM has applied the change and is still answering when the worker dies.
        await run.WaitUntilAsync(async () => await run.CounterAsync("crm.upsert.applied") == 1);
        var killedAt = Stopwatch.StartNew();
        await run.KillWorkerAsync(0);
        Assert.Equal("Pending", (await run.RequestAsync(id)).GetProperty("state").GetString());
        await run.ModeAsync("normal");

        await run.StartWorkerAsync();
        var request = await run.WaitForStateAsync(id, "Succeeded");
        killedAt.Stop();

        Assert.True(killedAt.Elapsed >= AsyncRun.Lease - TimeSpan.FromSeconds(1), $"taken over after {killedAt.Elapsed}, before the lease ran out");
        Assert.Equal(1, await run.CounterAsync("crm.upsert.applied"));
        Assert.Equal(1, await run.CounterAsync("crm.upsert.repeated"));
        Assert.Equal(1, await run.KeyCountAsync(id));
        Assert.Equal(1, request.GetProperty("attempts").GetInt32());
        Console.WriteLine($"[I4] worker killed mid-attempt: taken over after {killedAt.Elapsed.TotalSeconds:0.0} s (lease {AsyncRun.Lease.TotalSeconds} s); applied once, repeat answered from the Idempotency-Key");
    }

    [IntegrationLiveFact]
    public async Task Two_workers_share_the_requests_and_no_request_is_processed_twice()
    {
        await using var run = await AsyncRun.StartAsync(stack, workers: 2);
        const int Keys = 8;
        const int PerKey = 5;
        var ids = new List<Guid>();
        for (var i = 0; i < PerKey; i++)
        {
            for (var k = 0; k < Keys; k++)
            {
                ids.Add(await run.EnqueueAsync($"c-{run.Tag}-{k}", $"Name {i}"));
            }
        }

        foreach (var id in ids)
        {
            var request = await run.WaitForStateAsync(id, "Succeeded", TimeSpan.FromSeconds(90));
            Assert.Equal(1, request.GetProperty("attempts").GetInt32());
        }

        Assert.Equal(Keys * PerKey, await run.CounterAsync("crm.upsert"));
        Assert.Equal(Keys * PerKey, await run.CounterAsync("crm.upsert.applied"));
        Assert.Equal(0, await run.CounterAsync("crm.upsert.repeated"));
        var keys = await run.KeysAsync();
        Assert.All(ids, id => Assert.Equal(1, keys[id.ToString()]));
        for (var k = 0; k < Keys; k++)
        {
            var names = (await run.CrmAsync($"c-{run.Tag}-{k}")).GetProperty("names").EnumerateArray().Select(n => n.GetString());
            Assert.Equal(Enumerable.Range(0, PerKey).Select(i => $"Name {i}"), names);
        }

        await run.WaitUntilAsync(() => Task.FromResult(ids.All(run.HasResult)), TimeSpan.FromSeconds(30));
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.All(ids, id => Assert.Equal(1, run.ResultsFor(id)));
        Console.WriteLine($"[I4] two workers: {ids.Count} requests over {Keys} keys, each applied once and in order per key, one result each");
    }

    [IntegrationLiveFact]
    public async Task A_waiting_request_can_be_cancelled_and_the_caller_hears_it()
    {
        await using var run = await AsyncRun.StartAsync(stack, workers: 1);
        await run.ModeAsync("all503");

        var id = await run.EnqueueAsync("c-" + run.Tag, "Sara Hassan");
        await run.WaitForStateAsync(id, "WaitingRetry");
        using (var cancel = await run.SendAsync(HttpMethod.Post, $"/integration/async-requests/{id}/cancel", Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        await run.ModeAsync("normal");
        Assert.Equal(AsyncOutcomes.Cancelled, (await run.WaitForResultAsync(id)).Outcome);
        await Task.Delay(AsyncRun.RetryDelay * 3);
        Assert.Equal("Cancelled", (await run.RequestAsync(id)).GetProperty("state").GetString());
        Assert.Equal(0, await run.CounterAsync("crm.upsert.applied"));

        var list = await run.Api.GetFromJsonAsync<JsonElement>($"/integration/async-requests?correlationId=c-{run.Tag}&state=Cancelled");
        Assert.Equal(id.ToString(), Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("requestId").GetString());
    }

    /// <summary>Deletes this run's results topic (shared by the tests of one run and the API instances); called by the stack.</summary>
    internal static async Task DeleteResultsTopicAsync()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = AsyncRun.Bootstrap }).Build();
        try
        {
            await admin.DeleteTopicsAsync([string.Format(System.Globalization.CultureInfo.InvariantCulture, IntegrationApiFactory.ResultsTopicFormat, "sales")]);
        }
        catch (DeleteTopicsException)
        {
        }
    }

    /// <summary>One test's requests topic, consumer groups, worker hosts and results listener; the CRM policy fast enough for tests.</summary>
    private sealed class AsyncRun : IAsyncDisposable
    {
        public static readonly TimeSpan Lease = TimeSpan.FromSeconds(6);
        public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

        private readonly LiveStack _stack;
        private readonly List<WebApplication?> _workers = [];
        private readonly ConcurrentDictionary<Guid, List<IntegrationResultMessage>> _results = new();
        private readonly CancellationTokenSource _stop = new();
        private Task _listener = Task.CompletedTask;

        private AsyncRun(LiveStack stack)
        {
            _stack = stack;
            Tag = Guid.NewGuid().ToString("N")[..10];
            Api = stack.A.CreateClient();
        }

        public string Tag { get; }

        public HttpClient Api { get; }

        public string RequestsTopic => $"it.integration.requests.{Tag}";

        public string ResultsTopic => string.Format(System.Globalization.CultureInfo.InvariantCulture, IntegrationApiFactory.ResultsTopicFormat, "sales");

        public static string Bootstrap => "localhost:9092";

        public static async Task<AsyncRun> StartAsync(LiveStack stack, int workers)
        {
            var run = new AsyncRun(stack);
            await run.CreateTopicsAsync();
            await run.ReadyAsync();
            run._listener = Task.Run(() => run.Listen(run._stop.Token));
            for (var i = 0; i < workers; i++)
            {
                await run.StartWorkerAsync();
            }

            return run;
        }

        public async Task StartWorkerAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = "Integration.Worker" });
            builder.WebHost.UseTestServer();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddJsonFile(WorkerSettings(), optional: false);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Elasticsearch:Enabled"] = "false",
                ["Kafka:ConsumerGroupId"] = $"it-integration-{Tag}",
                ["Kafka:ClientId"] = $"it-integration-worker-{Tag}",
                ["Integration:Async:RequestsTopic"] = RequestsTopic,
                ["Integration:Async:ResultsTopicFormat"] = IntegrationApiFactory.ResultsTopicFormat,
                ["Integration:Async:PollInterval"] = "00:00:00.200",
                ["Integration:Async:PausedRecheck"] = "00:00:01",
                ["Integration:Async:Lease"] = Lease.ToString(),
            });
            builder.Services.AddConnector<MockPartnerConnector>();
            builder.Services.AddIntegrationApplication(enforceAllowedHosts: false);
            builder.Services.AddIntegrationInfrastructure(builder.Configuration);
            builder.Services.AddIntegrationAsyncWorker(builder.Configuration);
            builder.Services.AddHttpClient("connector:mockpartner").ConfigurePrimaryHttpMessageHandler(() => _stack.Partner.Server.CreateHandler());
            var app = builder.Build();
            await app.StartAsync();
            _workers.Add(app);
        }

        /// <summary>Stops a worker without letting its in-flight attempt finish: its lease stays until it runs out.</summary>
        public async Task KillWorkerAsync(int index)
        {
            var worker = _workers[index]!;
            _workers[index] = null;
            using var now = new CancellationTokenSource(TimeSpan.Zero);
            try
            {
                await worker.StopAsync(now.Token);
            }
            catch (OperationCanceledException)
            {
            }

            await worker.DisposeAsync();
        }

        public async Task<Guid> EnqueueAsync(string key, string name, string taxNumber = "300123456700003")
        {
            var requestId = Guid.NewGuid();
            var payload = JsonFormatter.Default.Format(new UpsertCustomerRequest
            {
                ExternalRef = key, Name = name, Email = $"{key}@example.com", TaxNumber = taxNumber, LegalName = "Mock Trading Company 0003",
            });
            var message = new IntegrationRequestMessage(requestId, IntegrationOperations.CrmUpsertCustomer, Caller, key, key, payload, DateTime.UtcNow);
            var worker = _workers.First(w => w is not null)!;
            await using var scope = worker.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IOutbox>().Enqueue(RequestsTopic, key, message);
            await scope.ServiceProvider.GetRequiredService<IntegrationDbContext>().SaveChangesAsync();
            return requestId;
        }

        public async Task<JsonElement> RequestAsync(Guid id)
        {
            using var response = await Api.GetAsync(new Uri($"/integration/async-requests/{id}", UriKind.Relative));
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return JsonDocument.Parse("""{"state":"NotYet","attempts":0}""").RootElement;
            }

            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("request");
        }

        public Task<JsonElement> DetailsAsync(Guid id) => Api.GetFromJsonAsync<JsonElement>($"/integration/async-requests/{id}");

        public async Task<JsonElement> WaitForStateAsync(Guid id, string state, TimeSpan? timeout = null)
        {
            JsonElement last = default;
            await WaitUntilAsync(async () => (last = await RequestAsync(id)).GetProperty("state").GetString() == state, timeout, () => $"request {id} is {last}");
            return last;
        }

        public async Task<IntegrationResultMessage> WaitForResultAsync(Guid id, string? outcome = null)
        {
            await WaitUntilAsync(() => Task.FromResult(Last(id, outcome) is not null), TimeSpan.FromSeconds(30), () => $"no {outcome ?? "result"} for {id} on {ResultsTopic}");
            return Last(id, outcome)!;
        }

        public bool HasResult(Guid id) => _results.ContainsKey(id);

        public int ResultsFor(Guid id)
        {
            if (!_results.TryGetValue(id, out var list))
            {
                return 0;
            }

            lock (list)
            {
                return list.Count;
            }
        }

        public async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan? timeout = null, Func<string>? what = null)
        {
            var watch = Stopwatch.StartNew();
            while (!await condition())
            {
                Assert.True(watch.Elapsed < (timeout ?? TimeSpan.FromSeconds(45)), "Timed out waiting: " + what?.Invoke());
                await Task.Delay(100);
            }
        }

        public async Task ModeAsync(string mode)
        {
            using var response = await _stack.Partner.CreateClient().PutAsJsonAsync("/admin/mode", new { mode });
            response.EnsureSuccessStatusCode();
        }

        public async Task<long> CounterAsync(string name)
        {
            var stats = await _stack.Partner.CreateClient().GetFromJsonAsync<JsonElement>("/admin/stats");
            return stats.GetProperty("requests").TryGetProperty(name, out var value) ? value.GetInt64() : 0;
        }

        public async Task<Dictionary<string, int>> KeysAsync() =>
            (await _stack.Partner.CreateClient().GetFromJsonAsync<Dictionary<string, int>>("/admin/crm-keys"))!;

        public async Task<int> KeyCountAsync(Guid id) => (await KeysAsync()).GetValueOrDefault(id.ToString());

        public async Task<int> CrmStatusAsync(string externalRef)
        {
            using var response = await _stack.Partner.CreateClient().GetAsync(new Uri($"/admin/crm/{externalRef}", UriKind.Relative));
            return (int)response.StatusCode;
        }

        public Task<JsonElement> CrmAsync(string externalRef) => _stack.Partner.CreateClient().GetFromJsonAsync<JsonElement>($"/admin/crm/{externalRef}");

        public async Task ToggleAsync(bool enable)
        {
            var connection = await Api.GetFromJsonAsync<JsonElement>(Connection);
            if (connection.GetProperty("enabled").GetBoolean() == enable)
            {
                return;
            }

            using var toggle = await SendAsync(HttpMethod.Post, Connection + (enable ? "/enable" : "/disable"), Guid.NewGuid().ToString(), await ETagAsync());
            Assert.Equal(HttpStatusCode.NoContent, toggle.StatusCode);
        }

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? idempotencyKey, string? ifMatch = null, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            if (ifMatch is not null)
            {
                request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(ifMatch));
            }

            if (idempotencyKey is not null)
            {
                request.Headers.Add("Idempotency-Key", idempotencyKey);
            }

            return await Api.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var worker in _workers.Where(w => w is not null))
            {
                await worker!.StopAsync();
                await worker.DisposeAsync();
            }

            await _stop.CancelAsync();
            await _listener;
            await ModeAsync("normal");
            await PolicyAsync(PolicyValuesDefault);
            await LiveOutbox.SettleAsync(_stack.A.Services, [RequestsTopic, RequestsTopic + ".dlq"]);
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Bootstrap }).Build();
            try
            {
                await admin.DeleteTopicsAsync([RequestsTopic, RequestsTopic + ".dlq"]);
            }
            catch (DeleteTopicsException)
            {
            }

            Api.Dispose();
            _stop.Dispose();
        }

        private static readonly object PolicyValuesDefault = new
        {
            timeoutMs = 10_000, maxAttempts = 8, retryInitialDelayMs = 30_000, retryMaxDelayMs = 3_600_000, breakerFailureRatioPercent = 50,
            breakerMinimumThroughput = 20, breakerBreakSeconds = 15, concurrencyLimit = 50, rateLimitPerSecond = 0, ordered = true,
        };

        private static readonly object FastPolicy = new
        {
            timeoutMs = 2_000, maxAttempts = 3, retryInitialDelayMs = 1_000, retryMaxDelayMs = 2_000, breakerFailureRatioPercent = 50,
            breakerMinimumThroughput = 1_000, breakerBreakSeconds = 15, concurrencyLimit = 50, rateLimitPerSecond = 0, ordered = true,
        };

        private async Task ReadyAsync()
        {
            await ToggleAsync(enable: true);
            await PolicyAsync(FastPolicy);
            await ModeAsync("normal");
            (await _stack.Partner.CreateClient().PostAsync(new Uri("/admin/reset", UriKind.Relative), null)).EnsureSuccessStatusCode();
        }

        private async Task PolicyAsync(object policy)
        {
            using var response = await SendAsync(HttpMethod.Put, $"{Connection}/policies/{IntegrationOperations.CrmUpsertCustomer}", null, await ETagAsync(), policy);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        private async Task<string> ETagAsync()
        {
            using var response = await Api.GetAsync(new Uri(Connection, UriKind.Relative));
            response.EnsureSuccessStatusCode();
            return response.Headers.ETag!.Tag;
        }

        private async Task CreateTopicsAsync()
        {
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Bootstrap }).Build();
            await admin.CreateTopicsAsync(
            [
                new TopicSpecification { Name = RequestsTopic, NumPartitions = 3, ReplicationFactor = 1 },
                new TopicSpecification { Name = RequestsTopic + ".dlq", NumPartitions = 1, ReplicationFactor = 1 },
            ]);
            try
            {
                await admin.CreateTopicsAsync([new TopicSpecification { Name = ResultsTopic, NumPartitions = 1, ReplicationFactor = 1 }]);
            }
            catch (CreateTopicsException e) when (e.Results.All(r => r.Error.Code == ErrorCode.TopicAlreadyExists))
            {
            }
        }

        private void Listen(CancellationToken cancellationToken)
        {
            using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
            {
                BootstrapServers = Bootstrap,
                GroupId = $"it-results-{Tag}",
                AutoOffsetReset = AutoOffsetReset.Earliest,
                EnableAutoCommit = true,
            }).Build();
            consumer.Subscribe(ResultsTopic);
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var record = consumer.Consume(TimeSpan.FromMilliseconds(200));
                    if (record?.Message?.Value is not { } value)
                    {
                        continue;
                    }

                    var message = JsonSerializer.Deserialize<IntegrationResultMessage>(value, MessageHeaders.JsonOptions)!;
                    var list = _results.GetOrAdd(message.RequestId, _ => []);
                    lock (list)
                    {
                        list.Add(message);
                    }

                }
            }
            finally
            {
                consumer.Close();
            }
        }

        private IntegrationResultMessage? Last(Guid id, string? outcome)
        {
            if (!_results.TryGetValue(id, out var list))
            {
                return null;
            }

            lock (list)
            {
                return list.LastOrDefault(m => outcome is null || m.Outcome == outcome);
            }
        }

        private static string WorkerSettings()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var file = Path.Combine(dir.FullName, "Platform", "Integration", "src", "Integration.Worker", "appsettings.Development.json");
                if (File.Exists(file))
                {
                    return file;
                }
            }

            throw new FileNotFoundException("Integration.Worker/appsettings.Development.json not found above " + AppContext.BaseDirectory);
        }
    }
}
