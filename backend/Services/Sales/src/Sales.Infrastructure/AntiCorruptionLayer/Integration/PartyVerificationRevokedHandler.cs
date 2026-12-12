using BB.Application.Caching;
using BB.Application.Realtime;
using Integration.Contracts.V1;
using Microsoft.Extensions.Logging;
using Platform.Integration.Client;
using Sales.Application.Features.Customers;
using Sales.Domain.Customers;

namespace Sales.Infrastructure.AntiCorruptionLayer.Integration;

/// <summary>
/// A registry partner revoked a tax number (docs/plans/INTEGRATION-PLAN.md §16 flow 3, inbound event
/// <c>integration.inbound.party-verification.v1</c>): every customer with that number becomes
/// <see cref="TaxNumberStatus.Revoked"/>. The inbox consumer saves the changes with its inbox row, so the audit entries
/// (customers are audited) and one <c>sales.customers</c> realtime change per customer leave through Sales' outbox in the
/// same save; after it, every Sales pod drops the customers' cached copies. A number no customer has changes nothing.
/// </summary>
internal sealed partial class PartyVerificationRevokedHandler(
    ICustomerRepository customers, IRealtimeNotifier realtime, ICacheInvalidator cache, ILogger<PartyVerificationRevokedHandler> logger)
    : IIntegrationInboundHandler<PartyVerificationRevoked>
{
    private readonly List<Guid> _revoked = [];

    public async Task HandleAsync(IntegrationInboundEvent<PartyVerificationRevoked> inbound, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inbound);
        var normalized = Customer.NormalizeTaxNumber(inbound.Event.TaxNumber);
        if (normalized.IsFailure || normalized.Value is not { } taxNumber)
        {
            NotATaxNumber(logger, inbound.ReceiptId, inbound.PartnerId);
            return;
        }

        foreach (var customer in await customers.ListByTaxNumberAsync(taxNumber, cancellationToken))
        {
            if (customer.RevokeTaxNumber())
            {
                _revoked.Add(customer.Id.Value);
                realtime.Changed(CustomerRealtime.Topic, CustomerRealtime.EntityType, customer.Id.Value.ToString(), RealtimeKind.Updated);
            }
        }

        Revoked(logger, _revoked.Count, inbound.PartnerId, inbound.Event.Reason, inbound.ReceiptId);
    }

    public async Task AfterSaveAsync(IntegrationInboundEvent<PartyVerificationRevoked> inbound, CancellationToken cancellationToken)
    {
        if (_revoked.Count > 0)
        {
            await cache.InvalidateAsync([.. _revoked.Select(CustomerCache.TagFor)]);
        }
    }

    [LoggerMessage(EventId = 63, Level = LogLevel.Information, Message = "Tax number revoked by {IntegrationPartner} ({Reason}, receipt {ReceiptId}): {Count} customers marked Revoked")]
    private static partial void Revoked(ILogger logger, int count, string integrationPartner, string reason, Guid receiptId);

    [LoggerMessage(EventId = 64, Level = LogLevel.Warning, Message = "Revoked-tax-number event {ReceiptId} of {IntegrationPartner} carries no valid tax number; ignored")]
    private static partial void NotATaxNumber(ILogger logger, Guid receiptId, string integrationPartner);
}
