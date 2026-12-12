using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace MockPartner;

/// <summary>
/// What <c>/admin/query-customer</c> asks (query string of the admin call). Only <c>taxNumber</c> is needed; the rest
/// break the request on purpose for tests.
/// </summary>
/// <param name="TaxNumber">The tax number to ask about.</param>
/// <param name="QueryName">The URL's query name (default customer-status).</param>
/// <param name="TimestampOffsetSeconds">Added to the timestamp (e.g. -600 for one outside the 5-minute window).</param>
/// <param name="KeyId">Another key id than the configured one.</param>
/// <param name="Secret">Another secret than the configured one (e.g. a wrong one).</param>
/// <param name="Tamper">Change the query string after signing (the signature no longer matches).</param>
internal sealed record QueryCustomerRequest(
    string? TaxNumber, string? QueryName = null, int? TimestampOffsetSeconds = null, string? KeyId = null, string? Secret = null, bool Tamper = false);

/// <summary>The Gateway's answer, passed back: its status, its JSON (or text), and how long it took.</summary>
internal sealed record QueryCustomerResult(string Url, int Status, JsonElement? Answer, string? Text, long DurationMs);

/// <summary>
/// Plays the partner's side of a query (docs/plans/INTEGRATION-PLAN.md D13, §9 "Query", §16 flow 4; PARTNER-GUIDE.md §3):
/// signs <c>timestamp + "." + "GET" + path + query</c> with HMAC-SHA256 under the key's secret and sends
/// <c>GET /partners/v1/queries/customer-status?taxNumber=...</c> to the Gateway with <c>X-Partner-Key</c>,
/// <c>X-Partner-Timestamp</c> and <c>X-Partner-Signature</c>. Written from the partner guide alone.
/// </summary>
internal sealed class QuerySender(IHttpClientFactory clients, IOptions<MockPartnerOptions> options, MockPartnerState state)
{
    public const string CustomerStatusQuery = "customer-status";

    public async Task<QueryCustomerResult> AskAsync(QueryCustomerRequest request, CancellationToken cancellationToken)
    {
        var webhook = options.Value.Webhook;
        var pathAndQuery = $"/partners/v1/queries/{Uri.EscapeDataString(request.QueryName ?? CustomerStatusQuery)}"
            + $"?taxNumber={Uri.EscapeDataString(request.TaxNumber ?? string.Empty)}";
        var timestamp = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (request.TimestampOffsetSeconds ?? 0)).ToString(CultureInfo.InvariantCulture);
        var signature = WebhookSender.Sign(request.Secret ?? webhook.Secret, timestamp, Encoding.UTF8.GetBytes("GET" + pathAndQuery));
        if (request.Tamper)
        {
            pathAndQuery += "0";
        }

        var url = new Uri(webhook.GatewayUrl.TrimEnd('/') + pathAndQuery);
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Add("X-Partner-Key", request.KeyId ?? webhook.KeyId);
        message.Headers.Add("X-Partner-Timestamp", timestamp);
        message.Headers.Add("X-Partner-Signature", signature);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var response = await clients.CreateClient(WebhookSender.ClientName).SendAsync(message, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var elapsed = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        state.Count("query.sent");
        JsonElement? answer = null;
        try
        {
            using var document = JsonDocument.Parse(text);
            answer = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Not JSON: passed back as text.
        }

        return new QueryCustomerResult(url.PathAndQuery, (int)response.StatusCode, answer, answer is null ? text : null, elapsed);
    }
}
