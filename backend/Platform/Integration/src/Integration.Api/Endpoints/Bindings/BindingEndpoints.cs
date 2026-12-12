using System.ComponentModel;
using System.Security.Claims;
using Integration.Api.Http;
using Integration.Api.Permissions;
using Integration.Api.Requests;
using Integration.Application.Features.Access;
using Integration.Application.Features.Bindings;
using Integration.Application.Features.Bindings.Commands.SetBinding;
using Integration.Application.Features.Bindings.Queries.ListBindings;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.Bindings;

/// <summary>Which connection serves each capability (docs/plans/INTEGRATION-PLAN.md D4, §11).</summary>
public static class BindingEndpoints
{
    public static IEndpointRouteBuilder MapBindingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/integration/bindings").WithTags("Bindings");

        group.MapGet("/", async (ClaimsPrincipal user, IPermissionChecker permissions, ListBindingsQueryHandler handler, CancellationToken ct) =>
            {
                var access = IntegrationPermissions.IntegrationAccessOf(permissions, user);
                IReadOnlyList<BindingDto> bindings = [.. (await handler.Handle(ct)).Select(b => IntegrationActions.For(b, access))];
                return TypedResults.Ok(bindings);
            })
            .WithName("ListBindings")
            .WithSummary("List the capabilities and their bindings")
            .WithDescription("Every capability of the contract, with its operations and the connection bound to it (connectionId null: not bound).")
            .Produces<IReadOnlyList<BindingDto>>()
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapPut("/{capabilityId}", SetBinding)
            .WithName("SetBinding")
            .WithSummary("Bind a capability to a connection")
            .WithDescription("The connection's connector must implement the capability. If-Match: the binding's version; omit it only "
                + "when the capability is not bound yet. Every pod uses the new binding within about a second.")
            .WithIfMatch(required: false)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        return app;
    }

    private static async Task<Results<Ok<BindingDto>, ProblemHttpResult>> SetBinding(
        [Description("Capability id, e.g. party-verification.")] string capabilityId, SetBindingRequest request, HttpContext http,
        IPermissionChecker permissions, SetBindingCommandHandler handler, ListBindingsQueryHandler read, CancellationToken cancellationToken)
    {
        var (version, problem) = Preconditions.ReadIfMatch(http.Request);
        if (problem is not null)
        {
            return problem;
        }

        var result = await handler.Handle(new SetBindingCommand(capabilityId, request.ConnectionId, request.Enabled, version), cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        var binding = await read.Handle(capabilityId, cancellationToken);
        if (binding.IsFailure)
        {
            return binding.ToHttpProblem();
        }

        if (binding.Value.Version is { } current)
        {
            http.Response.SetETag(current);
        }

        return TypedResults.Ok(IntegrationActions.For(binding.Value, IntegrationPermissions.IntegrationAccessOf(permissions, http.User)));
    }
}
