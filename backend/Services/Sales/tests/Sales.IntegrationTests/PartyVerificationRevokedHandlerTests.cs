using BB.Application.Caching;
using BB.Application.Realtime;
using Integration.Contracts.V1;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Integration.Client;
using Sales.Application.Features.Customers;
using Sales.Domain.Customers;
using Sales.Domain.Shared.ValueObjects;
using Sales.Infrastructure.AntiCorruptionLayer.Integration;

namespace Sales.IntegrationTests;

/// <summary>
/// docs/plans/INTEGRATION-PLAN.md phase I5, flow 3: a partner revoked a tax number. Every customer with it becomes Revoked with
/// one realtime change each, cached copies are dropped after the save, and a customer revoked already is left alone.
/// </summary>
public sealed class PartyVerificationRevokedHandlerTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeCustomers _customers = new();
    private readonly FakeRealtime _realtime = new();
    private readonly FakeCache _cache = new();

    private static Customer With(string taxNumber, string email)
    {
        var customer = Customer.Create("Revoke Test", email, "+999 5000", null, Now).Value;
        customer.SetTaxNumber(taxNumber, verified: true, "Registry Name", Now);
        return customer;
    }

    private PartyVerificationRevokedHandler Handler() => new(_customers, _realtime, _cache, NullLogger<PartyVerificationRevokedHandler>.Instance);

    private static IntegrationInboundEvent<PartyVerificationRevoked> Inbound(string taxNumber) =>
        new(Guid.NewGuid(), "mockpartner", "party-verification.revoked", "e-1", "party-verification",
            new PartyVerificationRevoked { TaxNumber = taxNumber, Reason = "deregistered" }, Now);

    [Fact]
    public async Task Every_customer_with_the_number_is_revoked_and_announced_and_its_cache_dropped_after_the_save()
    {
        var a = With("300123456700003", "a@revoke.invalid");
        var b = With("300123456700003", "b@revoke.invalid");
        var other = With("300999999900003", "c@revoke.invalid");
        _customers.All.AddRange([a, b, other]);
        var handler = Handler();
        var inbound = Inbound(" 300123456700003 ");

        await handler.HandleAsync(inbound, default);
        Assert.Empty(_cache.Tags);
        await handler.AfterSaveAsync(inbound, default);

        Assert.Equal(TaxNumberStatus.Revoked, a.TaxNumberStatus);
        Assert.Equal(TaxNumberStatus.Revoked, b.TaxNumberStatus);
        Assert.Equal(TaxNumberStatus.Verified, other.TaxNumberStatus);
        Assert.Equal([a.Id.Value.ToString(), b.Id.Value.ToString()], _realtime.Changes.Select(c => c.Id));
        Assert.All(_realtime.Changes, c => Assert.Equal((CustomerRealtime.Topic, RealtimeKind.Updated), (c.Topic, c.Kind)));
        Assert.Equal([CustomerCache.TagFor(a.Id.Value), CustomerCache.TagFor(b.Id.Value)], _cache.Tags);
    }

    [Fact]
    public async Task A_customer_revoked_already_or_an_unknown_number_changes_nothing()
    {
        var a = With("300123456700003", "a@revoke.invalid");
        Assert.True(a.RevokeTaxNumber());
        _customers.All.Add(a);
        var handler = Handler();

        await handler.HandleAsync(Inbound("300123456700003"), default);
        await handler.HandleAsync(Inbound("399999999999999"), default);
        await handler.AfterSaveAsync(Inbound("300123456700003"), default);

        Assert.Empty(_realtime.Changes);
        Assert.Empty(_cache.Tags);
    }

    [Fact]
    public async Task A_value_that_is_no_tax_number_is_ignored()
    {
        await Handler().HandleAsync(Inbound("not/a number!"), default);

        Assert.Empty(_realtime.Changes);
    }

    private sealed class FakeCustomers : ICustomerRepository
    {
        public List<Customer> All { get; } = [];

        public Task<IReadOnlyList<Customer>> ListByTaxNumberAsync(string taxNumber, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Customer>>([.. All.Where(c => c.TaxNumber == taxNumber)]);

        public Task<Customer?> GetByIdAsync(CustomerId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> EmailExistsAsync(Email email, CustomerId? excludeId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Add(Customer customer) => throw new NotSupportedException();

        public void Remove(Customer customer) => throw new NotSupportedException();
    }

    private sealed class FakeRealtime : IRealtimeNotifier
    {
        public List<(string Topic, string? Id, string Kind)> Changes { get; } = [];

        public void Changed(string topic, string entityType, string? entityId, string kind, Guid? userId = null) => Changes.Add((topic, entityId, kind));
    }

    private sealed class FakeCache : ICacheInvalidator
    {
        public List<string> Tags { get; } = [];

        public Task InvalidateAsync(params string[] tags)
        {
            Tags.AddRange(tags);
            return Task.CompletedTask;
        }
    }
}
