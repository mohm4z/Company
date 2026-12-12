using Integration.Application.Features.AsyncRequests.Commands;
using Integration.Application.Features.Callers;
using Integration.Application.Features.Overview;
using Integration.Application.Features.AsyncRequests.Queries;
using Integration.Application.Abstractions;
using Integration.Application.Features.Bindings.Commands.SetBinding;
using Integration.Application.Features.Bindings.Queries.ListBindings;
using Integration.Application.Features.Calls.Queries.GetCall;
using Integration.Application.Features.Calls.Queries.ListCalls;
using Integration.Application.Features.Connections.Commands.SetConnectionEnabled;
using Integration.Application.Features.Connections.Commands.SetConnectionPolicy;
using Integration.Application.Features.Connections.Commands.SetConnectionSecret;
using Integration.Application.Features.Connections.Commands.TestConnection;
using Integration.Application.Features.Connections.Commands.UpdateConnectionSettings;
using Integration.Application.Features.Connections.Queries.GetConnection;
using Integration.Application.Features.Connections.Queries.GetEffectiveConnection;
using Integration.Application.Features.Connections.Queries.ListConnections;
using Integration.Application.Features.Connectors.Queries.ListConnectors;
using Integration.Application.Features.Invoke;
using Integration.Application.Features.Maintenance;
using Integration.Application.Features.Secrets.Commands.ReEncryptSecrets;
using Integration.Contracts.V1;
using Integration.Application.Features.Inbound;
using Integration.Application.Features.Partners;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Application;

/// <summary>Registers the Integration use-case handlers.</summary>
public static class DependencyInjection
{
    /// <param name="enforceAllowedHosts">Settings URLs must use the connector's allowed hosts: true outside Development.</param>
    public static IServiceCollection AddIntegrationApplication(this IServiceCollection services, bool enforceAllowedHosts)
    {
        services.AddSingleton(new IntegrationApplicationOptions { EnforceAllowedHosts = enforceAllowedHosts });

        services.AddScoped<ListConnectorsQueryHandler>();
        // Retention use cases, run by Integration.Worker's purge jobs (phase I9).
        services.AddScoped<PurgeCallsCommandHandler>();
        services.AddScoped<PurgeHistoryCommandHandler>();
        services.AddScoped<PurgeMessagesCommandHandler>();
        services.AddScoped<ListConnectionsQueryHandler>();
        services.AddScoped<GetConnectionQueryHandler>();
        services.AddScoped<GetEffectiveConnectionQueryHandler>();
        services.AddScoped<UpdateConnectionSettingsCommandHandler>();
        services.AddScoped<SetConnectionPolicyCommandHandler>();
        services.AddScoped<SetConnectionSecretCommandHandler>();
        services.AddScoped<SetConnectionEnabledCommandHandler>();
        services.AddScoped<TestConnectionCommandHandler>();
        services.AddScoped<ListBindingsQueryHandler>();
        services.AddScoped<SetBindingCommandHandler>();
        services.AddScoped<ReEncryptSecretsCommandHandler>();
        services.AddScoped<ListCallsQueryHandler>();
        services.AddScoped<GetCallQueryHandler>();
        services.AddScoped<ListAsyncRequestsQueryHandler>();
        services.AddScoped<GetOverviewQueryHandler>();
        services.AddScoped<ListCallersQueryHandler>();
        services.AddScoped<GetAsyncRequestQueryHandler>();
        services.AddScoped<ReplayAsyncRequestCommandHandler>();
        services.AddScoped<CancelAsyncRequestCommandHandler>();
        services.AddScoped<ListPartnersQueryHandler>();
        services.AddScoped<GetPartnerQueryHandler>();
        services.AddScoped<PutPartnerCommandHandler>();
        services.AddScoped<SetPartnerEnabledCommandHandler>();
        services.AddScoped<CreatePartnerKeyCommandHandler>();
        services.AddScoped<RevokePartnerKeyCommandHandler>();
        services.AddScoped<ListInboundMessagesQueryHandler>();
        services.AddScoped<GetInboundMessageQueryHandler>();
        services.AddScoped<ReplayInboundMessageCommandHandler>();

        // The capability contracts' request checks (step 3 of the sync pipeline).
        services.AddSingleton<ISyncRequestValidator<VerifyRequest>, VerifyRequestValidator>();
        return services;
    }
}
