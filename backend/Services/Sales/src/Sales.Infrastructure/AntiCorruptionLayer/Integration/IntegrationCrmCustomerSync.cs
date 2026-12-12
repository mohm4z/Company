using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Platform.Integration.Client;
using Sales.Application.Abstractions;
using Sales.Domain.Customers;

namespace Sales.Infrastructure.AntiCorruptionLayer.Integration;

/// <summary>
/// <see cref="ICrmCustomerSync"/> over Integration's async <c>crm.upsert-customer</c> (docs/plans/INTEGRATION-PLAN.md §8, §16
/// flow 2): the request goes to Sales' outbox, keyed and ordered by the customer id, so the upserts of one customer reach
/// the CRM in the order they were saved.
/// </summary>
internal sealed class IntegrationCrmCustomerSync(IIntegrationClient integration) : ICrmCustomerSync
{
    public async Task EnqueueUpsertAsync(Customer customer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customer);
        var id = customer.Id.Value.ToString();
        var request = new UpsertCustomerRequest { ExternalRef = id, Name = customer.Name, Email = customer.Email.Value };
        if (customer.TaxNumber is { } taxNumber)
        {
            request.TaxNumber = taxNumber;
        }

        if (customer.VerifiedLegalName is { } legalName)
        {
            request.LegalName = legalName;
        }

        await integration.EnqueueAsync(
            IntegrationOperations.CrmUpsertCustomer, request, new EnqueueOptions { CorrelationId = id, OrderingKey = id }, cancellationToken);
    }
}

/// <summary>CRM sync switched off (<c>Sales:Customers:CrmSync = Off</c>, or tax-number verification off).</summary>
internal sealed class NoCrmCustomerSync : ICrmCustomerSync
{
    public Task EnqueueUpsertAsync(Customer customer, CancellationToken cancellationToken) => Task.CompletedTask;
}
