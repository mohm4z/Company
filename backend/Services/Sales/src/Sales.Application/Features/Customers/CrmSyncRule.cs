using Sales.Application.Abstractions;
using Sales.Domain.Customers;

namespace Sales.Application.Features.Customers;

/// <summary>
/// When a customer goes to the partner CRM (docs/plans/INTEGRATION-PLAN.md §16 flow 2): only with a verified tax number, and
/// once per change of what the CRM keeps (name, email, tax number and its status). An update that changes none of them
/// (a phone or warehouse change) sends nothing.
/// </summary>
public static class CrmSyncRule
{
    /// <summary>What the CRM keeps of a customer; equal snapshots mean "nothing to send".</summary>
    public sealed record Snapshot(string Name, string Email, string? TaxNumber, TaxNumberStatus? Status, string? LegalName);

    public static Snapshot Of(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return new Snapshot(customer.Name, customer.Email.Value, customer.TaxNumber, customer.TaxNumberStatus, customer.VerifiedLegalName);
    }

    /// <param name="before">The customer before the change; null for a new customer.</param>
    public static async Task ApplyAsync(Snapshot? before, Customer customer, ICrmCustomerSync crm, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(crm);
        if (customer.TaxNumberStatus == TaxNumberStatus.Verified && before != Of(customer))
        {
            await crm.EnqueueUpsertAsync(customer, cancellationToken);
        }
    }
}
