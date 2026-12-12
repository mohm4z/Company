namespace Integration.Application.Abstractions;

/// <summary>One SaveChanges = one transaction (with the audit entries in the outbox).</summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
