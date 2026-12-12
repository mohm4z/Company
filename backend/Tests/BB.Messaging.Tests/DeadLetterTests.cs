using System.Text;
using Result = BB.Domain.Result;
using BB.Domain.Errors;
using BB.Observability;
using BB.Observability.Errors;
using BB.Messaging.Inbox;
using BB.Messaging.Tests.Support;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Messaging.Tests;

/// <summary>Round-2 A-03: a message that keeps failing goes to <c>{topic}.dlq</c> so its partition can go on.</summary>
public sealed class DeadLetterTests : IAsyncLifetime
{
    private readonly (IProducer<string, string> Producer, FakeProducer Fake) _producer = FakeProducer.Create();
    private readonly RecordingLogger<FailingConsumer> _logger = new();
    private readonly TestServices _services;

    public DeadLetterTests() => _services = new TestServices(s => s.AddSingleton(new KafkaProducer(_producer.Producer)));

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _services.DisposeAsync();

    [Fact]
    public async Task Before_the_last_attempt_the_message_is_retried_not_dead_lettered()
    {
        var consumer = Consumer(maxAttempts: 3);
        var message = Message();

        Assert.False(await consumer.HandleMessageAsync(message, attempt: 2, default));
        Assert.False(await consumer.TryDeadLetterAsync(message, attempt: 2, default));

        Assert.Empty(_producer.Fake.Sent);
    }

    [Fact]
    public async Task At_the_last_attempt_the_message_goes_to_the_dead_letter_topic_with_its_headers_and_the_reason()
    {
        var consumer = Consumer(maxAttempts: 3);
        var message = Message();

        Assert.False(await consumer.HandleMessageAsync(message, attempt: 3, default));
        Assert.True(await consumer.TryDeadLetterAsync(message, attempt: 3, default));

        var (topic, sent, _) = Assert.Single(_producer.Fake.Sent);
        Assert.Equal("inventory.warehouses.v1.dlq", topic);
        Assert.Equal(message.Message.Key, sent.Key);
        Assert.Equal(message.Message.Value, sent.Value);
        Assert.Equal(message.Message.Headers.GetString(MessageHeaders.MessageId), sent.Headers.GetString(MessageHeaders.MessageId));
        Assert.Equal("test-group", sent.Headers.GetString(MessageHeaders.DeadLetterConsumerGroup));
        Assert.Equal("3", sent.Headers.GetString(MessageHeaders.DeadLetterAttempts));
        Assert.Equal("inventory.warehouses.v1/2/7", sent.Headers.GetString(MessageHeaders.DeadLetterSource));
        // The exception's type only: its message may carry data (Constitution 5.7).
        Assert.Equal("InvalidOperationException", sent.Headers.GetString(MessageHeaders.DeadLetterError));
        Assert.DoesNotContain("bad payload", sent.Headers.GetString(MessageHeaders.DeadLetterError));
        // docs/plans/ERROR-HANDLING-PLAN.md E5: the code, the kind and the error id of the dead-letter line.
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, sent.Headers.GetString(MessageHeaders.ErrorCode));
        Assert.Equal(MessageHeaders.ErrorKinds.Transient, sent.Headers.GetString(MessageHeaders.ErrorKind));
        var deadLetterLine = Assert.Single(_logger.Entries, e => e.Level == LogLevel.Error && e.Message.StartsWith("Dead-lettered WarehouseUpdated", StringComparison.Ordinal));
        Assert.Equal(deadLetterLine.Scope[LogFields.ErrorId], sent.Headers.GetString(MessageHeaders.ErrorId));
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, deadLetterLine.Scope[LogFields.ErrorCode]);
        // Not handled: no inbox row, so a replay from the dead-letter topic is handled normally.
        await using var scope = _services.Provider.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<TestDbContext>().Set<InboxMessage>().AnyAsync());
    }

    [Fact]
    public async Task A_permanent_refusal_is_logged_with_its_code_and_dead_lettered_at_once()
    {
        var consumer = Consumer(maxAttempts: 10, refusal: Result.Failure(LimitExceeded.ToError()));
        var message = Message();

        // The first attempt: done (in the dead-letter topic), no retry.
        Assert.True(await consumer.HandleMessageAsync(message, attempt: 1, default));

        var (topic, sent, _) = Assert.Single(_producer.Fake.Sent);
        Assert.Equal("inventory.warehouses.v1.dlq", topic);
        Assert.Equal(LimitExceeded.Code, sent.Headers.GetString(MessageHeaders.ErrorCode));
        Assert.Equal(MessageHeaders.ErrorKinds.Permanent, sent.Headers.GetString(MessageHeaders.ErrorKind));
        Assert.Equal("1", sent.Headers.GetString(MessageHeaders.DeadLetterAttempts));
        Assert.Equal($"{LimitExceeded.Code}: The amount is over the limit.", sent.Headers.GetString(MessageHeaders.DeadLetterError));
        var errorId = sent.Headers.GetString(MessageHeaders.ErrorId);
        Assert.True(ErrorId.IsValid(errorId), errorId);
        // Warnings with the code and the same error id; a refusal is no Error line.
        Assert.Empty(_logger.Errors);
        var refused = Assert.Single(_logger.Entries, e => e.Message.Contains("was refused", StringComparison.Ordinal));
        Assert.Equal((LogLevel.Warning, LimitExceeded.Code, errorId), (refused.Level, refused.Scope[LogFields.ErrorCode], refused.Scope[LogFields.ErrorId]));
        Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.StartsWith("Dead-lettered WarehouseUpdated", StringComparison.Ordinal));
        // Nothing saved: no inbox row, so a replay from the dead-letter topic is handled normally.
        await using var scope = _services.Provider.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<TestDbContext>().Set<InboxMessage>().AnyAsync());
    }

    [Fact]
    public async Task A_transient_refusal_is_retried_and_dead_lettered_only_at_the_last_attempt()
    {
        var consumer = Consumer(maxAttempts: 3, refusal: Result.Failure(PlatformErrorCodes.Dependency.Unavailable.ToError(), LimitExceeded.ToError()));
        var message = Message();

        Assert.False(await consumer.HandleMessageAsync(message, attempt: 1, default));
        Assert.False(await consumer.TryDeadLetterAsync(message, attempt: 1, default));
        Assert.Empty(_producer.Fake.Sent);
        Assert.Empty(_logger.Errors);

        Assert.False(await consumer.HandleMessageAsync(message, attempt: 3, default));
        Assert.True(await consumer.TryDeadLetterAsync(message, attempt: 3, default));
        var (_, sent, _) = Assert.Single(_producer.Fake.Sent);
        Assert.Equal(PlatformErrorCodes.Dependency.Unavailable.Code, sent.Headers.GetString(MessageHeaders.ErrorCode));
        Assert.Equal(MessageHeaders.ErrorKinds.Transient, sent.Headers.GetString(MessageHeaders.ErrorKind));
    }

    [Fact]
    public async Task With_dead_lettering_off_a_permanent_refusal_is_retried()
    {
        var consumer = Consumer(maxAttempts: 0, refusal: Result.Failure(LimitExceeded.ToError()));

        Assert.False(await consumer.HandleMessageAsync(Message(), attempt: 1, default));

        Assert.Empty(_producer.Fake.Sent);
    }

    [Fact]
    public async Task A_handled_event_writes_its_inbox_row_and_nothing_to_the_dead_letter_topic()
    {
        var consumer = Consumer(maxAttempts: 3, refusal: Result.Success());

        Assert.True(await consumer.HandleMessageAsync(Message(), attempt: 1, default));

        Assert.Empty(_producer.Fake.Sent);
        await using var scope = _services.Provider.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<TestDbContext>().Set<InboxMessage>().AnyAsync());
    }

    [Fact]
    public async Task While_the_database_does_not_answer_the_message_is_never_dead_lettered()
    {
        var consumer = Consumer(maxAttempts: 3, databaseAnswers: false);
        var message = Message();

        Assert.False(await consumer.HandleMessageAsync(message, attempt: 50, default));
        Assert.False(await consumer.TryDeadLetterAsync(message, attempt: 50, default));

        Assert.Empty(_producer.Fake.Sent);
    }

    [Fact]
    public async Task When_the_dead_letter_send_fails_the_message_is_retried()
    {
        var consumer = Consumer(maxAttempts: 1);
        _producer.Fake.Fail = new ProduceException<string, string>(new Error(ErrorCode.Local_MsgTimedOut), new DeliveryResult<string, string>());

        Assert.False(await consumer.HandleMessageAsync(Message(), attempt: 1, default));
        Assert.False(await consumer.TryDeadLetterAsync(Message(), attempt: 1, default));
    }

    [Fact]
    public async Task Zero_max_attempts_never_dead_letters()
    {
        var consumer = Consumer(maxAttempts: 0);

        Assert.False(await consumer.TryDeadLetterAsync(Message(), attempt: 1_000, default));

        Assert.Empty(_producer.Fake.Sent);
    }

    private static readonly BB.Domain.ErrorCode LimitExceeded = new(
        PlatformErrorCodes.Dependency.Rejected.Code, "Test.LimitExceeded", BB.Domain.ErrorType.Unprocessable, null, "The amount is over the limit.");

    private FailingConsumer Consumer(int maxAttempts, bool databaseAnswers = true, Result? refusal = null) =>
        new(_services.ScopeFactory, _logger, maxAttempts, databaseAnswers, refusal);

    private static ConsumeResult<string, string> Message() => new()
    {
        Topic = FailingConsumer.TopicName,
        Partition = new Partition(2),
        Offset = new Offset(7),
        Message = new Message<string, string>
        {
            Key = "warehouse-1",
            Value = "{\"id\":1}",
            Headers = new Headers
            {
                { MessageHeaders.MessageId, Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()) },
                { MessageHeaders.EventType, Encoding.UTF8.GetBytes("WarehouseUpdated") },
            },
        },
    };

    /// <summary>Throws, or answers <paramref name="answer"/> (a handler's Result) when one is given.</summary>
    internal sealed class FailingConsumer(IServiceScopeFactory scopeFactory, ILogger logger, int maxAttempts, bool databaseAnswers, Result? answer = null)
        : KafkaInboxConsumer<TestDbContext>(
            scopeFactory,
            Options.Create(new KafkaOptions { BootstrapServers = "localhost:9092", ConsumerGroupId = "test-group", ConsumerMaxAttempts = maxAttempts }),
            TimeProvider.System,
            logger)
    {
        public const string TopicName = "inventory.warehouses.v1";

        protected override string Topic => TopicName;

        protected override Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken) =>
            answer is null ? throw new InvalidOperationException("bad payload") : Task.FromResult<InboxHandling>(answer);

        internal override Task<bool> DatabaseAnswersAsync(IServiceProvider services, CancellationToken cancellationToken) =>
            databaseAnswers ? base.DatabaseAnswersAsync(services, cancellationToken) : Task.FromResult(false);
    }
}
