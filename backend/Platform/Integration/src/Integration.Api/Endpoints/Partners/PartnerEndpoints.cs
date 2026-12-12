using System.ComponentModel;
using System.Security.Claims;
using Integration.Api.Http;
using Integration.Api.Permissions;
using Integration.Api.Requests;
using Integration.Application.Features.Access;
using Integration.Application.Features.Partners;
using Integration.Domain.Partners;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.Partners;

/// <summary>
/// Partners and their keys (docs/plans/INTEGRATION-PLAN.md §9, §11, §14). Reads need View (or Manage); partner changes Manage;
/// keys ManageSecrets. A key's secret is returned once, by its creation, and never again. Every change is audited and
/// reaches every Gateway pod within about a second.
/// </summary>
public static class PartnerEndpoints
{
    public static IEndpointRouteBuilder MapPartnerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/integration/partners").WithTags("Partners");

        group.MapGet("/", ListPartners)
            .WithName("ListPartners")
            .WithSummary("List the partners with their keys (no secrets)")
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapGet("/{id}", GetPartner)
            .WithName("GetPartner")
            .WithSummary("Get a partner with its keys (no secrets)")
            .WithDescription("The ETag header is the version for If-Match.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapPut("/{id}", PutPartner)
            .WithName("PutPartner")
            .WithSummary("Create or change a partner")
            .WithDescription("Without If-Match a missing partner is created (201, disabled, no keys); an existing partner needs "
                + "If-Match (428 without it). Allowed events and queries must be ones the connector declares.")
            .WithIfMatch(required: false)
            .Produces<PartnerDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        group.MapPost("/{id}/enable", (string id, HttpContext http, SetPartnerEnabledCommandHandler handler, GetPartnerQueryHandler read, CancellationToken ct)
                => SetEnabled(id, true, http, handler, read, ct))
            .WithName("EnablePartner")
            .WithSummary("Enable a partner")
            .WithRequiredIdempotencyKey()
            .WithIfMatch()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        group.MapPost("/{id}/disable", (string id, HttpContext http, SetPartnerEnabledCommandHandler handler, GetPartnerQueryHandler read, CancellationToken ct)
                => SetEnabled(id, false, http, handler, read, ct))
            .WithName("DisablePartner")
            .WithSummary("Disable a partner")
            .WithDescription("Its webhooks and queries get 401 on every Gateway pod within about a second.")
            .WithRequiredIdempotencyKey()
            .WithIfMatch()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        // No Idempotency-Key here: BB.Web keeps the first response of a key for 24 h, and this response holds the secret.
        group.MapPost("/{id}/keys", CreateKey)
            .WithName("CreatePartnerKey")
            .WithSummary("Create a partner key (the secret is shown once)")
            .WithDescription("Returns the key id (sent by the partner in X-Partner-Key) and its secret (the HMAC key). The secret "
                + "is stored encrypted and never returned again. At most two active keys (409): revoke the old one after a rotation. "
                + "Not idempotent on purpose: a retried request makes another key; revoke the extra one.")
            .Produces<CreatedPartnerKeyDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(IntegrationPermissions.ManageSecrets);

        group.MapPost("/{id}/keys/{keyId}/revoke", RevokeKey)
            .WithName("RevokePartnerKey")
            .WithSummary("Revoke a partner key")
            .WithDescription("Signatures made with it get 401 on every Gateway pod within about a second. 409 when already revoked.")
            .WithRequiredIdempotencyKey()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(IntegrationPermissions.ManageSecrets);

        return app;
    }

    private static async Task<Ok<IReadOnlyList<PartnerDto>>> ListPartners(
        ClaimsPrincipal user, IPermissionChecker permissions, ListPartnersQueryHandler handler, CancellationToken cancellationToken)
    {
        var access = IntegrationPermissions.IntegrationAccessOf(permissions, user);
        IReadOnlyList<PartnerDto> partners = [.. (await handler.Handle(cancellationToken)).Select(p => IntegrationActions.For(p, access))];
        return TypedResults.Ok(partners);
    }

    private static async Task<Results<Ok<PartnerDto>, ProblemHttpResult>> GetPartner(
        [Description("Partner id.")] string id, HttpContext http, IPermissionChecker permissions, GetPartnerQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(id, cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        http.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(IntegrationActions.For(result.Value, IntegrationPermissions.IntegrationAccessOf(permissions, http.User)));
    }

    private static async Task<Results<Ok<PartnerDto>, Created<PartnerDto>, ProblemHttpResult>> PutPartner(
        [Description("Partner id: lower case letters, digits, hyphens and dots.")] string id, PutPartnerRequest request, HttpContext http,
        IPermissionChecker permissions, PutPartnerCommandHandler handler, GetPartnerQueryHandler read, CancellationToken cancellationToken)
    {
        var (version, problem) = Preconditions.ReadIfMatch(http.Request);
        if (problem is not null)
        {
            return problem;
        }

        var result = await handler.Handle(
            new PutPartnerCommand(
                id, request.ConnectorId ?? string.Empty, request.Name, request.AllowedEvents ?? [], request.AllowedQueries ?? [], request.IpAllowList ?? [],
                request.RateLimitPerMinute ?? PartnerErrors.DefaultRateLimitPerMinute, version),
            cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        var current = await read.Handle(id, cancellationToken);
        if (current.IsFailure)
        {
            return current.ToHttpProblem();
        }

        http.Response.SetETag(current.Value.Version);
        var partner = IntegrationActions.For(current.Value, IntegrationPermissions.IntegrationAccessOf(permissions, http.User));
        return result.Value
            ? TypedResults.Created($"/integration/partners/{id}", partner)
            : TypedResults.Ok(partner);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SetEnabled(
        string id, bool enabled, HttpContext http, SetPartnerEnabledCommandHandler handler, GetPartnerQueryHandler read, CancellationToken cancellationToken)
    {
        var (version, problem) = Preconditions.ReadIfMatch(http.Request);
        if (problem is not null)
        {
            return problem;
        }

        var result = await handler.Handle(new SetPartnerEnabledCommand(id, enabled, version), cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        var current = await read.Handle(id, cancellationToken);
        if (current.IsSuccess)
        {
            http.Response.SetETag(current.Value.Version);
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<Created<CreatedPartnerKeyDto>, ProblemHttpResult>> CreateKey(
        [Description("Partner id.")] string id, CreatePartnerKeyRequest? request, HttpContext http, CreatePartnerKeyCommandHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(id, request?.ExpiresAtUtc, cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        // The secret must not be kept by any cache between here and the operator.
        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Created($"/integration/partners/{id}", result.Value);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> RevokeKey(
        [Description("Partner id.")] string id, [Description("Key id.")] string keyId, RevokePartnerKeyCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(id, keyId, cancellationToken);
        return result.IsSuccess ? TypedResults.NoContent() : result.ToHttpProblem();
    }
}
