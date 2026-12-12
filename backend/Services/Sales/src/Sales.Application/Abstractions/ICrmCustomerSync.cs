using Sales.Domain.Customers;

namespace Sales.Application.Abstractions;

/// <summary>
/// Sends a customer to the partner CRM (docs/plans/INTEGRATION-PLAN.md §16 flow 2). Implemented in Infrastructure over
/// Integration's async <c>crm.upsert-customer</c>: the request joins the use case's transaction (outbox) and leaves only
/// if the customer is saved; the CRM id comes back later.
/// </summary>
public interface ICrmCustomerSync
{
    Task EnqueueUpsertAsync(Customer customer, CancellationToken cancellationToken);
}
