using System.Diagnostics;
using System.Text;
using BB.Grpc.Client;
using Integration.Application.Abstractions;
using Integration.Infrastructure.Invocation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Integration.Infrastructure.Inbound;

/// <summary>The answer to an accepted webhook: the receipt (the same for a resent event id).</summary>
public sealed record WebhookReceipt(Guid ReceiptId);

/// <summary>
/// <c>POST /partners/v1/events/{eventType}</c> on Integration.Gateway (docs/plans/INTEGRATION-PLAN.md D12-D14, §9): body limit,
/// partner checks and signature (<see cref="WebhookAuthenticator"/>), then the message is stored and answered at once:
/// <b>202</b> <c>{ receiptId }</c>, or <b>200</b> with the original receipt for an event id already received. No connector
/// code runs here: Integration.Worker maps the message later. Every refusal is a bare 401 (the reason is only logged),
/// except 429 for the rate limit, 413 for a body over 256 KB and 400 for a missing event id or a body that is not UTF-8.
/// </summary>
public static partial class PartnerWebhookEndpoints
{
    public const string Route = "/partners/v1/events/{eventType}";
    public const string KeyHeader = "X-Partner-Key";
    public const string TimestampHeader = "X-Partner-Timestamp";
    public const string SignatureHeader = "X-Partner-Signature";
    public const string EventIdHeader = "X-Partner-Event-Id";
    public const int EventIdMaxLength = 200;

    public static IEndpointRouteBuilder MapPartnerWebhooks(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route, ReceiveAsync).WithName("ReceivePartnerEvent").DisableAntiforgery();
        return app;
    }

    private static async Task<IResult> ReceiveAsync(
        string eventType, HttpContext http, WebhookAuthenticator authenticator, InboundReceiver receiver, IConnectorCatalog catalog,
        IntegrationMetrics metrics, IOptions<GatewayOptions> options, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger(typeof(PartnerWebhookEndpoints).FullName!);
        // Event types from the URL are tagged only when some connector declares them (no unbounded label values).
        var eventLabel = catalog.Connectors.Any(c => c.InboundEvents.Contains(eventType, StringComparer.Ordinal)) ? eventType : "other";
        var max = options.Value.MaxBodyBytes;
        var body = await ReadBodyAsync(http, max, cancellationToken);
        if (body is null)
        {
            metrics.Inbound(null, eventLabel, "TooLarge");
            return Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Payload too large.", detail: $"At most {max} bytes.");
        }

        var request = new WebhookRequest(
            Header(http, KeyHeader), Header(http, TimestampHeader), Header(http, SignatureHeader), eventType, body.Value, http.Connection.RemoteIpAddress);
        var check = await authenticator.CheckAsync(request, cancellationToken);
        if (check.Refusal == WebhookRefusal.RateLimited)
        {
            metrics.Inbound(check.PartnerId, eventLabel, "RateLimited");
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(check.RetryAfter!.Value.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests.");
        }

        if (!check.IsAccepted)
        {
            metrics.Inbound(check.PartnerId, eventLabel, "Unauthorized");
            Refused(logger, check.Refusal, check.PartnerId, check.KeyId, eventLabel, http.Connection.RemoteIpAddress?.ToString());
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized.");
        }

        var eventId = Header(http, EventIdHeader)?.Trim();
        if (string.IsNullOrEmpty(eventId) || eventId.Length > EventIdMaxLength)
        {
            metrics.Inbound(check.PartnerId, eventLabel, "Invalid");
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "X-Partner-Event-Id is required.",
                detail: $"Send your unique id of this event (at most {EventIdMaxLength} characters), the same one when you resend it.");
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(body.Value.Span);
        }
        catch (DecoderFallbackException)
        {
            metrics.Inbound(check.PartnerId, eventLabel, "Invalid");
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The body must be UTF-8 text.");
        }

        var (receiptId, duplicate) = await receiver.ReceiveAsync(
            check.PartnerId!, eventType, eventId, text, Activity.Current?.TraceId.ToString(), cancellationToken);
        metrics.Inbound(check.PartnerId, eventLabel, duplicate ? "Duplicate" : "Accepted");
        Received(logger, check.PartnerId!, eventType, eventId, receiptId, duplicate);
        return duplicate
            ? Results.Ok(new WebhookReceipt(receiptId))
            : Results.Json(new WebhookReceipt(receiptId), statusCode: StatusCodes.Status202Accepted);
    }

    /// <returns>The body, or null when it is larger than <paramref name="max"/> bytes.</returns>
    private static async Task<ReadOnlyMemory<byte>?> ReadBodyAsync(HttpContext http, int max, CancellationToken cancellationToken)
    {
        if (http.Request.ContentLength > max)
        {
            return null;
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = max + 1L;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        try
        {
            int read;
            while ((read = await http.Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > max)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return null;
        }

        return buffer.ToArray();
    }

    private static string? Header(HttpContext http, string name) =>
        http.Request.Headers.TryGetValue(name, out var value) && value.Count == 1 ? value[0] : null;

    [LoggerMessage(EventId = 50, Level = LogLevel.Warning, Message = "Partner webhook refused ({WebhookRefusal}): partner {IntegrationPartner}, key {PartnerKeyId}, event {IntegrationEvent}, from {ClientAddress}")]
    private static partial void Refused(ILogger logger, WebhookRefusal webhookRefusal, string? integrationPartner, string? partnerKeyId, string integrationEvent, string? clientAddress);

    [LoggerMessage(EventId = 51, Level = LogLevel.Information, Message = "Partner webhook {IntegrationEvent} {PartnerEventId} of {IntegrationPartner} stored as {ReceiptId} (resent: {Duplicate})")]
    private static partial void Received(ILogger logger, string integrationPartner, string integrationEvent, string partnerEventId, Guid receiptId, bool duplicate);
}

public static class GatewayExtensions
{
    /// <summary>
    /// Integration.Gateway only (docs/plans/INTEGRATION-PLAN.md D12): the partner checks, the per-partner rate limit and the
    /// inbound store; from I6 the partner queries, which reach Sales' internal gRPC API (D15) with the Gateway's service
    /// token (<c>ServiceClient</c>, scope <c>sales.internal</c>; address in <c>Grpc:Clients:sales</c>). Call after
    /// <c>AddIntegrationInfrastructure</c>; map with <see cref="PartnerWebhookEndpoints.MapPartnerWebhooks"/> and
    /// <see cref="Queries.PartnerQueryEndpoints.MapPartnerQueries"/>.
    /// </summary>
    public static IServiceCollection AddIntegrationGateway(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        services.Configure<GatewayOptions>(configuration.GetSection(GatewayOptions.SectionName));
        // Nobody is signed in on the Gateway: whatever it writes is by the system.
        services.TryAddScoped<BB.Application.Security.ICurrentUser, Async.NoCurrentUser>();
        services.AddSingleton<IPartnerDirectory, PartnerDirectory>();
        services.AddSingleton<PartnerRateLimiter>();
        services.AddSingleton<WebhookAuthenticator>();
        services.AddScoped<InboundReceiver>();

        // Partner queries (phase I6).
        services.AddOptions<GatewayOptions>()
            .Validate(o => o.QueryTimeout > TimeSpan.Zero && o.QueryTimeout <= TimeSpan.FromSeconds(30), $"{GatewayOptions.SectionName}:QueryTimeout must be more than 0 and at most 30 s.")
            .Validate(o => o.MaxQueryLength is >= 256 and <= 8192, $"{GatewayOptions.SectionName}:MaxQueryLength must be 256-8192.")
            .ValidateOnStart();
        services.AddScoped<Queries.InboundQueryRunner>();
        // The first partner query should not wait ~4 s for the service token (I6): get it right after start.
        services.AddHostedService<Queries.ServiceTokenWarmUp>();
        services.AddPlatformGrpcClient<Sales.Contracts.Internal.V1.SalesInternal.SalesInternalClient>(
            Queries.SalesCustomerDirectory.Target, Queries.SalesCustomerDirectory.Audience, Queries.SalesCustomerDirectory.Scope);
        services.AddScoped<global::Integration.Connectors.Abstractions.Internal.ICustomerDirectory, Queries.SalesCustomerDirectory>();
        return services;
    }
}
