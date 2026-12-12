using System.Diagnostics;
using System.Text.Json;
using BB.Messaging;
using BB.Messaging.Inbox;
using Integration.Application.Abstractions;
using Integration.Application.Features.AsyncRequests;
using Integration.Application.Features.Configuration;
using Integration.Contracts.Messaging;
using Integration.Contracts.Operations;
using Integration.Domain.AsyncRequests;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Integration.Infrastructure.Async;

/// <summary>
/// Reads <c>integration.requests.v1</c> (docs/plans/INTEGRATION-PLAN.md §8 steps 1-2): each request becomes one
/// <c>INT_ASYNC_REQUESTS</c> row in state <c>Pending</c>, saved with its inbox row, and only then is the offset stored, so
/// retries never block the partition (the pump runs them). A request id already stored is a duplicate and adds nothing.
/// </summary>
internal sealed class AsyncRequestConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> kafka,
    IntegrationAsyncOptions options,
    AsyncRequestSignal signal,
    TimeProvider timeProvider,
    ILogger<AsyncRequestConsumer> logger)
    : KafkaInboxConsumer<IntegrationDbContext>(scopeFactory, kafka, timeProvider, logger)
{
    protected override string Topic => options.RequestsTopic;

    protected override async Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (eventType != nameof(IntegrationRequestMessage))
        {
            return false;
        }

        var message = JsonSerializer.Deserialize<IntegrationRequestMessage>(payload, MessageHeaders.JsonOptions)
            ?? throw new JsonException("Empty IntegrationRequestMessage.");
        if (message.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(message.OperationId) || string.IsNullOrWhiteSpace(message.Caller))
        {
            throw new JsonException("An IntegrationRequestMessage needs requestId, operationId and caller.");
        }

        var db = services.GetRequiredService<IntegrationDbContext>();
        if (await db.AsyncRequests.AnyAsync(r => r.Id == message.RequestId, cancellationToken))
        {
            logger.LogInformation("Async request {RequestId} is already stored; duplicate ignored", message.RequestId);
            return true;
        }

        // Ordered per key unless the operation's policy on its connection says otherwise (§8 "Ordering").
        var ordered = true;
        if (IntegrationOperations.Find(message.OperationId) is { } operation)
        {
            var config = services.GetRequiredService<IConnectionConfigStore>();
            var binding = await config.GetBindingAsync(operation.CapabilityId, cancellationToken);
            var connection = binding is null ? null : await config.GetConnectionAsync(binding.ConnectionId, cancellationToken);
            ordered = connection?.PolicyFor(operation.Id).Ordered ?? true;
        }

        var now = services.GetRequiredService<IClock>().UtcNow;
        db.AsyncRequests.Add(AsyncRequest.Receive(
            message.RequestId, message.OperationId, message.Caller, message.Payload, Cut(message.CorrelationId, 100), Cut(message.OrderingKey, 200),
            ordered, Activity.Current?.Id is { Length: <= 64 } trace ? trace : null, now));
        return true;
    }

    protected override Task AfterSaveAsync(string eventType, IServiceProvider services, CancellationToken cancellationToken)
    {
        signal.Set();
        return Task.CompletedTask;
    }

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
