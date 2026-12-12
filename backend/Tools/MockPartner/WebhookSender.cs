using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace MockPartner;

/// <summary>What <c>/admin/send-webhook</c> sends. Every field is optional; the defaults make a valid signed revoked webhook.</summary>
/// <param name="TaxNumber">The revoked tax number (default "300123456700003").</param>
/// <param name="Reason">Free text (default "deregistered").</param>
/// <param name="EventId">X-Partner-Event-Id (default a new GUID); send the same one again to test a resend.</param>
/// <param name="EventType">The URL's event type (default party-verification.revoked).</param>
/// <param name="Body">A raw body instead of the JSON made from the fields above (e.g. to test a mapping failure).</param>
/// <param name="TimestampOffsetSeconds">Added to the timestamp (e.g. -600 for one outside the 5-minute window).</param>
/// <param name="KeyId">Another key id than the configured one.</param>
/// <param name="Secret">Another secret than the configured one (e.g. a wrong one).</param>
/// <param name="TamperBody">Change the body after signing (the signature no longer matches).</param>
internal sealed record SendWebhookBody(
    string? TaxNumber = null,
    string? Reason = null,
    string? EventId = null,
    string? EventType = null,
    string? Body = null,
    int? TimestampOffsetSeconds = null,
    string? KeyId = null,
    string? Secret = null,
    bool TamperBody = false);

/// <summary>The Gateway's answer, passed back.</summary>
internal sealed record SendWebhookResult(string EventId, int Status, string Response);

/// <summary>
/// Plays the partner's side of a webhook (docs/plans/INTEGRATION-PLAN.md D13, §16; PARTNER-GUIDE.md): signs
/// <c>timestamp + "." + body</c> with HMAC-SHA256 under the key's secret and posts it to the Gateway with
/// <c>X-Partner-Key</c>, <c>X-Partner-Timestamp</c>, <c>X-Partner-Signature: sha256=&lt;hex&gt;</c> and
/// <c>X-Partner-Event-Id</c>. Written from the partner guide alone, as a partner would (it references nothing of the platform).
/// </summary>
internal sealed class WebhookSender(IHttpClientFactory clients, IOptions<MockPartnerOptions> options, MockPartnerState state)
{
    public const string ClientName = "gateway";
    public const string RevokedEvent = "party-verification.revoked";

    public async Task<SendWebhookResult> SendAsync(SendWebhookBody request, CancellationToken cancellationToken)
    {
        var webhook = options.Value.Webhook;
        var eventId = request.EventId ?? Guid.NewGuid().ToString();
        var eventType = request.EventType ?? RevokedEvent;
        var body = request.Body ?? JsonSerializer.Serialize(new
        {
            taxNumber = request.TaxNumber ?? "300123456700003",
            reason = request.Reason ?? "deregistered",
            occurredAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        });
        var bytes = Encoding.UTF8.GetBytes(body);
        var timestamp = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (request.TimestampOffsetSeconds ?? 0)).ToString(CultureInfo.InvariantCulture);
        var signature = Sign(request.Secret ?? webhook.Secret, timestamp, bytes);
        if (request.TamperBody)
        {
            bytes = Encoding.UTF8.GetBytes(body + " ");
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(webhook.GatewayUrl.TrimEnd('/') + "/"), $"partners/v1/events/{Uri.EscapeDataString(eventType)}"))
        {
            Content = new ByteArrayContent(bytes) { Headers = { { "Content-Type", "application/json" } } },
        };
        message.Headers.Add("X-Partner-Key", request.KeyId ?? webhook.KeyId);
        message.Headers.Add("X-Partner-Timestamp", timestamp);
        message.Headers.Add("X-Partner-Signature", signature);
        message.Headers.Add("X-Partner-Event-Id", eventId);

        using var response = await clients.CreateClient(ClientName).SendAsync(message, cancellationToken);
        state.Count("webhook.sent");
        return new SendWebhookResult(eventId, (int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }

    /// <summary><c>sha256=</c> and the lower-case hex HMAC-SHA256 of <c>timestamp + "." + body</c> (PARTNER-GUIDE.md).</summary>
    internal static string Sign(string secret, string timestamp, byte[] body)
    {
        var message = Encoding.UTF8.GetBytes(timestamp + ".").Concat(body).ToArray();
        return "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));
    }
}
