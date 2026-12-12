using Integration.Application.Features.Connections.Queries;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.ReadModels;

/// <summary>
/// Management reads of connections. Secrets are projected to name and date only: the value columns (CIPHER_TEXT,
/// NONCE) are never selected here.
/// </summary>
internal sealed class ConnectionReadStore(IntegrationDbContext db) : IConnectionReadStore
{
    public async Task<IReadOnlyList<ConnectionRow>> ListAsync(CancellationToken cancellationToken)
    {
        var connections = await db.Connections.AsNoTracking().Include(c => c.Policies).OrderBy(c => c.Id).ToListAsync(cancellationToken);
        var secrets = await db.Secrets.AsNoTracking().Select(s => new { s.ConnectionId, s.Name, s.UpdatedAtUtc }).ToListAsync(cancellationToken);
        var bindings = await db.Bindings.AsNoTracking().Select(b => new { b.Id, b.ConnectionId }).ToListAsync(cancellationToken);
        return connections
            .Select(c => new ConnectionRow(
                c.Id, c.ConnectorId, c.Name, c.Enabled, c.SettingsJson, c.LogLevel, c.Version, c.ChangedAtUtc, c.ChangedBy,
                [.. c.Policies.Select(p => new PolicyRow(p.OperationId, p.Values))],
                [.. secrets.Where(s => s.ConnectionId == c.Id).OrderBy(s => s.Name).Select(s => new SecretRow(s.Name, s.UpdatedAtUtc))],
                [.. bindings.Where(b => b.ConnectionId == c.Id).Select(b => b.Id).Order()]))
            .ToList();
    }

    public async Task<ConnectionRow?> GetAsync(string id, CancellationToken cancellationToken)
    {
        var c = await db.Connections.AsNoTracking().Include(c => c.Policies).FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (c is null)
        {
            return null;
        }

        var secrets = await db.Secrets.AsNoTracking().Where(s => s.ConnectionId == id).OrderBy(s => s.Name)
            .Select(s => new SecretRow(s.Name, s.UpdatedAtUtc)).ToListAsync(cancellationToken);
        var bound = await db.Bindings.AsNoTracking().Where(b => b.ConnectionId == id).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(cancellationToken);
        return new ConnectionRow(
            c.Id, c.ConnectorId, c.Name, c.Enabled, c.SettingsJson, c.LogLevel, c.Version, c.ChangedAtUtc, c.ChangedBy,
            [.. c.Policies.Select(p => new PolicyRow(p.OperationId, p.Values))], secrets, bound);
    }
}
