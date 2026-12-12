using System.Net;
using System.Security.Cryptography;
using System.Text;
using Integration.Application.Abstractions;
using Integration.Connectors.Abstractions;
using Integration.Connectors.MockPartner;
using Integration.Infrastructure.Inbound;
using Microsoft.Extensions.Options;

namespace Integration.Application.Tests;

/// <summary>
/// Phase I5 (docs/plans/INTEGRATION-PLAN.md D13, §9): the Gateway's webhook checks, in their order, on a fixed clock. Each
/// refusal is a bare 401 to the partner except the rate limit (429); the reason is only logged.
/// </summary>
public sealed class WebhookAuthenticatorTests : IDisposable
{
    private const string Secret = "partner-secret";
    private const string Event = MockPartnerConnector.RevokedEvent;
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"taxNumber":"300123"}""");

    private readonly Directory _directory = new();
    private readonly PartnerRateLimiter _limiter = new();

    public void Dispose() => _limiter.Dispose();

    private static string Timestamp(int offsetSeconds = 0) => (Now.ToUnixTimeSeconds() + offsetSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static WebhookRequest Request(
        string? keyId = "pk-1", int offset = 0, string? signature = null, string eventType = Event, byte[]? body = null, string? secret = null, IPAddress? from = null)
    {
        var timestamp = Timestamp(offset);
        return new WebhookRequest(keyId, timestamp, signature ?? WebhookSignature.Compute(secret ?? Secret, timestamp, body ?? Body), eventType, Body,
            from ?? IPAddress.Loopback);
    }

    private Task<WebhookCheck> Check(WebhookRequest request) =>
        new WebhookAuthenticator(_directory, _limiter, new Catalog(), Options.Create(new GatewayOptions()), new FixedClock()).CheckAsync(request, default);

    [Fact]
    public async Task A_correctly_signed_webhook_of_an_enabled_partner_is_accepted()
    {
        var check = await Check(Request());

        Assert.True(check.IsAccepted);
        Assert.Equal(("acme", "mockpartner", "pk-1"), (check.PartnerId, check.ConnectorId, check.KeyId));
    }

    [Fact]
    public async Task Missing_headers_and_an_unknown_key_are_refused() =>
        Assert.Equal(
            [WebhookRefusal.MissingHeaders, WebhookRefusal.UnknownKey],
            [(await Check(Request(keyId: null))).Refusal, (await Check(Request(keyId: "pk-nope"))).Refusal]);

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public async Task A_timestamp_more_than_five_minutes_off_is_refused(int offset) =>
        Assert.Equal(WebhookRefusal.TimestampOutsideWindow, (await Check(Request(offset: offset))).Refusal);

    [Theory]
    [InlineData(-300)]
    [InlineData(300)]
    public async Task A_timestamp_at_the_edge_of_the_window_is_accepted(int offset) =>
        Assert.True((await Check(Request(offset: offset))).IsAccepted);

    [Fact]
    public async Task A_wrong_secret_a_changed_body_or_a_garbled_signature_is_a_bad_signature()
    {
        Assert.Equal(WebhookRefusal.BadSignature, (await Check(Request(secret: "other"))).Refusal);
        Assert.Equal(WebhookRefusal.BadSignature, (await Check(Request(body: Encoding.UTF8.GetBytes("{}")))).Refusal);
        Assert.Equal(WebhookRefusal.BadSignature, (await Check(Request(signature: "sha256=zz"))).Refusal);
        Assert.Equal(WebhookRefusal.BadSignature, (await Check(Request(signature: "sha256=" + new string('0', 64)))).Refusal);
    }

    [Fact]
    public async Task A_disabled_partner_is_refused_before_the_signature_is_looked_at()
    {
        _directory.Partner = _directory.Partner with { Enabled = false };

        Assert.Equal(WebhookRefusal.PartnerDisabled, (await Check(Request(secret: "anything"))).Refusal);
    }

    [Fact]
    public async Task An_event_the_partner_may_not_send_or_its_connector_does_not_declare_is_refused()
    {
        Assert.Equal(WebhookRefusal.EventNotAllowed, (await Check(Request(eventType: "party-verification.created"))).Refusal);

        _directory.Partner = _directory.Partner with { AllowedEvents = [Event, "undeclared.event"] };
        Assert.Equal(WebhookRefusal.EventNotAllowed, (await Check(Request(eventType: "undeclared.event"))).Refusal);
    }

    [Fact]
    public async Task A_revoked_or_expired_key_is_refused()
    {
        _directory.Key = _directory.Key with { RevokedAtUtc = Now.UtcDateTime.AddMinutes(-1) };
        Assert.Equal(WebhookRefusal.KeyInactive, (await Check(Request())).Refusal);

        _directory.Key = _directory.Key with { RevokedAtUtc = null, ExpiresAtUtc = Now.UtcDateTime };
        Assert.Equal(WebhookRefusal.KeyInactive, (await Check(Request())).Refusal);
    }

    [Fact]
    public async Task An_address_outside_the_allow_list_is_refused()
    {
        _directory.Partner = _directory.Partner with { IpAllowList = ["10.0.0.0/8"] };

        Assert.True((await Check(Request(from: IPAddress.Parse("10.2.3.4")))).IsAccepted);
        Assert.Equal(WebhookRefusal.AddressNotAllowed, (await Check(Request(from: IPAddress.Parse("192.168.1.1")))).Refusal);
    }

    [Fact]
    public async Task Over_the_rate_limit_the_partner_is_told_when_to_retry()
    {
        _directory.Partner = _directory.Partner with { RateLimitPerMinute = 2 };

        Assert.True((await Check(Request())).IsAccepted);
        Assert.True((await Check(Request())).IsAccepted);
        var third = await Check(Request());
        Assert.Equal(WebhookRefusal.RateLimited, third.Refusal);
        Assert.NotNull(third.RetryAfter);
    }

    [Fact]
    public void The_signature_is_lowercase_hex_HMAC_SHA256_of_timestamp_dot_body()
    {
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes("1700000000." + Encoding.UTF8.GetString(Body))));

        Assert.Equal("sha256=" + expected, WebhookSignature.Compute(Secret, "1700000000", Body));
        Assert.True(WebhookSignature.Verify(Secret, "1700000000", Body, expected.ToUpperInvariant()));
        Assert.Null(WebhookSignature.ParseTimestamp("-5"));
        Assert.Null(WebhookSignature.ParseTimestamp("12.5"));
    }

    // Phase I6: queries. The partner signs timestamp + "." + method + path + query; a query it may not ask is refused with
    // its own reason (403), but only once the signature is good.
    private const string Query = MockPartnerConnector.CustomerStatusQuery;
    private const string Target = "/partners/v1/queries/customer-status?taxNumber=300123456700003";

    private static WebhookRequest QueryRequest(string query = Query, string target = Target, string signedTarget = Target, string? secret = null)
    {
        var timestamp = Timestamp();
        return new WebhookRequest("pk-1", timestamp, WebhookSignature.Compute(secret ?? Secret, timestamp, WebhookSignature.QueryMessage("get", signedTarget)), query,
            WebhookSignature.QueryMessage("GET", target), IPAddress.Loopback, InboundKind.Query);
    }

    [Fact]
    public async Task A_signed_query_the_partner_may_ask_is_accepted()
    {
        _directory.Partner = _directory.Partner with { AllowedQueries = [Query] };

        Assert.True((await Check(QueryRequest())).IsAccepted);
    }

    [Fact]
    public async Task A_changed_query_string_or_a_wrong_secret_is_a_bad_signature()
    {
        _directory.Partner = _directory.Partner with { AllowedQueries = [Query] };

        Assert.Equal(WebhookRefusal.BadSignature, (await Check(QueryRequest(target: Target + "0"))).Refusal);
        Assert.Equal(WebhookRefusal.BadSignature, (await Check(QueryRequest(target: Target.Replace("?", "/?", StringComparison.Ordinal)))).Refusal);
        Assert.Equal(WebhookRefusal.BadSignature, (await Check(QueryRequest(secret: "other"))).Refusal);
    }

    [Fact]
    public async Task A_query_not_allowed_is_403_after_a_good_signature_and_401_before()
    {
        // Not in the partner's list (the connector declares it).
        Assert.Equal(WebhookRefusal.QueryNotAllowed, (await Check(QueryRequest())).Refusal);

        // In the partner's list but not declared by its connector.
        _directory.Partner = _directory.Partner with { AllowedQueries = [Query, "customer-orders"] };
        Assert.Equal(WebhookRefusal.QueryNotAllowed, (await Check(QueryRequest("customer-orders", "/partners/v1/queries/customer-orders", "/partners/v1/queries/customer-orders"))).Refusal);

        // Unsigned callers learn nothing about which queries exist.
        Assert.Equal(WebhookRefusal.BadSignature, (await Check(QueryRequest("customer-orders", "/partners/v1/queries/customer-orders", "/x"))).Refusal);
    }

    [Fact]
    public async Task An_event_name_is_not_a_query_and_a_query_name_is_not_an_event()
    {
        _directory.Partner = _directory.Partner with { AllowedQueries = [Query] };

        Assert.Equal(WebhookRefusal.QueryNotAllowed, (await Check(QueryRequest(Event, "/partners/v1/queries/" + Event, "/partners/v1/queries/" + Event))).Refusal);
        Assert.Equal(WebhookRefusal.EventNotAllowed, (await Check(Request(eventType: Query))).Refusal);
    }

    [Fact]
    public void A_query_signs_the_upper_case_method_then_the_path_and_query_as_sent()
    {
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes("1700000000.GET/partners/v1/queries/customer-status?taxNumber=1%202")));

        Assert.Equal("sha256=" + expected, WebhookSignature.Compute(Secret, "1700000000", WebhookSignature.QueryMessage("get", "/partners/v1/queries/customer-status?taxNumber=1%202")));
    }

    private sealed class Directory : IPartnerDirectory
    {
        public PartnerKeyConfig Key { get; set; } = new("pk-1", "acme", Secret, null, null);

        public PartnerConfig Partner { get; set; } = new("acme", MockPartnerConnector.Id, true, [Event], [], [], 600, 1);

        public ValueTask<PartnerKeyConfig?> GetKeyAsync(string keyId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(keyId == Key.KeyId ? Key : null);

        public ValueTask<PartnerConfig?> GetPartnerAsync(string partnerId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(partnerId == Partner.Id ? Partner : null);
    }

    private sealed class Catalog : IConnectorCatalog
    {
        private static readonly ConnectorDescriptor Descriptor = new MockPartnerConnector().Descriptor;

        public IReadOnlyList<ConnectorDescriptor> Connectors => [Descriptor];

        public ConnectorDescriptor? Find(string connectorId) => connectorId == Descriptor.Id ? Descriptor : null;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
