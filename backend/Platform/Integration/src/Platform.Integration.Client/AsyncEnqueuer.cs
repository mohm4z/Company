using BB.Application.Messaging;
using Google.Protobuf;
using Integration.Contracts.Messaging;
using Integration.Contracts.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Platform.Integration.Client;

/// <summary>Writes async requests to the calling service's outbox (docs/plans/INTEGRATION-PLAN.md §8 "Caller").</summary>
internal sealed class AsyncEnqueuer(IServiceProvider services, IOptions<IntegrationClientOptions> options, TimeProvider time)
{
    public Guid Enqueue<TRequest>(string operationId, TRequest request, EnqueueOptions enqueue)
        where TRequest : class, IMessage<TRequest>
    {
        ArgumentNullException.ThrowIfNull(request);
        var operation = IntegrationOperations.Get(operationId);
        if (operation.Mode != OperationMode.Async)
        {
            throw new ArgumentException($"'{operationId}' is a {operation.Mode} operation; call it through its capability facade.", nameof(operationId));
        }

        if (operation.RequestType is { } expected && expected != typeof(TRequest))
        {
            throw new ArgumentException($"'{operationId}' takes a {expected.Name}, not a {typeof(TRequest).Name}.", nameof(request));
        }

        var caller = options.Value.Caller;
        if (string.IsNullOrWhiteSpace(caller))
        {
            throw new InvalidOperationException("Integration:Client:Caller (or ServiceClient:ClientId) is not configured: async requests need the caller's machine client id.");
        }

        var outbox = services.GetService<IOutbox>()
            ?? throw new InvalidOperationException("EnqueueAsync needs this service's transactional outbox (BB.Messaging AddKafkaOutbox).");
        var requestId = Guid.NewGuid();
        var message = new IntegrationRequestMessage(
            requestId, operationId, caller, enqueue.CorrelationId, enqueue.OrderingKey, JsonFormatter.Default.Format(request),
            time.GetUtcNow().UtcDateTime);
        outbox.Enqueue(options.Value.RequestsTopic, enqueue.OrderingKey ?? requestId.ToString(), message);
        return requestId;
    }
}
