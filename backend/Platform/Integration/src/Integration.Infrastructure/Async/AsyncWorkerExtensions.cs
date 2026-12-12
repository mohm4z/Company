using BB.Application.Security;
using BB.Messaging;
using Integration.Infrastructure.Inbound;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Integration.Infrastructure.Async;

public static class AsyncWorkerExtensions
{
    /// <summary>
    /// Integration.Worker only (docs/plans/INTEGRATION-PLAN.md D21, §8, §9): the consumer of async requests, the retry pump and
    /// the inbound pump.
    /// Call after <c>AddIntegrationInfrastructure</c>.
    /// </summary>
    public static IServiceCollection AddIntegrationAsyncWorker(this IServiceCollection services, IConfiguration configuration)
    {
        // The worker has no signed-in user: whatever it writes is by the system (audit actor "system").
        services.TryAddScoped<ICurrentUser, NoCurrentUser>();
        services.AddSingleton<AsyncRequestSignal>();
        services.AddScoped<AsyncInvoker>();
        services.AddScoped<AsyncRequestLeases>();
        services.AddScoped<AsyncRequestProcessor>();
        services.AddHostedService<AsyncRequestPump>();
        services.AddKafkaConsumer<AsyncRequestConsumer>();

        // The inbound pump (§9 step 5): stored partner webhooks → internal events through the outbox.
        services.AddSingleton(configuration.GetSection(IntegrationInboundOptions.SectionName).Get<IntegrationInboundOptions>() ?? new IntegrationInboundOptions());
        services.AddScoped<InboundMapper>();
        services.AddScoped<InboundBatch>();
        services.AddHostedService<InboundPump>();

        // integration_async_pending / integration_inbound_failed_current (§15, I9).
        services.AddHostedService<IntegrationBacklogMonitor>();
        return services;
    }
}

/// <summary>The worker's <see cref="ICurrentUser"/>: nobody is signed in, so the audit actor is the system.</summary>
internal sealed class NoCurrentUser : ICurrentUser
{
    public bool IsAuthenticated => false;

    public Guid? UserId => null;

    public string? Name => null;

    public string? Email => null;

    public string? UserName => null;

    public string? SessionId => null;
}
