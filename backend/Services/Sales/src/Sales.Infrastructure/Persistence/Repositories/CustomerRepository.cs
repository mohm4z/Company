using Microsoft.EntityFrameworkCore;
using Sales.Domain.Customers;
using Sales.Domain.Shared.ValueObjects;

namespace Sales.Infrastructure.Persistence.Repositories;

internal sealed class CustomerRepository(SalesDbContext db) : ICustomerRepository
{
    public Task<Customer?> GetByIdAsync(CustomerId id, CancellationToken cancellationToken) =>
        db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Customer>> ListByTaxNumberAsync(string taxNumber, CancellationToken cancellationToken) =>
        await db.Customers.Where(c => c.TaxNumber == taxNumber).ToListAsync(cancellationToken);

    public Task<bool> EmailExistsAsync(Email email, CustomerId? excludeId, CancellationToken cancellationToken)
    {
        var query = db.Customers.Where(c => c.Email.Value == email.Value);
        if (excludeId is { } excluded)
        {
            query = query.Where(c => c.Id != excluded);
        }

        return query.AnyAsync(cancellationToken);
    }

    public void Add(Customer customer) => db.Customers.Add(customer);

    public void Remove(Customer customer) => db.Customers.Remove(customer);
}
