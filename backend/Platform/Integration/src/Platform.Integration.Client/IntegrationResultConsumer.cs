using System.Reflection;
using System.Text.Json;
using BB.Messaging;
using BB.Messaging.Inbox;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Integration.Contracts.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Platform.Integration.Client;

/// <summary>One registered result handler: the operation it handles and its handler and result types.</summary>
internal sealed record IntegrationResultHandlerRegistration(string OperationId, Type HandlerType, Type ResultType);

/// <summary>
/// Reads this service's results topic (<c>integration.results.&lt;service&gt;.v1</c>, docs/plans/INTEGRATION-PLAN.md §8), with
/// the inbox de-duplication, retries and dead-lettering of <see cref="KafkaInboxConsumer{TDbContext}"/>, and hands each
/// result to the handler registered for its operation. A result of an operation without a handler is skipped.
/// </summary>
internal sealed class IntegrationResultConsumer<TDbContext>(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> kafka,
    IOptions<IntegrationClientOptions> client,
    IEnumerable<IntegrationResultHandlerRegistration> registrations,
    TimeProvider timeProvider,
    ILogger<IntegrationResultConsumer<TDbContext>> logger)
    : KafkaInboxConsumer<TDbContext>(scopeFactory, kafka, timeProvider, logger)
    where TDbContext : DbContext
{
    private static readonly MethodInfo DispatchMethod =
        typeof(IntegrationResultConsumer<TDbContext>).GetMethod(nameof(DispatchAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly Dictionary<string, IntegrationResultHandlerRegistration> _handlers =
        registrations.ToDictionary(r => r.OperationId, StringComparer.Ordinal);

    protected override string Topic => client.Value.ResultsTopic
        ?? throw new InvalidOperationException("Integration:Client:ResultsTopic could not be worked out: set Integration:Client:Caller or ServiceClient:ClientId.");

    protected override async Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (eventType != nameof(IntegrationResultMessage))
        {
            return false;
        }

        var message = JsonSerializer.Deserialize<IntegrationResultMessage>(payload, MessageHeaders.JsonOptions)
            ?? throw new JsonException("Empty IntegrationResultMessage.");
        if (!_handlers.TryGetValue(message.OperationId, out var registration))
        {
            return false;
        }

        var after = await ((Task<Func<CancellationToken, Task>>)DispatchMethod.MakeGenericMethod(registration.ResultType)
            .Invoke(null, [registration, message, services, cancellationToken])!);
        services.GetRequiredService<AfterSaveSlot>().Action = after;
        return true;
    }

    protected override Task AfterSaveAsync(string eventType, IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<AfterSaveSlot>().Action?.Invoke(cancellationToken) ?? Task.CompletedTask;

    /// <summary>For tests: one message through <see cref="HandleAsync"/> and <see cref="AfterSaveAsync"/> without Kafka or a database.</summary>
    internal async Task<bool> HandleForTestsAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        var known = (await HandleAsync(eventType, payload, services, cancellationToken)).Known;
        if (known)
        {
            await AfterSaveAsync(eventType, services, cancellationToken);
        }

        return known;
    }

    private static async Task<Func<CancellationToken, Task>> DispatchAsync<TResult>(
        IntegrationResultHandlerRegistration registration, IntegrationResultMessage message, IServiceProvider services, CancellationToken cancellationToken)
        where TResult : class, IMessage<TResult>
    {
        TResult? value = null;
        if (message.Payload is { Length: > 0 } json)
        {
            var descriptor = (MessageDescriptor)typeof(TResult).GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            value = (TResult)JsonParser.Default.Parse(json, descriptor);
        }

        var result = new IntegrationAsyncResult<TResult>(
            message.RequestId, message.OperationId, message.CorrelationId, IntegrationAsyncResult<TResult>.Parse(message.Outcome), value,
            message.ErrorId, message.RejectionCode, message.Detail, message.Attempts, message.CompletedAtUtc);
        var handler = (IIntegrationResultHandler<TResult>)services.GetRequiredService(registration.HandlerType);
        await handler.HandleAsync(result, cancellationToken);
        return token => handler.AfterSaveAsync(result, token);
    }
}

/// <summary>Carries the handled result's after-save step from HandleAsync to AfterSaveAsync (same message scope).</summary>
internal sealed class AfterSaveSlot
{
    public Func<CancellationToken, Task>? Action { get; set; }
}
