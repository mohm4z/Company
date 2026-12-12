using BB.Domain.Errors;
using BB.Observability.Errors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Platform.Authorization.Client.Enforcement;

namespace Platform.Authorization.Client.Endpoints;

/// <summary>
/// Optional <c>GET /me/permissions</c>: the signed-in user's permissions as this service sees them (sorted). Needs only a
/// valid token. <c>503</c> <c>INT-PLT-0001</c> while the cache is still loading. Web.Bff serves the SPA's list through <c>/bff/auth/me</c>.
/// </summary>
public static class MePermissionsEndpoint
{
    public static RouteHandlerBuilder MapMePermissions(this IEndpointRouteBuilder app, string pattern = "/me/permissions") =>
        app.MapGet(pattern, Handle)
            .RequireAuthorization()
            .WithName("GetMyPermissions")
            .WithSummary("The signed-in user's permissions")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

    private static Results<Ok<IReadOnlyList<string>>, ProblemHttpResult> Handle(HttpContext http, IPermissionChecker checker) =>
        checker.IsReady
            ? TypedResults.Ok<IReadOnlyList<string>>([.. checker.GetPermissions(http.User).Order(StringComparer.Ordinal)])
            : TypedResults.Problem(ErrorProblems.Create(PlatformErrorCodes.Dependency.Unavailable.ToError()));
}
