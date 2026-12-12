using Integration.Domain.AsyncRequests;
using Integration.Domain.Bindings;
using Integration.Domain.Calls;
using Integration.Domain.Connections;
using Integration.Domain.InboundMessages;
using Integration.Domain.Partners;
using Integration.Domain.Secrets;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.Repositories;

internal sealed class ConnectionRepository(IntegrationDbContext db) : IConnectionRepository
{
    public Task<Connection?> GetAsync(string id, CancellationToken cancellationToken) =>
        db.Connections.Include(c => c.Policies).FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    public Task<bool> ExistsAsync(string id, CancellationToken cancellationToken) =>
        db.Connections.AnyAsync(c => c.Id == id, cancellationToken);

    public void Add(Connection connection) => db.Connections.Add(connection);
}

internal sealed class SecretRepository(IntegrationDbContext db) : ISecretRepository
{
    public Task<ConnectionSecret?> GetAsync(string connectionId, string name, CancellationToken cancellationToken) =>
        db.Secrets.FirstOrDefaultAsync(s => s.ConnectionId == connectionId && s.Name == name, cancellationToken);

    public async Task<IReadOnlyList<ConnectionSecret>> ListAllAsync(CancellationToken cancellationToken) =>
        await db.Secrets.ToListAsync(cancellationToken);

    public void Add(ConnectionSecret secret) => db.Secrets.Add(secret);
}

internal sealed class BindingRepository(IntegrationDbContext db) : IBindingRepository
{
    public Task<Binding?> GetAsync(string capabilityId, CancellationToken cancellationToken) =>
        db.Bindings.FirstOrDefaultAsync(b => b.Id == capabilityId, cancellationToken);

    public void Add(Binding binding) => db.Bindings.Add(binding);
}

internal sealed class PartnerKeyRepository(IntegrationDbContext db) : IPartnerKeyRepository
{
    public async Task<IReadOnlyList<PartnerKey>> ListAllAsync(CancellationToken cancellationToken) =>
        await db.PartnerKeys.ToListAsync(cancellationToken);
}

internal sealed class CallRepository(IntegrationDbContext db) : ICallRepository
{
    public void Add(Call call) => db.Calls.Add(call);
}

internal sealed class AsyncRequestRepository(IntegrationDbContext db) : IAsyncRequestRepository
{
    public Task<AsyncRequest?> GetAsync(Guid requestId, CancellationToken cancellationToken) =>
        db.AsyncRequests.FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);

    public void AddAction(AsyncRequestAction action) => db.Set<AsyncRequestAction>().Add(action);
}

internal sealed class PartnerRepository(IntegrationDbContext db) : IPartnerRepository
{
    public Task<Partner?> GetAsync(string id, CancellationToken cancellationToken) =>
        db.Partners.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public void Add(Partner partner) => db.Partners.Add(partner);

    public async Task<IReadOnlyList<PartnerKey>> ListKeysAsync(string partnerId, CancellationToken cancellationToken) =>
        await db.PartnerKeys.Where(k => k.PartnerId == partnerId).ToListAsync(cancellationToken);

    public void AddKey(PartnerKey key) => db.PartnerKeys.Add(key);
}

internal sealed class InboundMessageRepository(IntegrationDbContext db) : IInboundMessageRepository
{
    public Task<InboundMessage?> GetAsync(Guid receiptId, CancellationToken cancellationToken) =>
        db.InboundMessages.FirstOrDefaultAsync(m => m.Id == receiptId, cancellationToken);

    public void AddAction(InboundMessageAction action) => db.Set<InboundMessageAction>().Add(action);
}
