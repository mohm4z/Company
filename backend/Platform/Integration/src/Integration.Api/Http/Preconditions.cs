using System.Globalization;
using BB.Domain;
using BB.Domain.Errors;
using BB.Web;
using BB.Web.Idempotency;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;

namespace Integration.Api.Http;

/// <summary>
/// The management API's HTTP conventions (docs/plans/INTEGRATION-PLAN.md §11, §13):
/// <list type="bullet">
/// <item>Optimistic concurrency with <c>ETag</c> / <c>If-Match</c>: the entity's <c>version</c> is its ETag
/// (<c>"7"</c>). A change without <c>If-Match</c> gets 428, one with a stale version 412 ("changed by someone else,
/// reload").</item>
/// <item><c>Idempotency-Key</c> is required on every POST (BB.Web's filter keeps the first response for 24 h).</item>
/// <item>Errors are RFC 7807 problem details.</item>
/// </list>
/// </summary>
public static class Preconditions
{
    public static string ETagFor(long version) => $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    public static void SetETag(this HttpResponse response, long version) => response.Headers.ETag = ETagFor(version);

    /// <summary>
    /// The version in <c>If-Match</c> (<c>"7"</c>, <c>W/"7"</c> or <c>7</c>). Null with no header; a problem (400) when
    /// the header is not one version.
    /// </summary>
    public static (long? Version, ProblemHttpResult? Problem) ReadIfMatch(HttpRequest request)
    {
        var value = request.Headers.IfMatch.ToString().Trim();
        if (value.Length == 0)
        {
            return (null, null);
        }

        if (value.StartsWith("W/", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        value = value.Trim('"');
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0
            ? (version, null)
            : (null, TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid If-Match.",
                detail: "Send the ETag of the record you loaded, e.g. If-Match: \"3\"."));
    }

    /// <summary>428 for a change without <c>If-Match</c>.</summary>
    public static ProblemHttpResult IfMatchRequired() => TypedResults.Problem(
        statusCode: StatusCodes.Status428PreconditionRequired,
        title: "If-Match is required.",
        detail: "Send the ETag (version) of the record you loaded, so a change made by someone else in between is not overwritten.");

    /// <summary>
    /// The problem of a failed result: a stale version (<c>SYS-PLT-0002</c>, <see cref="Concurrency.Conflict"/>) is 412, a missing one 428,
    /// everything else as in every service (BB.Web <c>ToProblem</c>).
    /// </summary>
    public static ProblemHttpResult ToHttpProblem(this Result result)
    {
        if (result.Errors.Any(e => e.Code == PlatformErrorCodes.Concurrency.Conflict.Code))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status412PreconditionFailed,
                title: "Changed by someone else.",
                detail: Concurrency.Conflict.Message,
                extensions: new Dictionary<string, object?> { ["codes"] = new[] { PlatformErrorCodes.Concurrency.Conflict.Code } });
        }

        return result.Errors.Any(e => e.Code == PlatformErrorCodes.Concurrency.VersionRequired.Code) ? IfMatchRequired() : result.ToProblem();
    }

    /// <summary>
    /// <c>Idempotency-Key</c> required (400 without it) and honoured (BB.Web <c>WithIdempotency</c>), for every POST of
    /// the management API.
    /// </summary>
    public static RouteHandlerBuilder WithRequiredIdempotencyKey(this RouteHandlerBuilder builder)
    {
        builder.AddEndpointFilter(async (context, next) =>
            context.HttpContext.Request.Headers.ContainsKey(IdempotencyEndpointExtensions.HeaderName)
                ? await next(context)
                : TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Idempotency-Key is required.",
                    detail: "Send one new value (a UUID) per action, and the same value when you retry that action."));
        builder.WithIdempotency();
        builder.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            foreach (var parameter in operation.Parameters ?? [])
            {
                if (parameter is OpenApiParameter header && header.Name == IdempotencyEndpointExtensions.HeaderName)
                {
                    header.Required = true;
                }
            }

            return Task.CompletedTask;
        });
        return builder;
    }

    /// <summary>Documents <c>If-Match</c> (required unless <paramref name="required"/> is false) and the 412/428 answers.</summary>
    public static RouteHandlerBuilder WithIfMatch(this RouteHandlerBuilder builder, bool required = true)
    {
        builder.ProducesProblem(StatusCodes.Status412PreconditionFailed);
        if (required)
        {
            builder.ProducesProblem(StatusCodes.Status428PreconditionRequired);
        }

        builder.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = HeaderNames.IfMatch,
                In = ParameterLocation.Header,
                Required = required,
                Description = "The ETag (version) of the record as loaded, e.g. \"3\". 412: someone changed it since; reload."
                    + (required ? " 428: missing." : " Omit only when creating."),
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            });
            return Task.CompletedTask;
        });
        return builder;
    }
}
