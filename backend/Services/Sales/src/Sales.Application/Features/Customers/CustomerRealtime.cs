namespace Sales.Application.Features.Customers;

/// <summary>
/// The <c>sales.customers</c> realtime topic (docs/plans/CACHING-REALTIME-PLAN.md §6): a customer changed without a user's request
/// in this screen (a tax number revoked by the registry, docs/plans/INTEGRATION-PLAN.md §16 flow 3); the customers screen refetches.
/// </summary>
public static class CustomerRealtime
{
    public const string Topic = "sales.customers";

    public const string EntityType = "Customer";
}
