using System.Text.Json;
using BB.Messaging;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Integration.Contracts.Messaging;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Platform.Integration.Client.Tests;

/// <summary>
/// Phase I5, the receiving service's side of inbound events (docs/plans/INTEGRATION-PLAN.md §9 step 6): the consumer reads the
/// capability's topic and hands each event of its proto type to the handler, then runs the handler's after-save step.
/// </summary>
public sealed class InboundClientTests
{
    private static readonly DateTime Received = new(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task An_inbound_event_of_the_handlers_type_is_parsed_and_handed_over_then_after_save_runs()
    {
        using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var receipt = Guid.NewGuid();
        var revoked = new PartyVerificationRevoked { TaxNumber = "300123", Reason = "deregistered", OccurredAt = Timestamp.FromDateTime(Received) };
        // A field this build does not know yet is ignored (the contract may grow).
        var payload = JsonFormatter.Default.Format(revoked).TrimEnd('}') + """, "futureField": 1 }""";

        var known = await Consumer(provider).HandleForTestsAsync(nameof(IntegrationInboundEvent), Envelope(receipt, payload, PartyVerificationRevoked.Descriptor.FullName), scope.ServiceProvider, default);

        Assert.True(known);
        var handler = scope.ServiceProvider.GetRequiredService<Handler>();
        var inbound = Assert.Single(handler.Events);
        Assert.Equal((receipt, "mockpartner", "party-verification.revoked", "e-1", IntegrationCapabilities.PartyVerification), (inbound.ReceiptId, inbound.PartnerId, inbound.EventType, inbound.EventId, inbound.CapabilityId));
        Assert.Equal(("300123", "deregistered", Received), (inbound.Event.TaxNumber, inbound.Event.Reason, inbound.ReceivedAtUtc));
        Assert.Equal(1, handler.AfterSaves);
    }

    [Fact]
    public async Task Another_message_type_or_event_type_on_the_topic_is_skipped()
    {
        using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();

        Assert.False(await Consumer(provider).HandleForTestsAsync(nameof(IntegrationInboundEvent), Envelope(Guid.NewGuid(), "{}", "integration.v1.SomethingElse"), scope.ServiceProvider, default));
        Assert.False(await Consumer(provider).HandleForTestsAsync("SomethingElse", "{}", scope.ServiceProvider, default));
        Assert.Empty(scope.ServiceProvider.GetRequiredService<Handler>().Events);
    }

    [Fact]
    public void The_topic_follows_the_capability_and_the_configured_format()
    {
        using var provider = Provider();

        Assert.Equal("integration.inbound.party-verification.v1", Consumer(provider).TopicForTests);
    }

    private static string Envelope(Guid receipt, string payload, string messageType) => JsonSerializer.Serialize(
        new IntegrationInboundEvent(receipt, "mockpartner", "party-verification.revoked", "e-1", IntegrationCapabilities.PartyVerification, messageType, payload, Received),
        MessageHeaders.JsonOptions);

    private static ServiceProvider Provider()
    {
        var services = new ServiceCollection();
        services.AddScoped<AfterSaveSlot>();
        services.AddScoped<Handler>();
        services.AddScoped<IIntegrationInboundHandler<PartyVerificationRevoked>>(sp => sp.GetRequiredService<Handler>());
        return services.BuildServiceProvider();
    }

    private static IntegrationInboundConsumer<InboundDb, PartyVerificationRevoked> Consumer(ServiceProvider provider) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new KafkaOptions { BootstrapServers = "localhost:1", ConsumerGroupId = "sales-service" }),
            Options.Create(new IntegrationClientOptions { Caller = "sales-api" }),
            new IntegrationInboundRegistration<PartyVerificationRevoked>(IntegrationCapabilities.PartyVerification),
            TimeProvider.System,
            NullLogger<IntegrationInboundConsumer<InboundDb, PartyVerificationRevoked>>.Instance);

    private sealed class Handler : IIntegrationInboundHandler<PartyVerificationRevoked>
    {
        public List<IntegrationInboundEvent<PartyVerificationRevoked>> Events { get; } = [];

        public int AfterSaves { get; private set; }

        public Task HandleAsync(IntegrationInboundEvent<PartyVerificationRevoked> inbound, CancellationToken cancellationToken)
        {
            Events.Add(inbound);
            return Task.CompletedTask;
        }

        public Task AfterSaveAsync(IntegrationInboundEvent<PartyVerificationRevoked> inbound, CancellationToken cancellationToken)
        {
            AfterSaves++;
            return Task.CompletedTask;
        }
    }

    private sealed class InboundDb(DbContextOptions<InboundDb> options) : DbContext(options);
}
