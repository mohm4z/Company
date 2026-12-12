namespace Sales.Application.Features.Customers;

/// <summary>
/// Cache tags of a customer read by id (round-3 item 4, docs/plans/CACHING-REALTIME-PLAN.md §5). The update and delete
/// handlers invalidate the customer's tag after their commit; the read side (Infrastructure) puts it on the entry, with
/// the warehouse tag too, because the cached DTO carries its default warehouse's name and state.
/// </summary>
public static class CustomerCache
{
    public static string TagFor(Guid id) => $"sales:customers:{id:N}";
}
