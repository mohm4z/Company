using BB.Caching;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Domain.Shared;
using Integration.Infrastructure.Caching;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Infrastructure.Inbound;

/// <summary>A partner as the Gateway checks it.</summary>
internal sealed record PartnerConfig(
    string Id, string ConnectorId, bool Enabled, string[] AllowedEvents, string[] AllowedQueries, string[] IpAllowList, int RateLimitPerMinute, long Version);

/// <summary>A partner key with its decrypted secret: kept in this pod's memory only.</summary>
internal sealed record PartnerKeyConfig(string KeyId, string PartnerId, string Secret, DateTime? ExpiresAtUtc, DateTime? RevokedAtUtc)
{
    public bool IsActive(DateTime nowUtc) => RevokedAtUtc is null && (ExpiresAtUtc is null || ExpiresAtUtc > nowUtc);

    /// <summary>Never prints the secret.</summary>
    public override string ToString() => $"PartnerKeyConfig {{ KeyId = {KeyId}, PartnerId = {PartnerId} }}";
}

/// <summary>Partners and keys as the Gateway reads them.</summary>
internal interface IPartnerDirectory
{
    ValueTask<PartnerKeyConfig?> GetKeyAsync(string keyId, CancellationToken cancellationToken);

    ValueTask<PartnerConfig?> GetPartnerAsync(string partnerId, CancellationToken cancellationToken);
}

/// <summary>
/// Partners and keys for the Gateway (docs/plans/INTEGRATION-PLAN.md §10 "Config cache"): partners through <c>BB.Caching</c>
/// (L1 + Redis, 30 s, tag per partner); keys by key id with the decrypted secret in this pod's memory only (Redis switched
/// off for them, 5 min, one tag for every key). Management changes drop both through the backplane. An unknown key id is
/// cached as "none" too, so guessed ids do not reach Oracle on every request.
/// </summary>
internal sealed class PartnerDirectory(HybridCache cache, IServiceScopeFactory scopes) : IPartnerDirectory
{
    public const int Version = 1;

    private static readonly HybridCacheEntryOptions PartnerEntry = new()
    {
        Expiration = CachedConnectionConfigStore.Lifetime,
        LocalCacheExpiration = CachedConnectionConfigStore.Lifetime,
    };

    public static string PartnerKey(string id) => CacheKey.For("partner-config", Version, id);

    public static string KeyKey(string keyId) => CacheKey.For("partner-key", Version, keyId);

    public async ValueTask<PartnerKeyConfig?> GetKeyAsync(string keyId, CancellationToken cancellationToken)
    {
        if (keyId is not { Length: > 0 and <= 64 } || !keyId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            return null;
        }

        return await cache.GetOrCreateAsync<(IServiceScopeFactory Scopes, string Id), PartnerKeyConfig?>(
            KeyKey(keyId),
            (scopes, keyId),
            static async (state, token) =>
            {
                await using var scope = state.Scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
                var key = await db.PartnerKeys.AsNoTracking().FirstOrDefaultAsync(k => k.KeyId == state.Id, token);
                return key is null
                    ? null
                    : new PartnerKeyConfig(key.KeyId, key.PartnerId, scope.ServiceProvider.GetRequiredService<ISecretProtector>().Unprotect(key.Secret),
                        key.ExpiresAtUtc, key.RevokedAtUtc);
            },
            CachedSecretStore.Entry,
            [PartnerCache.KeysTag],
            cancellationToken);
    }

    public async ValueTask<PartnerConfig?> GetPartnerAsync(string partnerId, CancellationToken cancellationToken)
    {
        if (!Ids.IsValid(partnerId))
        {
            return null;
        }

        return await cache.GetOrCreateAsync<(IServiceScopeFactory Scopes, string Id), PartnerConfig?>(
            PartnerKey(partnerId),
            (scopes, partnerId),
            static async (state, token) =>
            {
                await using var scope = state.Scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
                var partner = await db.Partners.AsNoTracking().FirstOrDefaultAsync(p => p.Id == state.Id, token);
                return partner is null
                    ? null
                    : new PartnerConfig(partner.Id, partner.ConnectorId, partner.Enabled, [.. partner.AllowedEvents], [.. partner.AllowedQueries],
                        [.. partner.IpAllowList], partner.RateLimitPerMinute, partner.Version);
            },
            PartnerEntry,
            [PartnerCache.PartnerTag(partnerId)],
            cancellationToken);
    }
}
