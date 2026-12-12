using Microsoft.Extensions.DependencyInjection;

namespace Integration.Connectors.Abstractions.Registration;

/// <summary><c>services.AddConnector&lt;MockPartnerConnector&gt;()</c> in each Integration host (docs/plans/INTEGRATION-PLAN.md §6).</summary>
public static class ConnectorServiceCollectionExtensions
{
    public static IServiceCollection AddConnector<TConnector>(this IServiceCollection services)
        where TConnector : class, IConnector, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        var connector = new TConnector();
        var registrations = new List<HandlerRegistration>();
        connector.ConfigureServices(new ConnectorServices(services, connector.Descriptor.Id, registrations));
        services.AddSingleton(new RegisteredConnector(connector, registrations));
        return services;
    }
}

/// <summary>A connector and the handlers it registered; read by the connector registry.</summary>
public sealed record RegisteredConnector(IConnector Connector, IReadOnlyList<HandlerRegistration> Handlers)
{
    public ConnectorDescriptor Descriptor => Connector.Descriptor;
}
