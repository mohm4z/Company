using System.Text;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;

namespace Integration.Connectors.MockPartner.Tests;

/// <summary>Phase I5: the mock partner's <c>party-verification.revoked</c> webhook mapped to the capability's event.</summary>
public sealed class MockPartnerRevokedHandlerTests
{
    private static readonly ConnectorContext Context = new()
    {
        ConnectionId = "mockpartner",
        ConnectorId = MockPartnerConnector.Id,
        Settings = new MockPartnerSettings { BaseUrl = "http://localhost/" },
        Secrets = new NoSecrets(),
        Http = new HttpClient(),
        CallId = Guid.NewGuid().ToString(),
    };

    private static Task<InboundMapResult> Map(string json, string eventType = MockPartnerConnector.RevokedEvent) =>
        new MockPartnerRevokedHandler().MapAsync(eventType, Encoding.UTF8.GetBytes(json), Context, default);

    [Fact]
    public async Task A_valid_body_maps_to_PartyVerificationRevoked_with_a_normalised_tax_number()
    {
        var result = await Map("""{"taxNumber":" 300 123 abc ","reason":"deregistered","occurredAt":"2026-12-12T08:00:00Z"}""");

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(IntegrationCapabilities.PartyVerification, result.CapabilityId);
        var revoked = Assert.IsType<PartyVerificationRevoked>(result.Event);
        Assert.Equal(("300123ABC", "deregistered"), (revoked.TaxNumber, revoked.Reason));
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero), revoked.OccurredAt.ToDateTimeOffset());
    }

    [Fact]
    public async Task Reason_and_time_are_optional()
    {
        var result = await Map("""{"taxNumber":"300123456700003"}""");

        var revoked = Assert.IsType<PartyVerificationRevoked>(result.Event);
        Assert.Equal("revoked", revoked.Reason);
        Assert.NotNull(revoked.OccurredAt);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"reason":"x"}""")]
    [InlineData("""{"taxNumber":"12"}""")]
    [InlineData("""{"taxNumber":"300/123"}""")]
    [InlineData("""{"taxNumber":"300123","occurredAt":"yesterday"}""")]
    public async Task A_body_it_cannot_read_is_a_failure_with_a_reason(string json)
    {
        var result = await Map(json);

        Assert.False(result.IsSuccess);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Null(result.Event);
    }

    [Fact]
    public async Task Another_event_type_is_a_failure() =>
        Assert.False((await Map("""{"taxNumber":"300123"}""", "party-verification.created")).IsSuccess);

    private sealed class NoSecrets : ISecretReader
    {
        public ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);
    }
}
