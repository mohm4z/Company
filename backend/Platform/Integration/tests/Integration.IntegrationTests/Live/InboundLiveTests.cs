extern alias mockpartner;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BB.Application.Realtime;
using BB.Application.Security;
using BB.Messaging;
using BB.Messaging.Inbox;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Integration.Application;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Contracts.Messaging;
using Integration.Contracts.V1;
using Integration.Infrastructure;
using Integration.Infrastructure.Async;
using Integration.Infrastructure.Inbound;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Sales.Domain.Customers;
using Sales.Infrastructure;
using Sales.Infrastructure.Persistence;
using MockPartnerEntryPoint = mockpartner::MockPartner.MockPartnerEntryPoint;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Phase I5 of docs/plans/INTEGRATION-PLAN.md: partner webhooks through a real Integration.Gateway host (the same registrations
/// as its Program), the inbound pump of a real Integration.Worker host and the management API, on Oracle INTEGRATION,
/// Kafka and Redis; the webhooks are signed and sent by the real MockPartner app (<c>/admin/send-webhook</c>, in memory).
/// Every test runs on an inbound topic of its own. The exit test adds Sales' consumer (Sales.Infrastructure's
/// registrations, SALES schema): the mock partner's webhook revokes a customer in Sales end to end.
/// </summary>
[Collection(LiveCollection.Name)]
public sealed class InboundLiveTests(LiveStack stack)
{
    private const string Partner = "/integration/partners/mockpartner";

    [IntegrationLiveFact]
    public async Task A_signed_webhook_is_stored_with_202_mapped_by_the_worker_and_published_once()
    {
        await using var run = await InboundRun.StartAsync(stack);
        var taxNumber = run.TaxNumber();

        var sent = await run.SendAsync(new { taxNumber, reason = "deregistered" });
        Assert.Equal(202, sent.Status);
        var receipt = sent.ReceiptId;

        var message = await run.WaitForStateAsync(receipt, "Processed");
        Assert.Equal("party-verification", message.GetProperty("capabilityId").GetString());
        Assert.Equal(1, message.GetProperty("attempts").GetInt32());
        var published = await run.WaitForEventAsync(receipt);
        var revoked = PartyVerificationRevoked.Parser.ParseJson(published.Payload);
        Assert.Equal((taxNumber, "deregistered"), (revoked.TaxNumber, revoked.Reason));
        Assert.Equal(("mockpartner", "party-verification.revoked", sent.EventId), (published.PartnerId, published.EventType, published.EventId));
        Assert.Equal("integration.v1.PartyVerificationRevoked", published.MessageType);

        // The body is kept (masked for people with payload access): the tax number shows its last four characters only.
        var details = await run.Api.GetFromJsonAsync<JsonElement>($"/integration/inbound/{receipt}");
        var body = details.GetProperty("body").GetString()!;
        Assert.DoesNotContain(taxNumber, body, StringComparison.Ordinal);
        Assert.Contains(taxNumber[^4..], body, StringComparison.Ordinal);
        var list = await run.Api.GetFromJsonAsync<JsonElement>($"/integration/inbound?partner=mockpartner&eventId={sent.EventId}");
        Assert.Equal(receipt.ToString(), Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("receiptId").GetString());
        Console.WriteLine($"[I5] webhook → 202 receipt {receipt} → Processed → {run.InboundTopic} ({sent.EventId})");
    }

    [IntegrationLiveFact]
    public async Task A_resent_event_id_gets_200_with_the_original_receipt_and_is_published_once()
    {
        await using var run = await InboundRun.StartAsync(stack);
        var eventId = Guid.NewGuid().ToString();
        var first = await run.SendAsync(new { taxNumber = run.TaxNumber(), eventId });
        var again = await run.SendAsync(new { taxNumber = run.TaxNumber(), eventId });

        Assert.Equal((202, 200), (first.Status, again.Status));
        Assert.Equal(first.ReceiptId, again.ReceiptId);
        await run.WaitForStateAsync(first.ReceiptId, "Processed");
        await run.WaitForEventAsync(first.ReceiptId);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(1, run.EventsFor(first.ReceiptId));
        Console.WriteLine($"[I5] resent event id {eventId}: 202 then 200, one receipt {first.ReceiptId}, one event");
    }

    [IntegrationLiveFact]
    public async Task Bad_signature_old_or_future_timestamp_unknown_key_and_unknown_event_get_a_bare_401_and_store_nothing()
    {
        await using var run = await InboundRun.StartAsync(stack);
        var cases = new (string Name, object Body)[]
        {
            ("wrong secret", new { secret = "not-the-secret" }),
            ("body changed after signing", new { tamperBody = true }),
            ("timestamp 6 min old", new { timestampOffsetSeconds = -360 }),
            ("timestamp 6 min ahead", new { timestampOffsetSeconds = 360 }),
            ("unknown key", new { keyId = "pk-unknown-" + run.Tag }),
            ("event the partner may not send", new { eventType = "party-verification.created" }),
        };

        foreach (var (name, body) in cases)
        {
            var eventId = Guid.NewGuid().ToString();
            var sent = await run.SendAsync(Merge(body, new { eventId }));
            Assert.True(sent.Status == 401, $"{name}: {sent.Status} {sent.Response}");
            Assert.DoesNotContain("detail", sent.Response, StringComparison.Ordinal);
            Assert.Equal(0, await run.CountAsync(eventId));
        }

        // Without a signature at all, straight to the Gateway.
        using var bare = await run.Gateway.PostAsync(new Uri("/partners/v1/events/party-verification.revoked", UriKind.Relative), JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.Unauthorized, bare.StatusCode);
        Console.WriteLine($"[I5] {cases.Length + 1} refused webhooks: bare 401, nothing stored");
    }

    [IntegrationLiveFact]
    public async Task A_disabled_partner_gets_401_until_enabled_again()
    {
        await using var run = await InboundRun.StartAsync(stack);
        try
        {
            await run.TogglePartnerAsync(enable: false);
            var refused = await run.SendAsync(new { taxNumber = run.TaxNumber() });
            Assert.Equal(401, refused.Status);

            await run.TogglePartnerAsync(enable: true);
            var accepted = await run.SendAsync(new { taxNumber = run.TaxNumber() });
            Assert.Equal(202, accepted.Status);
            Console.WriteLine("[I5] disabled partner → 401; enabled again → 202");
        }
        finally
        {
            await run.TogglePartnerAsync(enable: true);
        }
    }

    [IntegrationLiveFact]
    public async Task A_new_key_works_at_once_a_third_active_key_is_refused_and_a_revoked_key_gets_401()
    {
        await using var run = await InboundRun.StartAsync(stack);
        var created = await run.CreateKeyAsync();
        try
        {
            Assert.Equal(HttpStatusCode.Created, created.Status);
            var key = created.Body;
            var keyId = key.GetProperty("keyId").GetString()!;
            var secret = key.GetProperty("secret").GetString()!;

            // The secret is shown once: no read returns it.
            var partner = await run.Api.GetStringAsync(new Uri(Partner, UriKind.Relative));
            Assert.Contains(keyId, partner, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, partner, StringComparison.Ordinal);

            Assert.Equal(202, (await run.SendAsync(new { taxNumber = run.TaxNumber(), keyId, secret })).Status);

            // Seed key + this one = two active: a third is refused.
            var third = await run.CreateKeyAsync();
            Assert.Equal(HttpStatusCode.Conflict, third.Status);

            using (var revoke = await run.ApiSendAsync(HttpMethod.Post, $"{Partner}/keys/{keyId}/revoke", Guid.NewGuid().ToString()))
            {
                Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
            }

            Assert.Equal(401, (await run.SendAsync(new { taxNumber = run.TaxNumber(), keyId, secret })).Status);
            Assert.Equal(202, (await run.SendAsync(new { taxNumber = run.TaxNumber() })).Status);
            Console.WriteLine($"[I5] key {keyId}: works at once, third active key → 409, revoked → 401");
        }
        finally
        {
            await run.RevokeExtraKeysAsync();
        }
    }

    [IntegrationLiveFact]
    public async Task Limits_a_missing_event_id_and_a_body_over_256_KB_are_refused()
    {
        await using var run = await InboundRun.StartAsync(stack);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/partners/v1/events/party-verification.revoked")
        {
            Content = new ByteArrayContent(new byte[(256 * 1024) + 1]),
        };
        using var tooLarge = await run.Gateway.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);

        var noEventId = await run.SendAsync(new { taxNumber = run.TaxNumber(), eventId = "" });
        Assert.Equal(400, noEventId.Status);
        Console.WriteLine("[I5] 257 KB → 413; signed but no X-Partner-Event-Id → 400");
    }

    [IntegrationLiveFact]
    public async Task A_mapping_failure_is_Failed_with_an_error_id_and_a_replay_after_the_fix_processes_it()
    {
        await using var run = await InboundRun.StartAsync(stack);
        run.BreakMapping = true;
        var sent = await run.SendAsync(new { taxNumber = run.TaxNumber() });
        Assert.Equal(202, sent.Status);

        var failed = await run.WaitForStateAsync(sent.ReceiptId, "Failed");
        Assert.False(string.IsNullOrEmpty(failed.GetProperty("lastErrorId").GetString()));
        Assert.Contains("refused", failed.GetProperty("lastDetail").GetString(), StringComparison.Ordinal);
        Assert.Equal(0, run.EventsFor(sent.ReceiptId));

        using (var noKey = await run.ApiSendAsync(HttpMethod.Post, $"/integration/inbound/{sent.ReceiptId}/replay", null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        }

        // The connector is fixed (a new build), then an operator replays the message.
        run.BreakMapping = false;
        using (var replay = await run.ApiSendAsync(HttpMethod.Post, $"/integration/inbound/{sent.ReceiptId}/replay", Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        }

        var processed = await run.WaitForStateAsync(sent.ReceiptId, "Processed");
        Assert.Equal(2, processed.GetProperty("attempts").GetInt32());
        await run.WaitForEventAsync(sent.ReceiptId);

        using (var again = await run.ApiSendAsync(HttpMethod.Post, $"/integration/inbound/{sent.ReceiptId}/replay", Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }

        using (var missing = await run.ApiSendAsync(HttpMethod.Post, $"/integration/inbound/{Guid.NewGuid()}/replay", Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        Console.WriteLine($"[I5] mapping failure → Failed (error id {failed.GetProperty("lastErrorId").GetString()}) → replay → Processed, one event");
    }

    [IntegrationLiveFact]
    public async Task Exit_the_mock_partners_webhook_revokes_the_customers_with_that_tax_number_in_Sales()
    {
        await using var run = await InboundRun.StartAsync(stack);
        await using var sales = await SalesConsumerHost.StartAsync(run);
        var taxNumber = run.TaxNumber();
        var other = run.TaxNumber();
        var ids = new[]
        {
            await sales.AddCustomerAsync(taxNumber, run.Tag + "-a"),
            await sales.AddCustomerAsync(taxNumber, run.Tag + "-b"),
        };
        var bystander = await sales.AddCustomerAsync(other, run.Tag + "-c");
        try
        {
            var watch = Stopwatch.StartNew();
            var sent = await run.SendAsync(new { taxNumber, reason = "deregistered" });
            Assert.Equal(202, sent.Status);

            await run.WaitUntilAsync(async () => (await sales.StatusesAsync(ids)).All(s => s == TaxNumberStatus.Revoked), TimeSpan.FromSeconds(60),
                () => "customers not revoked");
            watch.Stop();
            Assert.Equal(TaxNumberStatus.Verified, (await sales.StatusesAsync([bystander])).Single());
            Assert.Equal(ids.Select(i => i.ToString()).Order(), sales.RealtimeIds().Order());
            Assert.All(sales.RealtimeTopics(), t => Assert.Equal("sales.customers", t));
            Console.WriteLine($"[I5] exit: webhook {sent.EventId} → receipt {sent.ReceiptId} → 2 Sales customers Revoked in {watch.Elapsed.TotalSeconds:0.0} s (bystander still Verified), 2 realtime changes");
        }
        finally
        {
            await sales.RemoveCustomersAsync([.. ids, bystander]);
        }
    }

    private static Dictionary<string, object?> Merge(object first, object second)
    {
        var merged = JsonSerializer.SerializeToElement(first).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        foreach (var property in JsonSerializer.SerializeToElement(second).EnumerateObject())
        {
            merged[property.Name] = property.Value;
        }

        return merged;
    }

    internal sealed record Sent(int Status, Guid ReceiptId, string EventId, string Response);

    /// <summary>One test's inbound topic, Gateway and worker hosts, MockPartner pointed at the Gateway, and an event listener.</summary>
    internal sealed class InboundRun : IAsyncDisposable
    {
        private readonly LiveStack _stack;
        private readonly ConcurrentDictionary<Guid, List<IntegrationInboundEvent>> _events = new();
        private readonly CancellationTokenSource _stop = new();
        private WebApplication? _gateway;
        private WebApplication? _worker;
        private WebApplicationFactory<MockPartnerEntryPoint>? _partner;
        private Task _listener = Task.CompletedTask;

        private InboundRun(LiveStack stack)
        {
            _stack = stack;
            Tag = Guid.NewGuid().ToString("N")[..10];
            Api = stack.A.CreateClient();
        }

        public string Tag { get; }

        public HttpClient Api { get; }

        public HttpClient Gateway { get; private set; } = null!;

        /// <summary>While true, the worker's mockpartner mapping refuses every message (a connector bug, fixed by the test).</summary>
        public bool BreakMapping { get; set; }

        public string InboundTopicFormat => $"it.integration.inbound.{{0}}.{Tag}";

        public string InboundTopic => string.Format(System.Globalization.CultureInfo.InvariantCulture, InboundTopicFormat, "party-verification");

        public string RequestsTopic => $"it.integration.requests.{Tag}";

        public static string Bootstrap => "localhost:9092";

        public static async Task<InboundRun> StartAsync(LiveStack stack)
        {
            var run = new InboundRun(stack);
            await run.CreateTopicsAsync();
            await run.TogglePartnerAsync(enable: true);
            await run.StartGatewayAsync();
            await run.StartWorkerAsync();
            run._partner = stack.Partner.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddHttpClient("gateway").ConfigurePrimaryHttpMessageHandler(() => run._gateway!.GetTestServer().CreateHandler())));
            run._listener = Task.Run(() => run.Listen(run._stop.Token));
            return run;
        }

        /// <summary>A tax number of this run (unique, valid for Sales: letters and digits).</summary>
        public string TaxNumber() => "RV" + Tag.ToUpperInvariant() + Random.Shared.Next(1000, 9999).ToString(System.Globalization.CultureInfo.InvariantCulture);

        public async Task<Sent> SendAsync(object body)
        {
            using var response = await _partner!.CreateClient().PostAsJsonAsync("/admin/send-webhook", body);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            var status = result.GetProperty("status").GetInt32();
            var text = result.GetProperty("response").GetString() ?? string.Empty;
            var receipt = status is 200 or 202 ? JsonDocument.Parse(text).RootElement.GetProperty("receiptId").GetGuid() : Guid.Empty;
            return new Sent(status, receipt, result.GetProperty("eventId").GetString()!, text);
        }

        public async Task<JsonElement> WaitForStateAsync(Guid receipt, string state)
        {
            JsonElement last = default;
            await WaitUntilAsync(
                async () => (last = (await Api.GetFromJsonAsync<JsonElement>($"/integration/inbound/{receipt}")).GetProperty("message")).GetProperty("state").GetString() == state,
                TimeSpan.FromSeconds(30),
                () => $"message {receipt} is {last}");
            return last;
        }

        public async Task<IntegrationInboundEvent> WaitForEventAsync(Guid receipt)
        {
            await WaitUntilAsync(() => Task.FromResult(EventsFor(receipt) > 0), TimeSpan.FromSeconds(30), () => $"no event for {receipt} on {InboundTopic}");
            lock (_events[receipt])
            {
                return _events[receipt][0];
            }
        }

        public int EventsFor(Guid receipt)
        {
            if (!_events.TryGetValue(receipt, out var list))
            {
                return 0;
            }

            lock (list)
            {
                return list.Count;
            }
        }

        public async Task<int> CountAsync(string eventId)
        {
            var list = await Api.GetFromJsonAsync<JsonElement>($"/integration/inbound?partner=mockpartner&eventId={eventId}");
            return list.GetProperty("items").GetArrayLength();
        }

        public async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, Func<string> what)
        {
            var watch = Stopwatch.StartNew();
            while (!await condition())
            {
                Assert.True(watch.Elapsed < timeout, "Timed out waiting: " + what());
                await Task.Delay(100);
            }
        }

        public async Task TogglePartnerAsync(bool enable)
        {
            var partner = await Api.GetFromJsonAsync<JsonElement>(Partner);
            if (partner.GetProperty("enabled").GetBoolean() == enable)
            {
                return;
            }

            using var toggle = await ApiSendAsync(HttpMethod.Post, Partner + (enable ? "/enable" : "/disable"), Guid.NewGuid().ToString(), await ETagAsync());
            Assert.Equal(HttpStatusCode.NoContent, toggle.StatusCode);
        }

        public async Task<(HttpStatusCode Status, JsonElement Body)> CreateKeyAsync()
        {
            using var response = await Api.PostAsJsonAsync(Partner + "/keys", new { });
            return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
        }

        /// <summary>Revokes every active key but the seeded one, so the next run can create its own.</summary>
        public async Task RevokeExtraKeysAsync()
        {
            var partner = await Api.GetFromJsonAsync<JsonElement>(Partner);
            foreach (var key in partner.GetProperty("keys").EnumerateArray()
                         .Where(k => k.GetProperty("active").GetBoolean() && k.GetProperty("keyId").GetString() != "pk-mockpartner-dev"))
            {
                using var revoke = await ApiSendAsync(HttpMethod.Post, $"{Partner}/keys/{key.GetProperty("keyId").GetString()}/revoke", Guid.NewGuid().ToString());
            }
        }

        public async Task<HttpResponseMessage> ApiSendAsync(HttpMethod method, string path, string? idempotencyKey, string? ifMatch = null)
        {
            using var request = new HttpRequestMessage(method, path);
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
            await _stop.CancelAsync();
            await _listener;
            foreach (var host in new[] { _worker, _gateway })
            {
                if (host is not null)
                {
                    await host.StopAsync();
                    await host.DisposeAsync();
                }
            }

            if (_partner is not null)
            {
                await _partner.DisposeAsync();
            }

            await LiveOutbox.SettleAsync(_stack.A.Services, [InboundTopic, InboundTopic + ".dlq", RequestsTopic, RequestsTopic + ".dlq"]);
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Bootstrap }).Build();
            try
            {
                await admin.DeleteTopicsAsync([InboundTopic, InboundTopic + ".dlq", RequestsTopic, RequestsTopic + ".dlq"]);
            }
            catch (DeleteTopicsException)
            {
            }

            Api.Dispose();
            _stop.Dispose();
        }

        private async Task<string> ETagAsync()
        {
            using var response = await Api.GetAsync(new Uri(Partner, UriKind.Relative));
            response.EnsureSuccessStatusCode();
            return response.Headers.ETag!.Tag;
        }

        private async Task StartGatewayAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = "Integration.Gateway" });
            builder.WebHost.UseTestServer();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddJsonFile(Settings("Integration.Gateway"), optional: false);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Elasticsearch:Enabled"] = "false",
                ["Kafka:ClientId"] = $"it-integration-gateway-{Tag}",
            });
            builder.Services.AddConnector<MockPartnerConnector>();
            builder.Services.AddIntegrationApplication(enforceAllowedHosts: false);
            builder.Services.AddIntegrationInfrastructure(builder.Configuration);
            builder.Services.AddIntegrationGateway(builder.Configuration);
            _gateway = builder.Build();
            _gateway.MapPartnerWebhooks();
            await _gateway.StartAsync();
            Gateway = _gateway.GetTestClient();
        }

        private async Task StartWorkerAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = "Integration.Worker" });
            builder.WebHost.UseTestServer();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddJsonFile(Settings("Integration.Worker"), optional: false);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Elasticsearch:Enabled"] = "false",
                ["Kafka:ConsumerGroupId"] = $"it-integration-{Tag}",
                ["Kafka:ClientId"] = $"it-integration-worker-{Tag}",
                ["Integration:Async:RequestsTopic"] = RequestsTopic,
                ["Integration:Async:ResultsTopicFormat"] = IntegrationApiFactory.ResultsTopicFormat,
                ["Integration:Inbound:TopicFormat"] = InboundTopicFormat,
                ["Integration:Inbound:PollInterval"] = "00:00:00.200",
            });
            builder.Services.AddConnector<MockPartnerConnector>();
            builder.Services.AddIntegrationApplication(enforceAllowedHosts: false);
            builder.Services.AddIntegrationInfrastructure(builder.Configuration);
            builder.Services.AddIntegrationAsyncWorker(builder.Configuration);
            builder.Services.AddHttpClient("connector:mockpartner").ConfigurePrimaryHttpMessageHandler(() => _stack.Partner.Server.CreateHandler());

            // A switch in front of the connector's real mapping: on, it refuses (the "bug"); off, it maps as built.
            var key = ConnectorServices.HandlerKey(MockPartnerConnector.Id, MockPartnerConnector.RevokedEvent);
            var real = builder.Services.Single(d => d.ServiceType == typeof(IInboundEventHandler) && Equals(d.ServiceKey, key)).KeyedImplementationType!;
            builder.Services.AddKeyedScoped<IInboundEventHandler>(key, (sp, _) => new Switchable(this, (IInboundEventHandler)ActivatorUtilities.CreateInstance(sp, real)));

            _worker = builder.Build();
            await _worker.StartAsync();
        }

        private async Task CreateTopicsAsync()
        {
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Bootstrap }).Build();
            await admin.CreateTopicsAsync(
            [
                new TopicSpecification { Name = InboundTopic, NumPartitions = 3, ReplicationFactor = 1 },
                new TopicSpecification { Name = InboundTopic + ".dlq", NumPartitions = 1, ReplicationFactor = 1 },
                new TopicSpecification { Name = RequestsTopic, NumPartitions = 1, ReplicationFactor = 1 },
                new TopicSpecification { Name = RequestsTopic + ".dlq", NumPartitions = 1, ReplicationFactor = 1 },
            ]);
        }

        private void Listen(CancellationToken cancellationToken)
        {
            using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
            {
                BootstrapServers = Bootstrap,
                GroupId = $"it-inbound-{Tag}",
                AutoOffsetReset = AutoOffsetReset.Earliest,
                EnableAutoCommit = true,
            }).Build();
            consumer.Subscribe(InboundTopic);
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var record = consumer.Consume(TimeSpan.FromMilliseconds(200));
                    if (record?.Message?.Value is not { } value)
                    {
                        continue;
                    }

                    var message = JsonSerializer.Deserialize<IntegrationInboundEvent>(value, MessageHeaders.JsonOptions)!;
                    var list = _events.GetOrAdd(message.ReceiptId, _ => []);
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

        internal static string Settings(string project)
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                foreach (var file in new[]
                {
                    Path.Combine(dir.FullName, "Platform", "Integration", "src", project, "appsettings.Development.json"),
                    Path.Combine(dir.FullName, "Services", "Sales", "src", project, "appsettings.Development.json"),
                })
                {
                    if (File.Exists(file))
                    {
                        return file;
                    }
                }
            }

            throw new FileNotFoundException($"{project}/appsettings.Development.json not found above " + AppContext.BaseDirectory);
        }

        private sealed class Switchable(InboundRun run, IInboundEventHandler real) : IInboundEventHandler
        {
            public Task<InboundMapResult> MapAsync(string eventType, ReadOnlyMemory<byte> body, ConnectorContext context, CancellationToken cancellationToken) =>
                run.BreakMapping
                    ? Task.FromResult(InboundMapResult.Failure("test: the connector cannot read this partner's payload yet"))
                    : real.MapAsync(eventType, body, context, cancellationToken);
        }
    }

    /// <summary>
    /// Sales' consumer of inbound party-verification events, built from Sales.Infrastructure's own registrations on the SALES
    /// schema, reading the run's inbound topic with a consumer group of its own. Sales' other consumers are left out (they
    /// would read the real topics from the start), and realtime changes are recorded instead of sent.
    /// </summary>
    private sealed class SalesConsumerHost : IAsyncDisposable
    {
        private readonly ConcurrentQueue<(string Topic, string Id)> _realtime = new();
        private WebApplication _host = null!;

        public static async Task<SalesConsumerHost> StartAsync(InboundRun run)
        {
            var sales = new SalesConsumerHost();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = "Sales.Api" });
            builder.WebHost.UseTestServer();
            builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = false);
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddJsonFile(InboundRun.Settings("Sales.Api"), optional: false);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Elasticsearch:Enabled"] = "false",
                ["Kafka:ConsumerGroupId"] = $"it-sales-{run.Tag}",
                ["Kafka:ClientId"] = $"it-sales-{run.Tag}",
                ["Integration:Client:InboundTopicFormat"] = run.InboundTopicFormat,
            });
            builder.Services.AddSalesInfrastructure(builder.Configuration);
            builder.Services.TryAddScoped<ICurrentUser, Nobody>();
            builder.Services.AddSingleton<IRealtimeNotifier>(new Recorder(sales._realtime));
            foreach (var other in builder.Services
                         .Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType is { } type
                             && IsInboxConsumer(type) && !type.Name.StartsWith("IntegrationInboundConsumer", StringComparison.Ordinal))
                         .ToList())
            {
                builder.Services.Remove(other);
            }

            sales._host = builder.Build();
            await sales._host.StartAsync();
            return sales;
        }

        public async Task<Guid> AddCustomerAsync(string taxNumber, string suffix)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
            var customer = Customer.Create($"ZZI5 {suffix}", $"i5-{suffix}@inbound.invalid", "+999 5000", null, DateTime.UtcNow).Value;
            customer.SetTaxNumber(taxNumber, verified: true, "Mock Trading Company", DateTime.UtcNow);
            db.Customers.Add(customer);
            await db.SaveChangesAsync();
            return customer.Id.Value;
        }

        public async Task<IReadOnlyList<TaxNumberStatus?>> StatusesAsync(IEnumerable<Guid> ids)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
            var keys = ids.Select(i => new CustomerId(i)).ToList();
            return await db.Customers.AsNoTracking().Where(c => keys.Contains(c.Id)).Select(c => c.TaxNumberStatus).ToListAsync();
        }

        public async Task RemoveCustomersAsync(IEnumerable<Guid> ids)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
            var keys = ids.Select(i => new CustomerId(i)).ToList();
            db.Customers.RemoveRange(await db.Customers.Where(c => keys.Contains(c.Id)).ToListAsync());
            await db.SaveChangesAsync();
        }

        public IEnumerable<string> RealtimeIds() => _realtime.Select(r => r.Id);

        public IEnumerable<string> RealtimeTopics() => _realtime.Select(r => r.Topic);

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync();
            await _host.DisposeAsync();
        }

        private static bool IsInboxConsumer(Type type)
        {
            for (var current = type.BaseType; current is not null; current = current.BaseType)
            {
                if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(KafkaInboxConsumer<>))
                {
                    return true;
                }
            }

            return false;
        }

        private sealed class Recorder(ConcurrentQueue<(string, string)> changes) : IRealtimeNotifier
        {
            public void Changed(string topic, string entityType, string? entityId, string kind, Guid? userId = null) => changes.Enqueue((topic, entityId ?? string.Empty));
        }

        private sealed class Nobody : ICurrentUser
        {
            public bool IsAuthenticated => false;

            public Guid? UserId => null;

            public string? Name => null;

            public string? Email => null;

            public string? UserName => null;

            public string? SessionId => null;
        }
    }
}
