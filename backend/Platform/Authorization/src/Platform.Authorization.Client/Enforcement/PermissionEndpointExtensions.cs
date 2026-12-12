using BB.Security.ServiceCallers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;

namespace Platform.Authorization.Client.Enforcement;

/// <summary><c>.RequirePermission(...)</c> for minimal-API endpoints and groups (docs/plans/AUTH-PLAN.md §7, enforcement).</summary>
public static class PermissionEndpointExtensions
{
    /// <summary>
    /// The endpoint needs a valid token and at least one of <paramref name="permissions"/>: otherwise <c>401</c> (no or
    /// bad token) or <c>403</c> (missing permission, unknown user, cache still loading). Several calls on the same
    /// endpoint (e.g. group + endpoint) must all be satisfied.
    /// </summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, params string[] permissions)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization(new HasPermissionAttribute(permissions));
        builder.WithMetadata(new ProducesResponseTypeMetadata(StatusCodes.Status401Unauthorized, typeof(ProblemDetails), ["application/problem+json"]));
        builder.WithMetadata(new ProducesResponseTypeMetadata(StatusCodes.Status403Forbidden, typeof(ProblemDetails), ["application/problem+json"]));
        return builder;
    }

    /// <summary>The permissions an endpoint requires (from <see cref="HasPermissionAttribute"/>), for checks and tests.</summary>
    public static IReadOnlyList<string> GetRequiredPermissions(this Endpoint endpoint) =>
        [.. endpoint.Metadata.GetOrderedMetadata<HasPermissionAttribute>().SelectMany(a => a.Permissions)];

    /// <summary>
    /// Startup guard: throws when an endpoint mapped so far neither requires a permission, nor is explicitly public
    /// (<c>AllowAnonymous()</c>, e.g. health and the OpenAPI document), nor is an internal endpoint for service callers
    /// only (<c>RequireServiceCaller(scope)</c>, the gRPC services: docs/plans/INTEGRATION-PLAN.md §5.1). Call it after mapping every endpoint, so a new
    /// endpoint without <c>.RequirePermission(...)</c> stops the service instead of being open to every signed-in user.
    /// </summary>
    public static void VerifyEveryEndpointRequiresAPermission(this IEndpointRouteBuilder app)
    {
        var unprotected = app.DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null
                && e.Metadata.GetMetadata<HasPermissionAttribute>() is null
                && e.Metadata.GetMetadata<RequireServiceCallerAttribute>() is null)
            .Select(e => e.DisplayName ?? e.RoutePattern.RawText)
            .ToList();
        if (unprotected.Count > 0)
        {
            throw new InvalidOperationException(
                "Every endpoint must require a permission (.RequirePermission(...)) or be public (.AllowAnonymous()). Missing: "
                + string.Join(", ", unprotected));
        }
    }
}
