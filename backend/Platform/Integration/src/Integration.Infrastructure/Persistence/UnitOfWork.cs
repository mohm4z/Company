using Integration.Application.Abstractions;

namespace Integration.Infrastructure.Persistence;

/// <summary>IUnitOfWork over IntegrationDbContext: one SaveChanges = one transaction (audit entries in the same outbox commit).</summary>
internal sealed class UnitOfWork(IntegrationDbContext db) : IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
