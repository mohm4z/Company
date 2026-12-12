using Integration.Application.Features.Bindings.Queries;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.ReadModels;

internal sealed class BindingReadStore(IntegrationDbContext db) : IBindingReadStore
{
    public async Task<IReadOnlyList<BindingRow>> ListAsync(CancellationToken cancellationToken) =>
        await db.Bindings.AsNoTracking().OrderBy(b => b.Id)
            .Select(b => new BindingRow(b.Id, b.ConnectionId, b.Enabled, b.Version, b.ChangedAtUtc, b.ChangedBy))
            .ToListAsync(cancellationToken);
}
