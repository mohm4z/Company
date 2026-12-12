using Integration.Application.Abstractions;
using Integration.Domain.Calls.Enums;
using Integration.Infrastructure.Invocation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Integration.Infrastructure.Inbound.Queries;

/// <summary>
/// <c>GET /partners/v1/queries/{queryName}?...</c> on Integration.Gateway (docs/plans/INTEGRATION-PLAN.md D13, D15, §9 "Query"):
/// the same partner headers and checks as a webhook, the signature over <c>timestamp + "." + method + path + query</c>
/// (<see cref="WebhookSignature.QueryMessage"/>), then the partner's connector answers through
/// <see cref="InboundQueryRunner"/> within 5 s. Answers: 200 with the connector's JSON; 400 when the partner's parameters
/// are refused (the connector's reason); 401 for every authentication refusal (no detail); 403 for a signed query the
/// partner may not ask; 429 over the rate limit; 414 for a query string over 2 KB; 503 with an <c>errorId</c> when it
/// cannot be answered now (the owning service down or too slow).
/// </summary>
public static partial class PartnerQueryEndpoints
{
    public const string Route = "/partners/v1/queries/{queryName}";

    public static IEndpointRouteBuilder MapPartnerQueries(this IEndpointRouteBuilder app)
    {
        app.MapGet(Route, AnswerAsync).WithName("AnswerPartnerQuery");
        return app;
    }

    private static async Task<IResult> AnswerAsync(
        string queryName, HttpContext http, WebhookAuthenticator authenticator, InboundQueryRunner runner, IConnectorCatalog catalog,
        IntegrationMetrics metrics, IOptions<GatewayOptions> options, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger(typeof(PartnerQueryEndpoints).FullName!);
        // Query names from the URL are tagged only when some connector declares them (no unbounded label values).
        var queryLabel = catalog.Connectors.Any(c => c.InboundQueries.Contains(queryName, StringComparer.Ordinal)) ? queryName : "other";
        var target = PathAndQuery(http);
        if (target.Length > options.Value.MaxQueryLength)
        {
            metrics.Inbound(null, queryLabel, "TooLarge");
            return Results.Problem(statusCode: StatusCodes.Status414UriTooLong, title: "The query is too long.");
        }

        var request = new WebhookRequest(
            Header(http, PartnerWebhookEndpoints.KeyHeader), Header(http, PartnerWebhookEndpoints.TimestampHeader),
            Header(http, PartnerWebhookEndpoints.SignatureHeader), queryName, WebhookSignature.QueryMessage(http.Request.Method, target),
            http.Connection.RemoteIpAddress, InboundKind.Query);
        var check = await authenticator.CheckAsync(request, cancellationToken);
        switch (check.Refusal)
        {
            case WebhookRefusal.None:
                break;
            case WebhookRefusal.RateLimited:
                metrics.Inbound(check.PartnerId, queryLabel, "RateLimited");
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling(check.RetryAfter!.Value.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests.");
            case WebhookRefusal.QueryNotAllowed:
                metrics.Inbound(check.PartnerId, queryLabel, "Forbidden");
                Refused(logger, check.Refusal, check.PartnerId, check.KeyId, queryLabel, http.Connection.RemoteIpAddress?.ToString());
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "This query is not allowed for you.");
            default:
                metrics.Inbound(check.PartnerId, queryLabel, "Unauthorized");
                Refused(logger, check.Refusal, check.PartnerId, check.KeyId, queryLabel, http.Connection.RemoteIpAddress?.ToString());
                return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized.");
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, values) in http.Request.Query)
        {
            if (values.Count != 1)
            {
                metrics.Inbound(check.PartnerId, queryLabel, "Invalid");
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid query.", detail: $"Parameter '{name}' is given more than once.");
            }

            parameters[name] = values[0] ?? string.Empty;
        }

        var answer = await runner.RunAsync(check.PartnerId!, check.ConnectorId!, queryName, parameters, cancellationToken);
        metrics.Inbound(check.PartnerId, queryLabel, answer.Outcome.ToString());
        return answer.Outcome switch
        {
            CallOutcome.Success => Results.Json(answer.Value),
            CallOutcome.Invalid => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid query.", detail: answer.Message),
            CallOutcome.Rejected => Results.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity, title: "The query was refused.", detail: answer.Message,
                extensions: new Dictionary<string, object?> { ["code"] = answer.RejectionCode, ["errorId"] = answer.ErrorId }),
            // Partners never get our reasons: only the error id to quote to us.
            _ => Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable, title: "The answer is not available now. Try again later.",
                extensions: new Dictionary<string, object?> { ["errorId"] = answer.ErrorId }),
        };
    }

    /// <summary>The path and query string exactly as the partner sent them (what it signed).</summary>
    internal static string PathAndQuery(HttpContext http)
    {
        var raw = http.Features.Get<IHttpRequestFeature>()?.RawTarget;
        return !string.IsNullOrEmpty(raw) && raw.StartsWith('/')
            ? raw
            : http.Request.PathBase.ToUriComponent() + http.Request.Path.ToUriComponent() + http.Request.QueryString.ToUriComponent();
    }

    private static string? Header(HttpContext http, string name) =>
        http.Request.Headers.TryGetValue(name, out var value) && value.Count == 1 ? value[0] : null;

    [LoggerMessage(EventId = 52, Level = LogLevel.Warning, Message = "Partner query refused ({WebhookRefusal}): partner {IntegrationPartner}, key {PartnerKeyId}, query {IntegrationQuery}, from {ClientAddress}")]
    private static partial void Refused(ILogger logger, WebhookRefusal webhookRefusal, string? integrationPartner, string? partnerKeyId, string integrationQuery, string? clientAddress);
}
