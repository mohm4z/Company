using Integration.Api.Permissions;
using Integration.Application.Features.Connectors;
using Integration.Application.Features.Connectors.Queries.ListConnectors;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.Connectors;

/// <summary>The connector catalog (from code).</summary>
public static class ConnectorEndpoints
{
    public static IEndpointRouteBuilder MapConnectorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/integration/connectors").WithTags("Connectors")
            .MapGet("/", (ListConnectorsQueryHandler handler) => TypedResults.Ok(handler.Handle()))
            .WithName("ListConnectors")
            .WithSummary("List the connectors")
            .WithDescription("The connectors built into Integration: capabilities and operations (with their mode), the settings "
                + "JSON Schema (drives the settings form), secret names, inbound events and queries.")
            .Produces<IReadOnlyList<ConnectorDto>>()
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);
        return app;
    }
}
