using BB.Application.Paging;
using Microsoft.EntityFrameworkCore;
using Sales.Application.Features.Customers;
using Sales.Application.Features.Customers.Queries;
using Sales.Domain.Customers;
using Sales.Domain.Warehouses;

namespace Sales.Infrastructure.Persistence.ReadModels;

/// <summary>
/// Read side: no tracking, projects straight to <see cref="CustomerDto"/> (with the default warehouse's name).
/// Round-3 item 4: every list query is served by an index, so a page costs the same however large the table is.
/// <list type="bullet">
/// <item>The list is ordered by UPPER(NAME), then EMAIL (unique), and pages are keyset pages on that pair (never
/// OFFSET), on index IX_CUSTOMERS_NAME_UPPER (UPPER(NAME), EMAIL).</item>
/// <item>Search is a prefix match on the name (case-insensitive), the email (stored lower-case) or the phone. Each of
/// the three is its own query branch on an index that starts with the searched column and carries the list order
/// (IX_CUSTOMERS_NAME_UPPER, IX_CUSTOMERS_EMAIL_NAME, IX_CUSTOMERS_PHONE_NAME), takes its first page-size rows, and the
/// three small sets are merged. One WHERE with OR instead makes Oracle walk the list index and filter every row, which
/// is the whole table for a rare prefix; one UNION without the per-branch limit sorts every match of a common prefix.</item>
/// <item>The total is counted only when asked for.</item>
/// </list>
/// </summary>
internal sealed class CustomerReadStore(SalesDbContext db) : ICustomerReadStore
{
    public async Task<CursorPage<CustomerDto>> ListAsync(
        string? search, CustomerCursor? after, int pageSize, bool includeTotal, CancellationToken cancellationToken)
    {
        var all = db.Customers.AsNoTracking();
        var take = pageSize + 1; // one row more than the page tells whether there is a next page, without a count
        IQueryable<Customer> page;
        int? totalCount = null;

        if (search is null)
        {
            page = InListOrder(After(all, after)).Take(take);
            if (includeTotal)
            {
                totalCount = await all.CountAsync(cancellationToken);
            }
        }
        else
        {
            var upper = search.ToUpperInvariant();
            var lower = search.ToLowerInvariant();
            var byName = all.Where(c => c.Name.ToUpper().StartsWith(upper));
            var byEmail = all.Where(c => c.Email.Value.StartsWith(lower));
            var byPhone = all.Where(c => c.Phone.StartsWith(search));

            page = InListOrder(
                    InListOrder(After(byName, after)).Take(take)
                        .Union(InListOrder(After(byEmail, after)).Take(take))
                        .Union(InListOrder(After(byPhone, after)).Take(take)))
                .Take(take);
            if (includeTotal)
            {
                totalCount = await byName.Union(byEmail).Union(byPhone).CountAsync(cancellationToken);
            }
        }

        // The cursor keeps the database's own UPPER(NAME), so the next page compares like the database orders.
        var rows = await page.Select(c => new { Customer = c, NameKey = c.Name.ToUpper() }).ToListAsync(cancellationToken);
        var shown = rows.Take(pageSize).ToList();
        var next = rows.Count > pageSize ? new CustomerCursor(shown[^1].NameKey, shown[^1].Customer.Email.Value).Encode() : null;
        return new CursorPage<CustomerDto>(await ToDtosAsync([.. shown.Select(r => r.Customer)], cancellationToken), next, totalCount);
    }

    private static IOrderedQueryable<Customer> InListOrder(IQueryable<Customer> query) =>
        query.OrderBy(c => c.Name.ToUpper()).ThenBy(c => c.Email.Value);

    private static IQueryable<Customer> After(IQueryable<Customer> query, CustomerCursor? after)
    {
        if (after is null)
        {
            return query;
        }

        var name = after.NameKey;
        var email = after.Email;
        // The first condition is implied by the second; it is there for Oracle: a plain bound on the index's first column
        // lets the range scan start at the cursor instead of filtering every row before it.
        return query.Where(c => string.Compare(c.Name.ToUpper(), name) >= 0
            && (string.Compare(c.Name.ToUpper(), name) > 0 || (c.Name.ToUpper() == name && string.Compare(c.Email.Value, email) > 0)));
    }

    public async Task<CustomerDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var customerId = new CustomerId(id);
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, cancellationToken);
        return customer is null ? null : (await ToDtosAsync([customer], cancellationToken))[0];
    }

    // IX_CUSTOMERS_TAX_NUMBER serves the filter; only the status column is read.
    public async Task<IReadOnlyList<TaxNumberStatus>> GetTaxNumberStatusesAsync(string normalizedTaxNumber, CancellationToken cancellationToken) =>
        await db.Customers.AsNoTracking()
            .Where(c => c.TaxNumber == normalizedTaxNumber && c.TaxNumberStatus != null)
            .Select(c => c.TaxNumberStatus!.Value)
            .ToListAsync(cancellationToken);

    // One extra query for the page's warehouses (a handful of rows), instead of a join on nullable typed ids.
    private async Task<IReadOnlyList<CustomerDto>> ToDtosAsync(IReadOnlyList<Customer> customers, CancellationToken cancellationToken)
    {
        var warehouseIds = customers.Where(c => c.DefaultWarehouseId.HasValue).Select(c => c.DefaultWarehouseId!.Value).Distinct().ToList();
        var warehouses = warehouseIds.Count == 0
            ? new Dictionary<WarehouseId, Warehouse>()
            : await db.Warehouses.AsNoTracking().Where(w => warehouseIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, cancellationToken);

        return customers
            .Select(c => c.ToDto(c.DefaultWarehouseId is { } wid ? warehouses.GetValueOrDefault(wid) : null))
            .ToList();
    }
}
