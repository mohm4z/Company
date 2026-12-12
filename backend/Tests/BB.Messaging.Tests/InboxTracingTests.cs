using System.Diagnostics;
using System.Text;
using BB.Application.Messaging;
using BB.Messaging.Inbox;
using BB.Messaging.Tests.Support;
using BB.Observability;
using BB.Observability.Errors;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Messaging.Tests;

/// <summary>docs/plans/LOGGING-PLAN.md §7 "Kafka": the inbox continues the producer's trace, with the Kafka fields in scope.</summary>
public sealed class InboxTracingTests : IAsyncLifetime
{
    private const string Topic = "inventory.warehouses.v1";

    private readonly TestServices _services = new();
    private readonly RecordingLogger<TestConsumer> _logger = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _services.DisposeAsync();

    [Fact]
    public async Task Handler_runs_in_the_producers_trace_and_carries_it_on()
    {
        string? handlerTrace = null;
        var consumer = Consumer((_, services) =>
        {
            handlerTrace = Activity.Current?.TraceId.ToHexString();
            services.GetRequiredService<ILogger<TestConsumer>>().LogInformation("Copied the warehouse");
            services.GetRequiredService<IOutbox>().Enqueue("sales.next.v1", "k", new WarehouseCopied(Guid.NewGuid()));
            return true;
        });
        var previous = Activity.Current;

        var done = await consumer.HandleMessageAsync(Message(Traces.TraceParent), attempt: 1, CancellationToken.None);

        Assert.True(done);
        Assert.Equal(Traces.TraceId, handlerTrace);
        // The next hop: the message the handler enqueued has the same trace.
        var next = Assert.Single(await _services.OutboxAsync());
        Assert.Equal(Traces.TraceId, Traces.TraceIdOf(next.TraceParent!));
        // A child span of the producer's, not the producer's own.
        Assert.NotEqual(Traces.SpanId, Traces.SpanIdOf(next.TraceParent!));
        // The handler's and the base class's lines: the trace and the Kafka fields.
        var lines = _logger.Entries;
        Assert.Contains(lines, e => e.Message == "Copied the warehouse");
        Assert.Contains(lines, e => e.Message.StartsWith("Consumed WarehouseUpdated", StringComparison.Ordinal));
        Assert.All(lines, line =>
        {
            Assert.Equal(Traces.TraceId, line.TraceId);
            Assert.Equal(Topic, line.ScopeValue(LogFields.KafkaTopic));
            Assert.Equal("2", line.ScopeValue(LogFields.KafkaPartition));
            Assert.Equal("41", line.ScopeValue(LogFields.KafkaOffset));
            Assert.Equal(MessageId.ToString(), line.ScopeValue(LogFields.MessageId));
            Assert.Equal("WarehouseUpdated", line.ScopeValue(LogFields.EventType));
        });
        // Nothing leaks out of the message's activity.
        Assert.Same(previous, Activity.Current);
    }

    [Fact]
    public async Task Message_without_trace_header_gets_a_new_trace()
    {
        string? handlerTrace = null;
        var consumer = Consumer((_, services) =>
        {
            handlerTrace = Activity.Current?.TraceId.ToHexString();
            services.GetRequiredService<IOutbox>().Enqueue("sales.next.v1", "k", new WarehouseCopied(Guid.NewGuid()));
            return true;
        });

        // Whatever happens to be current (here a request's trace) is not the message's parent.
        using (var ambient = Traces.StartRequest())
        {
            Assert.True(await consumer.HandleMessageAsync(Message(traceParent: null), attempt: 1, CancellationToken.None));
            Assert.Same(ambient, Activity.Current);
        }

        Assert.NotNull(handlerTrace);
        Assert.NotEqual(Traces.TraceId, handlerTrace);
        Assert.NotEqual(default(ActivityTraceId).ToHexString(), handlerTrace);
        Assert.Equal(handlerTrace, Traces.TraceIdOf(Assert.Single(await _services.OutboxAsync()).TraceParent!));
        Assert.All(_logger.Entries, line => Assert.Equal(handlerTrace, line.TraceId));
    }

    [Fact]
    public async Task Invalid_trace_header_gets_a_new_trace()
    {
        string? handlerTrace = null;
        var consumer = Consumer((_, _) =>
        {
            handlerTrace = Activity.Current?.TraceId.ToHexString();
            return true;
        });

        Assert.True(await consumer.HandleMessageAsync(Message("00-not-a-trace"), attempt: 1, CancellationToken.None));

        Assert.NotNull(handlerTrace);
        Assert.NotEqual(Traces.TraceId, handlerTrace);
    }

    [Fact]
    public async Task Failed_handler_logs_one_error_per_attempt_with_kafka_fields()
    {
        var consumer = Consumer((_, _) => throw new InvalidOperationException("ORA-00001: unique constraint violated"));

        var first = await consumer.HandleMessageAsync(Message(Traces.TraceParent), attempt: 1, CancellationToken.None);
        var second = await consumer.HandleMessageAsync(Message(Traces.TraceParent), attempt: 2, CancellationToken.None);

        Assert.False(first);
        Assert.False(second);
        Assert.Equal(2, _logger.Errors.Count);
        Assert.All(_logger.Errors, error =>
        {
            Assert.IsType<InvalidOperationException>(error.Exception);
            Assert.True(ErrorId.IsValid(error.ScopeValue(LogFields.ErrorId)));
            Assert.Equal(Traces.TraceId, error.TraceId);
            Assert.Equal(Topic, error.ScopeValue(LogFields.KafkaTopic));
            Assert.Equal("2", error.ScopeValue(LogFields.KafkaPartition));
            Assert.Equal("41", error.ScopeValue(LogFields.KafkaOffset));
            Assert.Equal(MessageId.ToString(), error.ScopeValue(LogFields.MessageId));
            Assert.Equal("WarehouseUpdated", error.ScopeValue(LogFields.EventType));
        });
        Assert.Contains("(attempt 1)", _logger.Errors[0].Message);
        Assert.Contains("(attempt 2)", _logger.Errors[1].Message);
        // One id per failed attempt.
        Assert.NotEqual(_logger.Errors[0].ScopeValue(LogFields.ErrorId), _logger.Errors[1].ScopeValue(LogFields.ErrorId));
        // Nothing was stored: the message is handled again.
        Assert.Empty(await _services.OutboxAsync());
    }

    [Fact]
    public async Task Unreadable_message_is_skipped_with_one_error_id()
    {
        var consumer = Consumer((_, _) => throw new System.Text.Json.JsonException("bad json"));

        Assert.True(await consumer.HandleMessageAsync(Message(Traces.TraceParent), attempt: 1, CancellationToken.None));

        var error = Assert.Single(_logger.Errors);
        Assert.True(ErrorId.IsValid(error.ScopeValue(LogFields.ErrorId)));
        Assert.Equal(Topic, error.ScopeValue(LogFields.KafkaTopic));
    }

    private static readonly Guid MessageId = Guid.Parse("6f1c2b8e-1b9a-4a57-9d0e-3c1f7b5a2d41");

    private static ConsumeResult<string, string> Message(string? traceParent)
    {
        var headers = new Headers
        {
            { MessageHeaders.MessageId, Encoding.UTF8.GetBytes(MessageId.ToString()) },
            { MessageHeaders.EventType, Encoding.UTF8.GetBytes("WarehouseUpdated") },
        };
        if (traceParent is not null)
        {
            headers.Add(MessageHeaders.TraceParent, Encoding.UTF8.GetBytes(traceParent));
        }

        return new ConsumeResult<string, string>
        {
            Topic = Topic,
            Partition = new Partition(2),
            Offset = new Offset(41),
            Message = new Message<string, string> { Key = "k", Value = "{}", Headers = headers },
        };
    }

    private TestConsumer Consumer(Func<string, IServiceProvider, bool> handle)
    {
        return new TestConsumer(_services.ScopeFactory, _logger, (eventType, scopeServices) =>
            handle(eventType, new LoggerOverride(scopeServices, _logger)));
    }

    /// <summary>The message's scope, with the test logger as <c>ILogger&lt;TestConsumer&gt;</c> (a handler's own logger).</summary>
    private sealed class LoggerOverride(IServiceProvider inner, ILogger<TestConsumer> logger) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(ILogger<TestConsumer>) ? logger : inner.GetService(serviceType);
    }

    internal sealed class TestConsumer(IServiceScopeFactory scopeFactory, ILogger logger, Func<string, IServiceProvider, bool> handle)
        : KafkaInboxConsumer<TestDbContext>(
            scopeFactory,
            Options.Create(new KafkaOptions { BootstrapServers = "localhost:9092", ConsumerGroupId = "test" }),
            TimeProvider.System,
            logger)
    {
        protected override string Topic => InboxTracingTests.Topic;

        protected override Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken) =>
            Task.FromResult<InboxHandling>(handle(eventType, services));
    }
}
