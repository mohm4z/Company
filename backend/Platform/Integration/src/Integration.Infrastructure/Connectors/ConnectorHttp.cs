using Integration.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Infrastructure.Connectors;

/// <summary>
/// The HTTP client each connector gets in its <c>ConnectorContext</c>: one named client per connector. Every header is
/// redacted in the HTTP client's logs (API keys travel in headers). Phase I3 adds the connection's resilience pipeline
/// and the masking request/response logging handler (docs/plans/INTEGRATION-PLAN.md §6, §7).
/// </summary>
internal static class ConnectorHttp
{
    public static string ClientName(string connectorId) => $"connector:{connectorId}";

    public static void AddConnectorHttpClients(this IServiceCollection services, IConnectorCatalog catalog)
    {
        foreach (var connector in catalog.Connectors)
        {
            services.AddHttpClient(ClientName(connector.Id), client => client.Timeout = Timeout.InfiniteTimeSpan)
                .RedactLoggedHeaders(_ => true);
        }
    }
}
