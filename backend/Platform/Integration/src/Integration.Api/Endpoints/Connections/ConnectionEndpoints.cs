using System.ComponentModel;
using System.Security.Claims;
using Integration.Api.Http;
using Integration.Api.Permissions;
using Integration.Api.Requests;
using Integration.Application.Features.Connections;
using Integration.Application.Features.Connections.Commands.SetConnectionEnabled;
using Integration.Application.Features.Connections.Commands.SetConnectionPolicy;
using Integration.Application.Features.Connections.Commands.SetConnectionSecret;
using Integration.Application.Features.Connections.Commands.TestConnection;
using Integration.Application.Features.Connections.Commands.UpdateConnectionSettings;
using Integration.Application.Features.Connections.Queries.GetConnection;
using Integration.Application.Features.Connections.Queries.GetEffectiveConnection;
using Integration.Application.Features.Connections.Queries.ListConnections;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.Connections;

/// <summary>
/// Connections (docs/plans/INTEGRATION-PLAN.md §11): settings, policies, write-only secrets, enable/disable, test. Reads need
/// View (or Manage); changes Manage; secrets ManageSecrets. Every change needs <c>If-Match</c> and every POST an
/// <c>Idempotency-Key</c>; responses that carry a connection carry its <c>ETag</c>.
/// </summary>
public static class ConnectionEndpoints
{
    public static IEndpointRouteBuilder MapConnectionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/integration/connections").WithTags("Connections");

        group.MapGet("/", ListConnections)
            .WithName("ListConnections")
            .WithSummary("List the connections")
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapGet("/{id}", GetConnection)
            .WithName("GetConnection")
            .WithSummary("Get a connection")
            .WithDescription("Settings, the policy of every operation, which secrets are set (names and dates only, never a value), "
                + "the capabilities bound to it and the actions the caller may take. The ETag header is the version for If-Match.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapGet("/{id}/effective", GetEffective)
            .WithName("GetEffectiveConnection")
            .WithSummary("The connection as this pod's runtime sees it")
            .WithDescription("Read through the configuration cache (not the database): enabled flag and version this pod would use "
                + "now. After a change, every pod shows the new version within about a second.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapPut("/{id}/settings", UpdateSettings)
            .WithName("UpdateConnectionSettings")
            .WithSummary("Change a connection's settings")
            .WithDescription("The settings must match the connector's settingsSchema; outside Development every URL must point to "
                + "one of the connector's allowed hosts. 400: `errors` keyed by `settings.<field>`.")
            .WithIfMatch()
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        group.MapPut("/{id}/policies/{operationId}", SetPolicy)
            .WithName("SetConnectionPolicy")
            .WithSummary("Set the policy of one operation")
            .WithIfMatch()
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        group.MapPut("/{id}/secrets/{name}", SetSecret)
            .WithName("SetConnectionSecret")
            .WithSummary("Set or replace a secret (write-only)")
            .WithDescription("Encrypted at once (AES-256-GCM); no API ever returns it. 204 with the connection's new ETag.")
            .WithIfMatch()
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.ManageSecrets);

        group.MapPost("/{id}/enable", (string id, HttpContext http, SetConnectionEnabledCommandHandler handler, GetConnectionQueryHandler read, CancellationToken ct)
                => SetEnabled(id, true, http, handler, read, ct))
            .WithName("EnableConnection")
            .WithSummary("Enable a connection")
            .WithRequiredIdempotencyKey()
            .WithIfMatch()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        group.MapPost("/{id}/disable", (string id, HttpContext http, SetConnectionEnabledCommandHandler handler, GetConnectionQueryHandler read, CancellationToken ct)
                => SetEnabled(id, false, http, handler, read, ct))
            .WithName("DisableConnection")
            .WithSummary("Disable a connection")
            .WithDescription("Sync calls get Disabled at once and async requests pause; every pod sees it within about a second.")
            .WithRequiredIdempotencyKey()
            .WithIfMatch()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        group.MapPost("/{id}/test", TestConnection)
            .WithName("TestConnection")
            .WithSummary("Test a connection")
            .WithDescription("Runs the connector's read-only connection test with the stored settings and secrets (enabled or not). "
                + "The outcome is also in the calls log (callId).")
            .WithRequiredIdempotencyKey()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.Manage);

        return app;
    }

    private static async Task<Ok<IReadOnlyList<ConnectionDto>>> ListConnections(
        ClaimsPrincipal user, IPermissionChecker permissions, ListConnectionsQueryHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.Handle(IntegrationPermissions.AccessOf(permissions, user), cancellationToken));

    private static async Task<Results<Ok<ConnectionDto>, ProblemHttpResult>> GetConnection(
        [Description("Connection id.")] string id, HttpContext http, IPermissionChecker permissions, GetConnectionQueryHandler handler,
        CancellationToken cancellationToken) =>
        await Respond(id, http, permissions, handler, cancellationToken);

    private static async Task<Results<Ok<EffectiveConnectionDto>, ProblemHttpResult>> GetEffective(
        [Description("Connection id.")] string id, GetEffectiveConnectionQueryHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(id, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToHttpProblem();
    }

    private static async Task<Results<Ok<ConnectionDto>, ProblemHttpResult>> UpdateSettings(
        [Description("Connection id.")] string id, UpdateConnectionSettingsRequest request, HttpContext http, IPermissionChecker permissions,
        UpdateConnectionSettingsCommandHandler handler, GetConnectionQueryHandler read, CancellationToken cancellationToken)
    {
        var (version, problem) = Preconditions.ReadIfMatch(http.Request);
        if (problem is not null)
        {
            return problem;
        }

        var result = await handler.Handle(new UpdateConnectionSettingsCommand(id, request.Settings, request.Name, request.LogLevel, version), cancellationToken);
        return result.IsSuccess ? await Respond(id, http, permissions, read, cancellationToken) : result.ToHttpProblem();
    }

    private static async Task<Results<Ok<ConnectionDto>, ProblemHttpResult>> SetPolicy(
        [Description("Connection id.")] string id, [Description("Operation id, e.g. party-verification.verify.")] string operationId,
        ConnectionPolicyRequest request, HttpContext http, IPermissionChecker permissions,
        SetConnectionPolicyCommandHandler handler, GetConnectionQueryHandler read, CancellationToken cancellationToken)
    {
        var (version, problem) = Preconditions.ReadIfMatch(http.Request);
        if (problem is not null)
        {
            return problem;
        }

        var result = await handler.Handle(new SetConnectionPolicyCommand(id, operationId, request.ToValues(), version), cancellationToken);
        return result.IsSuccess ? await Respond(id, http, permissions, read, cancellationToken) : result.ToHttpProblem();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SetSecret(
        [Description("Connection id.")] string id, [Description("Secret name, e.g. ApiKey.")] string name, SetSecretRequest request,
        HttpContext http, SetConnectionSecretCommandHandler handler, GetConnectionQueryHandler read, CancellationToken cancellationToken)
    {
        var (version, problem) = Preconditions.ReadIfMatch(http.Request);
        if (problem is not null)
        {
            return problem;
        }

        var result = await handler.Handle(new SetConnectionSecretCommand(id, name, request.Value, version), cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        await SetETagAsync(id, http, read, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SetEnabled(
        string id, bool enabled, HttpContext http, SetConnectionEnabledCommandHandler handler, GetConnectionQueryHandler read, CancellationToken cancellationToken)
    {
        var (version, problem) = Preconditions.ReadIfMatch(http.Request);
        if (problem is not null)
        {
            return problem;
        }

        var result = await handler.Handle(new SetConnectionEnabledCommand(id, enabled, version), cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        await SetETagAsync(id, http, read, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<ConnectionTestResultDto>, ProblemHttpResult>> TestConnection(
        [Description("Connection id.")] string id, TestConnectionCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(id, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToHttpProblem();
    }

    private static async Task<Results<Ok<ConnectionDto>, ProblemHttpResult>> Respond(
        string id, HttpContext http, IPermissionChecker permissions, GetConnectionQueryHandler read, CancellationToken cancellationToken)
    {
        var result = await read.Handle(new GetConnectionQuery(id, IntegrationPermissions.AccessOf(permissions, http.User)), cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        http.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(result.Value);
    }

    private static async Task SetETagAsync(string id, HttpContext http, GetConnectionQueryHandler read, CancellationToken cancellationToken)
    {
        var current = await read.Handle(new GetConnectionQuery(id, ConnectionAccess.ReadOnly), cancellationToken);
        if (current.IsSuccess)
        {
            http.Response.SetETag(current.Value.Version);
        }
    }
}
