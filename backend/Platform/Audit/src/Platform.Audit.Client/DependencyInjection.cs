using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit.Client.Capture;
using Platform.Audit.Client.Configuration;
using Platform.Audit.Client.Outbox;
using Platform.Audit.Client.Recording;

namespace Platform.Audit.Client;

/// <summary>
/// Adds automatic audit of data changes to a service (docs/plans/AUDIT-PLAN.md §5):
/// <code>
/// services.AddPlatformAudit(configuration, serviceName: "Sales");
/// services.AddDbContext&lt;SalesDbContext&gt;((sp, options) => options.UseOracle(...)
///     .AddInterceptors(sp.GetRequiredService&lt;AuditSaveChangesInterceptor&gt;(), sp.GetRequiredService&lt;OutboxSaveChangesInterceptor&gt;()));
/// </code>
/// The audit interceptor goes before the outbox one, so the outbox publisher is woken for the audit entries too. The
/// context must have the outbox (<c>OutboxMessageConfiguration</c> and <c>AddKafkaOutbox</c>). Entities are audited only
/// when marked (<see cref="AuditableAttribute"/> or <c>IsAuditable()</c>).
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddPlatformAudit(this IServiceCollection services, IConfiguration configuration, string serviceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        services.AddOptions<AuditClientOptions>()
            .Bind(configuration.GetSection(AuditClientOptions.SectionName))
            .Configure(options => options.ServiceName = serviceName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ChangeExtractor>();
        services.TryAddSingleton<AuditOutboxWriter>();

        // Scoped: it reads the current user of the request (ICurrentUser) when the change is saved.
        services.TryAddScoped<AuditSaveChangesInterceptor>();
        // Explicit entries (operator actions that are not entity changes), same actor and outbox rules.
        services.TryAddScoped<AuditRecorder>();
        return services;
    }
}
