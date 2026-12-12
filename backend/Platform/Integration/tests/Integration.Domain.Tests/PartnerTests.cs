using System.Net;
using BB.Domain;
using Integration.Domain.InboundMessages;
using Integration.Domain.InboundMessages.Enums;
using Integration.Domain.Partners;
using Integration.Domain.Secrets;

namespace Integration.Domain.Tests;

/// <summary>Phase I5: partners (validation, enable, IP allow-list), keys and the inbound message's states.</summary>
public sealed class PartnerTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);

    private static Result<Partner> Create(string id = "acme", int rate = 600, string[]? ips = null, string? name = "Acme") =>
        Partner.Create(id, "mockpartner", name, ["party-verification.revoked"], [], ips ?? [], rate, Now, "tester");

    [Fact]
    public void A_valid_partner_is_created_disabled_with_version_1()
    {
        var partner = Create().Value;

        Assert.False(partner.Enabled);
        Assert.Equal(1, partner.Version);
        Assert.Equal(["party-verification.revoked"], partner.AllowedEvents);
    }

    [Theory]
    [InlineData("Bad Id", 600, null)]
    [InlineData("acme", 0, null)]
    [InlineData("acme", 100001, null)]
    [InlineData("acme", 600, "not-an-ip")]
    public void Bad_values_are_refused(string id, int rate, string? ip) =>
        Assert.True(Create(id, rate, ip is null ? [] : [ip]).IsFailure);

    [Fact]
    public void Enable_and_disable_bump_the_version_only_when_something_changes()
    {
        var partner = Create().Value;

        Assert.True(partner.SetEnabled(true, Now, "tester"));
        Assert.False(partner.SetEnabled(true, Now, "tester"));
        Assert.Equal(2, partner.Version);
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("10.9.0.1", false)]
    [InlineData("192.168.4.77", true)]
    [InlineData("192.168.5.1", false)]
    [InlineData("::ffff:10.1.2.3", true)]
    public void The_IP_allow_list_takes_addresses_and_CIDR_ranges(string address, bool allowed) =>
        Assert.Equal(allowed, Partner.IsAddressAllowed(["10.1.2.3", "192.168.4.0/24"], IPAddress.Parse(address)));

    [Fact]
    public void An_empty_allow_list_lets_everyone_in_and_a_list_refuses_an_unknown_address()
    {
        Assert.True(Partner.IsAddressAllowed([], null));
        Assert.False(Partner.IsAddressAllowed(["10.1.2.3"], null));
    }

    [Fact]
    public void A_key_is_inactive_when_revoked_or_expired_and_revokes_once()
    {
        var key = PartnerKey.Create("pk-1", "acme", new EncryptedValue([1], new byte[12], "k1"), Now, Now.AddDays(1));

        Assert.True(key.IsActive(Now));
        Assert.False(key.IsActive(Now.AddDays(2)));
        Assert.True(key.Revoke(Now));
        Assert.False(key.Revoke(Now));
        Assert.False(key.IsActive(Now));
    }

    [Fact]
    public void An_inbound_message_fails_is_replayed_and_then_processed()
    {
        var message = InboundMessage.Receive(Guid.NewGuid(), "acme", "party-verification.revoked", "e-1", "{}", null, Now);
        Assert.Equal(InboundMessageState.Received, message.State);
        Assert.True(message.Replay(Now).IsFailure);

        message.Fail("ABCD-1234", new string('x', 2000), Now);
        Assert.Equal((InboundMessageState.Failed, "ABCD-1234", InboundMessage.DetailMaxLength), (message.State, message.LastErrorId, message.LastDetail!.Length));

        Assert.True(message.Replay(Now.AddMinutes(1)).IsSuccess);
        Assert.Equal(InboundMessageState.Received, message.State);

        message.Processed("party-verification", Now.AddMinutes(2));
        Assert.Equal((InboundMessageState.Processed, 2, null), (message.State, message.Attempts, message.LastErrorId));
        Assert.True(message.Replay(Now).IsFailure);
    }
}
