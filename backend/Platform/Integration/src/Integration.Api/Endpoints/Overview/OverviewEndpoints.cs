using System.Security.Claims;
using Integration.Api.Permissions;
using Integration.Application.Features.Callers;
using Integration.Application.Features.Invoke;
using Integration.Application.Features.Overview;
using Microsoft.Extensions.Options;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.Overview;

/// <summary>
/// The overview and the callers list (docs/plans/INTEGRATION-PLAN.md §11): read-only, for the Integrations module's first screen
/// and its Capabilities screen (§13).
/// </summary>
public static class OverviewEndpoints
{
    public static IEndpointRouteBuilder MapOverviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/integration/overview").WithTags("Overview")
            .MapGet("/", async (ClaimsPrincipal user, IPermissionChecker permissions, GetOverviewQueryHandler handler, CancellationToken ct) =>
                TypedResults.Ok(await handler.Handle(IntegrationPermissions.IntegrationAccessOf(permissions, user), ct)))
            .WithName("GetOverview")
            .WithSummary("Every connection at a glance")
            .WithDescription("Per connection: enabled, health (from the last call or test and the circuit state seen in the calls log of every "
                + "pod), calls and failures in the last 24 hours, async requests WaitingRetry / Paused / Failed, failed inbound messages of its "
                + "connector's partners, badges (disabled, circuitOpen, notBound) and the actions the caller may take. Totals cover requests "
                + "and messages without a connection too.")
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        app.MapGroup("/integration/callers").WithTags("Callers")
            .MapGet("/", (IOptionsMonitor<IntegrationCallerOptions> callers, ListCallersQueryHandler handler) => TypedResults.Ok(handler.Handle(callers.CurrentValue)))
            .WithName("ListCallers")
            .WithSummary("Machine clients that may use Integration, and their capabilities")
            .WithDescription("Read-only, from this deployment's Integration:Callers settings (changed in configuration, not here). "
                + "`unknownCapabilities` are configured ids the contract does not have; `resultsTopic` is where the caller's async results go.")
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        return app;
    }
}
