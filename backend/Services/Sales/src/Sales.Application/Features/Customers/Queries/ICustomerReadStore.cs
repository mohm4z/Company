using BB.Application.Paging;

namespace Sales.Application.Features.Customers.Queries;

/// <summary>Read side of customers: projects straight to DTOs (no aggregate loading). Implemented in Infrastructure.</summary>
public interface ICustomerReadStore
{
    /// <summary>
    /// One page of customers ordered by name (case-insensitive) then email (unique), after <paramref name="after"/> (keyset paging). With a
    /// search term, only customers whose name, email or phone <b>starts with</b> it (case-insensitive), so an index serves
    /// the search. The total is counted only when <paramref name="includeTotal"/> is true.
    /// </summary>
    Task<CursorPage<CustomerDto>> ListAsync(string? search, CustomerCursor? after, int pageSize, bool includeTotal, CancellationToken cancellationToken);

    Task<CustomerDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// The tax-number status of every customer whose (normalised) tax number is <paramref name="normalizedTaxNumber"/>;
    /// empty when none has it. Always read from the source (not cached).
    /// </summary>
    Task<IReadOnlyList<Domain.Customers.TaxNumberStatus>> GetTaxNumberStatusesAsync(string normalizedTaxNumber, CancellationToken cancellationToken);
}
