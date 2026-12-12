using System.Text.Json;
using BB.Application.Messaging;
using BB.Messaging;
using BB.Security.ServiceTokens;
using Integration.Contracts.Messaging;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Platform.Integration.Client.Tests;

/// <summary>
/// The caller's side of async requests (docs/plans/INTEGRATION-PLAN.md §8 "Caller"): EnqueueAsync writes one envelope to the
/// caller's outbox (keyed by the ordering key), the results topic follows the caller's client id, and the results
/// consumer hands each result to the handler of its operation as <see cref="IntegrationAsyncResult{TResult}"/>.
/// </summary>
public sealed class AsyncClientTests
{
    [Fact]
    public async Task EnqueueAsync_writes_the_request_envelope_to_the_outbox_keyed_by_the_ordering_key()
    {
        var outbox = new FakeOutbox();
        using var provider = Provider(outbox);
        await using var scope = provider.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<IIntegrationClient>();

        var requestId = await client.EnqueueAsync(
            IntegrationOperations.CrmUpsertCustomer,
            new UpsertCustomerRequest { ExternalRef = "c-1", Name = "Sara", Email = "sara@example.com", TaxNumber = "300123456700003" },
            new EnqueueOptions { CorrelationId = "c-1", OrderingKey = "c-1" });

        var (topic, key, message) = Assert.Single(outbox.Messages);
        Assert.Equal("integration.requests.v1", topic);
        Assert.Equal("c-1", key);
        var envelope = Assert.IsType<IntegrationRequestMessage>(message);
        Assert.Equal(requestId, envelope.RequestId);
        Assert.Equal(IntegrationOperations.CrmUpsertCustomer, envelope.OperationId);
        Assert.Equal("sales-api", envelope.Caller);
        Assert.Equal("c-1", envelope.CorrelationId);
        using var payload = JsonDocument.Parse(envelope.Payload);
        Assert.Equal("300123456700003", payload.RootElement.GetProperty("taxNumber").GetString());
        Assert.Equal("c-1", payload.RootElement.GetProperty("externalRef").GetString());
    }

    [Fact]
    public async Task Without_an_ordering_key_the_request_id_is_the_kafka_key_and_every_request_gets_its_own_id()
    {
        var outbox = new FakeOutbox();
        using var provider = Provider(outbox);
        await using var scope = provider.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<IIntegrationClient>();
        var request = new UpsertCustomerRequest { ExternalRef = "c-1", Name = "Sara", Email = "sara@example.com" };

        var first = await client.EnqueueAsync(IntegrationOperations.CrmUpsertCustomer, request);
        var second = await client.EnqueueAsync(IntegrationOperations.CrmUpsertCustomer, request);

        Assert.NotEqual(first, second);
        Assert.Equal([first.ToString(), second.ToString()], outbox.Messages.Select(m => m.Key));
    }

    [Fact]
    public async Task EnqueueAsync_refuses_a_sync_operation_the_wrong_message_and_a_missing_outbox()
    {
        using var provider = Provider(new FakeOutbox());
        await using var scope = provider.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<IIntegrationClient>();

        await Assert.ThrowsAsync<ArgumentException>(() => client.EnqueueAsync(IntegrationOperations.PartyVerificationVerify, new VerifyRequest { TaxNumber = "1" }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.EnqueueAsync(IntegrationOperations.CrmUpsertCustomer, new VerifyRequest { TaxNumber = "1" }));

        using var noOutbox = Provider(outbox: null);
        await using var scope2 = noOutbox.CreateAsyncScope();
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope2.ServiceProvider.GetRequiredService<IIntegrationClient>()
            .EnqueueAsync(IntegrationOperations.CrmUpsertCustomer, new UpsertCustomerRequest { ExternalRef = "c-1" }));
    }

    [Fact]
    public void The_results_topic_and_caller_come_from_the_machine_client_id()
    {
        using var provider = Provider(new FakeOutbox());

        var options = provider.GetRequiredService<IOptions<IntegrationClientOptions>>().Value;

        Assert.Equal("sales-api", options.Caller);
        Assert.Equal("integration.results.sales.v1", options.ResultsTopic);
    }

    [Fact]
    public void A_result_handler_must_match_an_async_operation_and_be_registered_once()
    {
        var services = new ServiceCollection();
        services.AddIntegrationResultHandler<CrmHandler>(IntegrationOperations.CrmUpsertCustomer);

        Assert.Throws<InvalidOperationException>(() => services.AddIntegrationResultHandler<CrmHandler>(IntegrationOperations.CrmUpsertCustomer));
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddIntegrationResultHandler<CrmHandler>(IntegrationOperations.PartyVerificationVerify));
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddIntegrationResultHandler<string>(IntegrationOperations.CrmUpsertCustomer));
    }

    [Theory]
    [InlineData(AsyncOutcomes.Succeeded, AsyncOutcome.Succeeded)]
    [InlineData(AsyncOutcomes.Rejected, AsyncOutcome.Rejected)]
    [InlineData(AsyncOutcomes.Failed, AsyncOutcome.Failed)]
    [InlineData(AsyncOutcomes.Cancelled, AsyncOutcome.Cancelled)]
    public async Task The_results_consumer_hands_each_result_to_its_handler_then_runs_its_after_save(string outcome, AsyncOutcome expected)
    {
        var services = new ServiceCollection();
        services.AddScoped<AfterSaveSlot>();
        services.AddIntegrationResultHandler<CrmHandler>(IntegrationOperations.CrmUpsertCustomer);
        using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var requestId = Guid.NewGuid();
        var message = new IntegrationResultMessage(
            requestId, IntegrationOperations.CrmUpsertCustomer, "sales-api", "c-1", outcome,
            outcome == AsyncOutcomes.Succeeded ? """{ "crmCustomerId": "CRM-9" }""" : null,
            outcome == AsyncOutcomes.Succeeded ? null : "E42", outcome == AsyncOutcomes.Rejected ? "crm.refused" : null, null, 3,
            new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc));

        var known = await Consumer(provider).HandleForTestsAsync(
            nameof(IntegrationResultMessage), JsonSerializer.Serialize(message, MessageHeaders.JsonOptions), scope.ServiceProvider, CancellationToken.None);

        Assert.True(known);
        var handler = scope.ServiceProvider.GetRequiredService<CrmHandler>();
        var result = Assert.Single(handler.Results);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal("c-1", result.CorrelationId);
        Assert.Equal(3, result.Attempts);
        Assert.Equal(expected == AsyncOutcome.Succeeded, result.IsSuccess);
        Assert.Equal(expected == AsyncOutcome.Succeeded ? "CRM-9" : null, result.Value?.CrmCustomerId);
        Assert.Equal(expected == AsyncOutcome.Succeeded ? null : "E42", result.ErrorId);
        Assert.Equal(1, handler.AfterSaves);
    }

    [Fact]
    public async Task A_result_of_an_operation_without_a_handler_or_another_event_is_skipped()
    {
        var services = new ServiceCollection();
        services.AddScoped<AfterSaveSlot>();
        using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var message = new IntegrationResultMessage(Guid.NewGuid(), "crm.upsert-customer", "sales-api", null, AsyncOutcomes.Failed, null, "E1", null, null, 1, DateTime.UtcNow);

        Assert.False(await Consumer(provider).HandleForTestsAsync(
            nameof(IntegrationResultMessage), JsonSerializer.Serialize(message, MessageHeaders.JsonOptions), scope.ServiceProvider, CancellationToken.None));
        Assert.False(await Consumer(provider).HandleForTestsAsync("SomethingElse", "{}", scope.ServiceProvider, CancellationToken.None));
    }

    private static ServiceProvider Provider(FakeOutbox? outbox)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ServiceClient:ClientId"] = "sales-api",
                ["Grpc:Clients:integration:Address"] = "http://127.0.0.1:1",
                ["ServiceClient:ClientSecret"] = "test-secret",
                ["ServiceClient:TokenEndpoint"] = "http://127.0.0.1:1/connect/token",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = "Development", ApplicationName = "Platform.Integration.Client.Tests" });
        services.AddSingleton<IServiceTokenProvider>(new NoTokens());
        services.AddPlatformIntegrationClient(configuration);
        if (outbox is not null)
        {
            services.AddScoped<IOutbox>(_ => outbox);
        }

        return services.BuildServiceProvider();
    }

    private static IntegrationResultConsumer<NoDb> Consumer(ServiceProvider provider) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new KafkaOptions { BootstrapServers = "localhost:1", ConsumerGroupId = "sales-service" }),
            Options.Create(new IntegrationClientOptions { Caller = "sales-api", ResultsTopic = "integration.results.sales.v1" }),
            provider.GetServices<IntegrationResultHandlerRegistration>(),
            TimeProvider.System,
            NullLogger<IntegrationResultConsumer<NoDb>>.Instance);

    internal sealed class CrmHandler : IIntegrationResultHandler<UpsertCustomerResult>
    {
        public List<IntegrationAsyncResult<UpsertCustomerResult>> Results { get; } = [];

        public int AfterSaves { get; private set; }

        public Task HandleAsync(IntegrationAsyncResult<UpsertCustomerResult> result, CancellationToken cancellationToken)
        {
            Results.Add(result);
            return Task.CompletedTask;
        }

        public Task AfterSaveAsync(IntegrationAsyncResult<UpsertCustomerResult> result, CancellationToken cancellationToken)
        {
            AfterSaves++;
            return Task.CompletedTask;
        }
    }

    internal sealed class NoDb(DbContextOptions<NoDb> options) : DbContext(options);

    private sealed class FakeOutbox : IOutbox
    {
        public List<(string Topic, string Key, object Message)> Messages { get; } = [];

        public void Enqueue<TEvent>(string topic, string key, TEvent integrationEvent)
            where TEvent : class => Messages.Add((topic, key, integrationEvent));
    }

    private sealed class NoTokens : IServiceTokenProvider
    {
        public ValueTask<string> GetTokenAsync(string audience, string scope, CancellationToken cancellationToken = default) => ValueTask.FromResult("t");
    }
}
