using Google.Protobuf;
using BB.Grpc.Client;
using BB.Messaging;
using Integration.Contracts;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Platform.Integration.Client;

public static class IntegrationClientExtensions
{
    /// <summary>The BB.Grpc target name: settings in <c>Grpc:Clients:integration</c>.</summary>
    public const string Target = "integration";

    /// <summary>The audience of Integration's service tokens.</summary>
    public const string Audience = "integration";

    /// <summary>The scope of the capability services.</summary>
    public const string Scope = "integration.invoke";

    /// <summary>
    /// Integration's capabilities for this service (docs/plans/INTEGRATION-PLAN.md §7): <see cref="IIntegrationClient"/> over
    /// the generated gRPC clients, registered through BB.Grpc's <c>AddPlatformGrpcClient</c>, so every call goes
    /// round-robin over every Integration.Api pod (<c>Grpc:Clients:integration:Address = dns:///...</c>) with this
    /// service's token (<c>ServiceClient</c> section; its machine client needs the <c>integration.invoke</c> scope and an
    /// entry in Integration's <c>Integration:Callers</c>).
    /// </summary>
    public static IServiceCollection AddPlatformIntegrationClient(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddPlatformGrpcClient<PartyVerification.PartyVerificationClient>(Target, Audience, Scope);
        services.AddOptions<IntegrationClientOptions>()
            .Bind(configuration.GetSection(IntegrationClientOptions.SectionName))
            .PostConfigure(options =>
            {
                options.Caller ??= configuration["ServiceClient:ClientId"];
                if (options.ResultsTopic is null && !string.IsNullOrWhiteSpace(options.Caller))
                {
                    options.ResultsTopic = Topics.ResultsFor(Topics.ServiceOf(options.Caller));
                }
            });
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddTransient<SyncInvocation>();
        services.TryAddTransient<IPartyVerificationClient, PartyVerificationFacade>();
        services.TryAddScoped<AsyncEnqueuer>();
        services.TryAddScoped<IIntegrationClient, IntegrationClient>();
        return services;
    }

    /// <summary>
    /// Reads this service's results topic (<c>integration.results.&lt;service&gt;.v1</c>, docs/plans/INTEGRATION-PLAN.md §8) with
    /// the inbox of <typeparamref name="TDbContext"/> (it must apply <c>InboxMessageConfiguration</c>), consumer group
    /// <c>Kafka:ConsumerGroupId</c>. Register the handlers with <see cref="AddIntegrationResultHandler{THandler}"/>.
    /// </summary>
    public static IServiceCollection AddIntegrationResults<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        services.TryAddScoped<AfterSaveSlot>();
        services.AddKafkaConsumer<IntegrationResultConsumer<TDbContext>>();
        return services;
    }

    /// <summary>
    /// Handles the results of async operation <paramref name="operationId"/> with <typeparamref name="THandler"/> (an
    /// <see cref="IIntegrationResultHandler{TResult}"/> of the operation's result message), scoped per message.
    /// </summary>
    public static IServiceCollection AddIntegrationResultHandler<THandler>(this IServiceCollection services, string operationId)
        where THandler : class
    {
        var operation = IntegrationOperations.Get(operationId);
        if (operation.Mode != OperationMode.Async || operation.ResultType is null)
        {
            throw new ArgumentException($"'{operationId}' is not an async operation with a result message.", nameof(operationId));
        }

        var expected = typeof(IIntegrationResultHandler<>).MakeGenericType(operation.ResultType);
        if (!expected.IsAssignableFrom(typeof(THandler)))
        {
            throw new ArgumentException($"{typeof(THandler).Name} must implement IIntegrationResultHandler<{operation.ResultType.Name}> for '{operationId}'.");
        }

        if (services.Any(d => d.ImplementationInstance is IntegrationResultHandlerRegistration r && r.OperationId == operationId))
        {
            throw new InvalidOperationException($"A result handler for '{operationId}' is already registered.");
        }

        services.AddScoped<THandler>();
        services.AddSingleton(new IntegrationResultHandlerRegistration(operationId, typeof(THandler), operation.ResultType));
        return services;
    }

    /// <summary>
    /// Subscribes to inbound partner events of <paramref name="capabilityId"/> (docs/plans/INTEGRATION-PLAN.md §9 step 6): each
    /// <typeparamref name="TEvent"/> on <c>integration.inbound.&lt;capability&gt;.v1</c> goes to <typeparamref name="THandler"/>
    /// (scoped per message) inside the service's inbox (<typeparamref name="TDbContext"/>, consumer group
    /// <c>Kafka:ConsumerGroupId</c>). Needs Kafka messaging registered (<c>AddKafkaMessaging</c>).
    /// </summary>
    public static IServiceCollection AddIntegrationInboundHandler<TEvent, THandler, TDbContext>(this IServiceCollection services, string capabilityId)
        where TEvent : class, IMessage<TEvent>, new()
        where THandler : class, IIntegrationInboundHandler<TEvent>
        where TDbContext : DbContext
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capabilityId);
        if (services.Any(d => d.ServiceType == typeof(IntegrationInboundRegistration<TEvent>)))
        {
            throw new InvalidOperationException($"An inbound handler for {typeof(TEvent).Name} is already registered.");
        }

        services.TryAddScoped<AfterSaveSlot>();
        services.AddSingleton(new IntegrationInboundRegistration<TEvent>(capabilityId));
        services.AddScoped<IIntegrationInboundHandler<TEvent>, THandler>();
        services.AddKafkaConsumer<IntegrationInboundConsumer<TDbContext, TEvent>>();
        return services;
    }
}
