using System.Text;
using BB.Messaging.Inbox;
using BB.Messaging.Tests.Support;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Messaging.Tests;

/// <summary>
/// <see cref="KafkaInboxConsumer{TDbContext}"/>'s after-save hook (docs/plans/CACHING-REALTIME-PLAN.md §5 rule 2): projections
/// invalidate their cache only once the change and the inbox row are committed, and never for a redelivery, an unknown
/// event or a failed attempt.
/// </summary>
public sealed class InboxAfterSaveTests : IAsyncLifetime
{
    private readonly TestServices _services = new();
    private readonly RecordingLogger<AfterSaveConsumer> _logger = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _services.DisposeAsync();

    [Fact]
    public async Task Runs_once_after_the_inbox_row_is_committed()
    {
        var consumer = Consumer(handle: true);

        Assert.True(await consumer.HandleMessageAsync(Message(Guid.NewGuid()), attempt: 1, CancellationToken.None));

        var call = Assert.Single(consumer.Calls);
        Assert.Equal("WarehouseUpdated", call.EventType);
        Assert.True(call.InboxRowCommitted);
        Assert.True(call.SameScopeAsHandler);
    }

    [Fact]
    public async Task Does_not_run_for_a_redelivery()
    {
        var consumer = Consumer(handle: true);
        var id = Guid.NewGuid();

        await consumer.HandleMessageAsync(Message(id), attempt: 1, CancellationToken.None);
        await consumer.HandleMessageAsync(Message(id), attempt: 1, CancellationToken.None);

        Assert.Single(consumer.Calls);
    }

    [Fact]
    public async Task Does_not_run_for_an_unknown_event()
    {
        var consumer = Consumer(handle: false);

        Assert.True(await consumer.HandleMessageAsync(Message(Guid.NewGuid()), attempt: 1, CancellationToken.None));

        Assert.Empty(consumer.Calls);
    }

    [Fact]
    public async Task Does_not_run_when_the_handler_fails()
    {
        var consumer = Consumer(handle: true, fail: true);

        Assert.False(await consumer.HandleMessageAsync(Message(Guid.NewGuid()), attempt: 1, CancellationToken.None));

        Assert.Empty(consumer.Calls);
    }

    private AfterSaveConsumer Consumer(bool handle, bool fail = false) => new(_services.ScopeFactory, _logger, handle, fail);

    private static ConsumeResult<string, string> Message(Guid messageId) => new()
    {
        Topic = AfterSaveConsumer.TopicName,
        Partition = new Partition(0),
        Offset = new Offset(1),
        Message = new Message<string, string>
        {
            Key = "k",
            Value = "{}",
            Headers = new Headers
            {
                { MessageHeaders.MessageId, Encoding.UTF8.GetBytes(messageId.ToString()) },
                { MessageHeaders.EventType, Encoding.UTF8.GetBytes("WarehouseUpdated") },
            },
        },
    };

    internal sealed record AfterSaveCall(string EventType, bool InboxRowCommitted, bool SameScopeAsHandler);

    internal sealed class AfterSaveConsumer(IServiceScopeFactory scopeFactory, ILogger logger, bool handle, bool fail)
        : KafkaInboxConsumer<TestDbContext>(
            scopeFactory,
            Options.Create(new KafkaOptions { BootstrapServers = "localhost:9092", ConsumerGroupId = "test" }),
            TimeProvider.System,
            logger)
    {
        public const string TopicName = "inventory.warehouses.v1";

        private readonly IServiceScopeFactory _scopes = scopeFactory;

        private IServiceProvider? _handlerScope;

        public List<AfterSaveCall> Calls { get; } = [];

        protected override string Topic => TopicName;

        protected override Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
        {
            _handlerScope = services;
            return fail ? throw new InvalidOperationException("ORA-00060: deadlock") : Task.FromResult<InboxHandling>(handle);
        }

        protected override async Task AfterSaveAsync(string eventType, IServiceProvider services, CancellationToken cancellationToken)
        {
            // A fresh context: SaveChanges (and its transaction) has finished, so the inbox row is there.
            await using var probe = _scopes.CreateAsyncScope();
            var committed = await probe.ServiceProvider.GetRequiredService<TestDbContext>().Set<InboxMessage>().AnyAsync(cancellationToken);
            Calls.Add(new AfterSaveCall(eventType, committed, ReferenceEquals(services, _handlerScope)));
        }
    }
}
