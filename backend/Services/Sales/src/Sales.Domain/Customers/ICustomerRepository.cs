using Sales.Domain.Shared.ValueObjects;

namespace Sales.Domain.Customers;

/// <summary>Repository for the Customers aggregate.</summary>
public interface ICustomerRepository
{
    Task<Customer?> GetByIdAsync(CustomerId id, CancellationToken cancellationToken);

    Task<bool> EmailExistsAsync(Email email, CustomerId? excludeId, CancellationToken cancellationToken);

    /// <summary>Every customer with this (normalised) tax number, tracked for changes.</summary>
    Task<IReadOnlyList<Customer>> ListByTaxNumberAsync(string taxNumber, CancellationToken cancellationToken);

    void Add(Customer customer);

    void Remove(Customer customer);
}
