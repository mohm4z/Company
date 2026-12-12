using System.ComponentModel;
using System.Security.Claims;
using Audit.Api.Permissions;
using Audit.Application.Features.AuditRecords;
using Audit.Application.Features.AuditRecords.Queries.GetAuditRecord;
using Audit.Application.Features.AuditRecords.Queries.GetEntityHistory;
using Audit.Application.Features.AuditRecords.Queries.GetFacets;
using Audit.Application.Features.AuditRecords.Queries.SearchAuditTrail;
using BB.Web;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Audit.Api.Endpoints.AuditRecords;

/// <summary>
/// The audit trail (docs/plans/AUDIT-PLAN.md §8): search, one record, the history of one entity, and the filter values. Read
/// only: audit records cannot be changed or deleted through the API. Every endpoint needs <c>Audit.Records.View</c> or
/// <c>Audit.SecurityEvents.View</c>, and returns only the categories the caller holds.
/// </summary>
public static class AuditRecordEndpoints
{
    public static IEndpointRouteBuilder MapAuditRecordEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/").WithTags("Audit trail");

        group.MapGet("/records", Search)
            .WithName("SearchAuditRecords")
            .WithSummary("Search the audit trail")
            .WithDescription("Newest first, one page at a time: pass `nextCursor` of a page as `cursor` to get the next one "
                + "(null on the last page). With no `from`, `to` or `correlationId`, the last 7 days are searched. `text` "
                + "matches the entity label, the entity id and the actor's name. Data changes need `Audit.Records.View`, "
                + "security events `Audit.SecurityEvents.View`; records of a category the caller lacks are never returned.")
            .ProducesValidationProblem()
            .RequirePermission(AuditPermissions.RecordsView, AuditPermissions.SecurityEventsView);

        group.MapGet("/records/{id:guid}", GetRecord)
            .WithName("GetAuditRecord")
            .WithSummary("Get one audit record")
            .WithDescription("With all its property changes or event details. 404 also for a record of a category the caller may not see.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(AuditPermissions.RecordsView, AuditPermissions.SecurityEventsView);

        group.MapGet("/entities/{service}/{entityType}/{entityId}/history", GetHistory)
            .WithName("GetEntityHistory")
            .WithSummary("Get the history of one record")
            .WithDescription("Every audit record of one entity, oldest first (at most 500). Example: `Sales/Customer/{id}`, "
                + "or `Identity/User/{userId}` for a user's security events.")
            .ProducesValidationProblem()
            .RequirePermission(AuditPermissions.RecordsView, AuditPermissions.SecurityEventsView);

        group.MapGet("/facets", GetFacets)
            .WithName("GetAuditFacets")
            .WithSummary("Get the filter values")
            .WithDescription("The categories the caller may see, the services with their entity types, and the actions present.")
            .RequirePermission(AuditPermissions.RecordsView, AuditPermissions.SecurityEventsView);

        return app;
    }

    private static async Task<Results<Ok<AuditPage>, ProblemHttpResult>> Search(
        [Description("`DataChange` or `Security`. Default: every category the caller may see.")] string? category,
        [Description("Service name, e.g. `Sales`, `Identity`.")] string? service,
        [Description("Entity type in its service, e.g. `Customer`, `User`.")] string? entityType,
        [Description("Id of one entity.")] string? entityId,
        [Description("`Created`, `Updated`, `Deleted`, or a security event such as `SignInFailed`.")] string? action,
        [Description("User who did it (their user id).")] Guid? actorId,
        [Description("Everything done in one request.")] string? correlationId,
        [Description("From this time (inclusive), ISO 8601. A time without offset is UTC.")] DateTimeOffset? from,
        [Description("Up to this time (inclusive), ISO 8601.")] DateTimeOffset? to,
        [Description("Text to look for in the entity label, the entity id and the actor's name.")] string? text,
        [Description("`nextCursor` of the previous page.")] string? cursor,
        [Description("Rows per page, 1-100. Default 25.")] int? pageSize,
        ClaimsPrincipal user,
        IPermissionChecker permissions,
        SearchAuditTrailQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(
            new SearchAuditTrailQuery(
                AuditPermissions.AccessOf(permissions, user),
                category, service, entityType, entityId, action, actorId, correlationId,
                from?.UtcDateTime, to?.UtcDateTime, text, cursor,
                pageSize ?? SearchAuditTrailQueryHandler.DefaultPageSize),
            cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<Results<Ok<AuditRecordDto>, ProblemHttpResult>> GetRecord(
        [Description("Audit record id.")] Guid id,
        ClaimsPrincipal user,
        IPermissionChecker permissions,
        GetAuditRecordQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new GetAuditRecordQuery(AuditPermissions.AccessOf(permissions, user), id), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<Results<Ok<IReadOnlyList<AuditRecordDto>>, ProblemHttpResult>> GetHistory(
        [Description("Service name, e.g. `Sales`.")] string service,
        [Description("Entity type, e.g. `Customer`.")] string entityType,
        [Description("Entity id.")] string entityId,
        ClaimsPrincipal user,
        IPermissionChecker permissions,
        GetEntityHistoryQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(
            new GetEntityHistoryQuery(AuditPermissions.AccessOf(permissions, user), service, entityType, entityId), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<Ok<AuditFacetsDto>> GetFacets(
        ClaimsPrincipal user, IPermissionChecker permissions, GetFacetsQueryHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.Handle(new GetFacetsQuery(AuditPermissions.AccessOf(permissions, user)), cancellationToken));
}
