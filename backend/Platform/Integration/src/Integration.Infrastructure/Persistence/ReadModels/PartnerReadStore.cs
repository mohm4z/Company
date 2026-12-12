using Integration.Application.Features.Partners;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.ReadModels;

internal sealed class PartnerReadStore(IntegrationDbContext db) : IPartnerReadStore
{
    public async Task<IReadOnlyList<PartnerDto>> ListAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        var partners = await db.Partners.AsNoTracking().OrderBy(p => p.Id).ToListAsync(cancellationToken);
        var keys = (await db.PartnerKeys.AsNoTracking().ToListAsync(cancellationToken)).ToLookup(k => k.PartnerId, StringComparer.Ordinal);
        return [.. partners.Select(p => PartnerDto.From(p, keys[p.Id], nowUtc))];
    }
}
