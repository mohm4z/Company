using System.Diagnostics;
using System.Text;
using BB.Application.Messaging;
using BB.Messaging.Outbox;
using BB.Messaging.Tests.Support;
using BB.Observability;
using BB.Observability.Errors;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Messaging.Tests;

/// <summary>docs/plans/LOGGING-PLAN.md §7 "Kafka": the outbox row keeps the trace, and the publisher sends it on.</summary>
public sealed class OutboxTracingTests : IAsyncLifetime
{
    private readonly TestServices _services = new();
    private readonly RecordingLogger<OutboxPublisher<TestDbContext>> _logger = new();
    private readonly (IProducer<string, string> Producer, FakeProducer Fake) _producer = FakeProducer.Create();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _services.DisposeAsync();

    [Fact]
    public async Task Outbox_row_stores_the_current_trace()
    {
        using (var request = Traces.StartRequest())
        {
            await EnqueueAsync();

            var row = Assert.Single(await _services.OutboxAsync());
            // Read back from the database: the column is mapped, and holds the request's own span.
            Assert.Equal(request.Id, row.TraceParent);
            Assert.Equal(Traces.TraceId, Traces.TraceIdOf(row.TraceParent!));
        }
    }

    [Fact]
    public async Task Outbox_row_outside_a_trace_has_no_trace()
    {
        Assert.Null(Activity.Current);

        await EnqueueAsync();

        Assert.Null(Assert.Single(await _services.OutboxAsync()).TraceParent);
    }

    [Fact]
    public void Outbox_row_ignores_an_invalid_trace()
    {
        var message = OutboxMessage.Create("t", "k", "E", "{}", DateTime.UtcNow, "not-a-traceparent");

        Assert.Null(message.TraceParent);
    }

    [Fact]
    public async Task Publisher_sends_the_trace_as_header_and_logs_under_the_request_trace()
    {
        await _services.AddAsync(OutboxMessage.Create("inventory.warehouses.v1", "k1", "WarehouseUpdated", "{}", DateTime.UtcNow, Traces.TraceParent));

        var sent = await Publisher().RunRoundAsync(CancellationToken.None);

        Assert.Equal(1, sent);
        var (_, message, traceAtSend) = Assert.Single(_producer.Fake.Sent);
        var header = message.Headers.GetString(MessageHeaders.TraceParent);
        Assert.NotNull(header);
        Assert.Equal(Traces.TraceId, Traces.TraceIdOf(header));
        // The publish is a span of its own in the request's trace: the consumers' parent.
        Assert.NotEqual(Traces.SpanId, Traces.SpanIdOf(header));
        Assert.Equal(Traces.TraceId, traceAtSend);

        var published = Assert.Single(_logger.Entries, e => e.Message.StartsWith("Published WarehouseUpdated", StringComparison.Ordinal));
        Assert.Equal(Traces.TraceId, published.TraceId);
        Assert.Equal(OutboxPublisher<TestDbContext>.JobName, published.ScopeValue(LogFields.Job));
        Assert.NotNull(Assert.Single(await _services.OutboxAsync()).ProcessedAtUtc);
    }

    [Fact]
    public async Task Publisher_sends_no_trace_header_for_a_row_without_one()
    {
        await _services.AddAsync(OutboxMessage.Create("t", "k1", "WarehouseUpdated", "{}", DateTime.UtcNow, traceParent: null));

        await Publisher().RunRoundAsync(CancellationToken.None);

        var (_, message, _) = Assert.Single(_producer.Fake.Sent);
        Assert.Null(message.Headers.GetString(MessageHeaders.TraceParent));
        Assert.Equal("WarehouseUpdated", message.Headers.GetString(MessageHeaders.EventType));
    }

    [Fact]
    public async Task Each_publisher_round_is_its_own_trace()
    {
        await _services.AddAsync(OutboxMessage.Create("t", "k1", "E", "{}", DateTime.UtcNow, traceParent: null));
        await Publisher().RunRoundAsync(CancellationToken.None);
        await _services.AddAsync(OutboxMessage.Create("t", "k2", "E", "{}", DateTime.UtcNow, traceParent: null));

        using (Traces.StartRequest())
        {
            await Publisher().RunRoundAsync(CancellationToken.None);
        }

        var traces = _logger.Entries.Where(e => e.Message.StartsWith("Published", StringComparison.Ordinal)).Select(e => e.TraceId).ToList();
        Assert.Equal(2, traces.Count);
        Assert.All(traces, Assert.NotNull);
        Assert.NotEqual(traces[0], traces[1]);
        Assert.DoesNotContain(Traces.TraceId, traces);
    }

    [Fact]
    public async Task Kafka_down_is_a_warning_and_the_row_waits()
    {
        await _services.AddAsync(OutboxMessage.Create("t", "k1", "E", "{}", DateTime.UtcNow, Traces.TraceParent));
        _producer.Fake.Fail = new ProduceException<string, string>(new Error(ErrorCode.Local_MsgTimedOut, "timed out"), null!);

        var sent = await Publisher().RunRoundAsync(CancellationToken.None);

        Assert.Equal(0, sent);
        Assert.Empty(_logger.Errors);
        var warning = Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(Traces.TraceId, warning.TraceId);
        var row = Assert.Single(await _services.OutboxAsync());
        Assert.Null(row.ProcessedAtUtc);
        Assert.Equal("timed out", row.LastError);
    }

    [Fact]
    public async Task Failed_round_is_logged_once_with_an_error_id_and_the_job()
    {
        await _services.AddAsync(OutboxMessage.Create("t", "k1", "E", "{}", DateTime.UtcNow, Traces.TraceParent));
        _producer.Fake.Fail = new InvalidOperationException("broken producer");

        var sent = await Publisher().RunRoundAsync(CancellationToken.None);

        Assert.Equal(0, sent);
        var error = Assert.Single(_logger.Errors);
        Assert.IsType<InvalidOperationException>(error.Exception);
        Assert.True(ErrorId.IsValid(error.ScopeValue(LogFields.ErrorId)));
        Assert.Equal(OutboxPublisher<TestDbContext>.JobName, error.ScopeValue(LogFields.Job));
        Assert.Equal("Run of outbox-publisher failed; the next round retries", error.Message);
        // The round's own trace, not the message's.
        Assert.NotEqual(Traces.TraceId, error.TraceId);
    }

    [Fact]
    public void Header_helper_adds_the_current_trace_only()
    {
        Assert.Null(new Headers().AddTraceParent().GetString(MessageHeaders.TraceParent));
        Assert.Null(new Headers().AddTraceParent("00-bad").GetString(MessageHeaders.TraceParent));
        Assert.Null(new Headers().AddTraceParent($"00-{new string('0', 32)}-{Traces.SpanId}-01").GetString(MessageHeaders.TraceParent));

        using var request = Traces.StartRequest();
        var headers = new Headers().AddTraceParent().AddTraceParent();

        Assert.Equal(request.Id, headers.GetString(MessageHeaders.TraceParent));
        // Added once, even when called twice.
        Assert.Single(headers, h => h.Key == MessageHeaders.TraceParent);
        Assert.Equal(request.Id, Encoding.UTF8.GetString(headers.GetLastBytes(MessageHeaders.TraceParent)));
    }

    private async Task EnqueueAsync()
    {
        await using var scope = _services.Provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IOutbox>().Enqueue("inventory.warehouses.v1", "k1", new WarehouseCopied(Guid.NewGuid()));
        await scope.ServiceProvider.GetRequiredService<TestDbContext>().SaveChangesAsync();
    }

    private OutboxPublisher<TestDbContext> Publisher() => new(
        _services.ScopeFactory,
        new KafkaProducer(_producer.Producer),
        new OutboxSignal(),
        Options.Create(new KafkaOptions { BootstrapServers = "localhost:9092" }),
        TimeProvider.System,
        _logger);
}
