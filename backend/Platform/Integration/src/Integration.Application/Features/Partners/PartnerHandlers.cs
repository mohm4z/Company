using System.Security.Cryptography;
using BB.Application.Caching;
using BB.Application.Security;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Domain.Partners;

namespace Integration.Application.Features.Partners;

/// <summary>Creates or replaces a partner (PUT). Without <see cref="Version"/> it creates; with it, it updates.</summary>
public sealed record PutPartnerCommand(
    string Id, string ConnectorId, string? Name, IReadOnlyList<string> AllowedEvents, IReadOnlyList<string> AllowedQueries,
    IReadOnlyList<string> IpAllowList, int RateLimitPerMinute, long? Version);

/// <summary>
/// <c>PUT /integration/partners/{id}</c> (docs/plans/INTEGRATION-PLAN.md §9, §11): a missing partner is created (disabled, no
/// keys) when no If-Match is sent; an existing one needs its version. Allowed events and queries must be ones the
/// connector declares. Audited; every Gateway pod sees the change within about a second.
/// </summary>
public sealed class PutPartnerCommandHandler(
    IPartnerRepository partners, IConnectorCatalog catalog, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user, ICacheInvalidator cache)
{
    public async Task<Result<bool>> Handle(PutPartnerCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var partner = await partners.GetAsync(command.Id, cancellationToken);
        var connectorId = partner?.ConnectorId ?? command.ConnectorId;
        if (partner is not null && !string.IsNullOrEmpty(command.ConnectorId) && command.ConnectorId != partner.ConnectorId)
        {
            return Result.Failure<bool>(PartnerErrors.ConnectorChanged(partner.ConnectorId));
        }

        var connector = catalog.Find(connectorId);
        if (connector is null)
        {
            return Result.Failure<bool>(PartnerErrors.ConnectorUnknown(connectorId));
        }

        var errors = new List<Error>();
        errors.AddRange(command.AllowedEvents.Where(e => !connector.InboundEvents.Contains(e, StringComparer.Ordinal)).Select(e => PartnerErrors.EventUnknown(connector.Id, e)));
        errors.AddRange(command.AllowedQueries.Where(q => !connector.InboundQueries.Contains(q, StringComparer.Ordinal)).Select(q => PartnerErrors.QueryUnknown(connector.Id, q)));
        if (errors.Count > 0)
        {
            return Result.Failure<bool>([.. errors]);
        }

        var now = clock.UtcNow;
        var actor = Actor.Of(user);
        var created = false;
        if (partner is null)
        {
            if (command.Version is not null)
            {
                return Result.Failure<bool>(PartnerErrors.NotFound(command.Id));
            }

            var made = Partner.Create(command.Id, connector.Id, command.Name, command.AllowedEvents, command.AllowedQueries, command.IpAllowList,
                command.RateLimitPerMinute, now, actor);
            if (made.IsFailure)
            {
                return Result.Failure<bool>([.. made.Errors]);
            }

            partners.Add(made.Value);
            created = true;
        }
        else
        {
            var current = Concurrency.Check(partner, command.Version);
            if (current.IsFailure)
            {
                return Result.Failure<bool>([.. current.Errors]);
            }

            var updated = partner.Update(command.Name, command.AllowedEvents, command.AllowedQueries, command.IpAllowList, command.RateLimitPerMinute, now, actor);
            if (updated.IsFailure)
            {
                return Result.Failure<bool>([.. updated.Errors]);
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await cache.InvalidateAsync(PartnerCache.PartnerTag(command.Id));
        return created;
    }
}

public sealed record SetPartnerEnabledCommand(string Id, bool Enabled, long? Version);

/// <summary>Enables or disables a partner: a disabled partner's webhooks get 401 on every Gateway pod within about a second.</summary>
public sealed class SetPartnerEnabledCommandHandler(
    IPartnerRepository partners, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user, ICacheInvalidator cache)
{
    public async Task<Result> Handle(SetPartnerEnabledCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var partner = await partners.GetAsync(command.Id, cancellationToken);
        if (partner is null)
        {
            return Result.Failure(PartnerErrors.NotFound(command.Id));
        }

        var current = Concurrency.Check(partner, command.Version);
        if (current.IsFailure)
        {
            return current;
        }

        if (partner.SetEnabled(command.Enabled, clock.UtcNow, Actor.Of(user)))
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await cache.InvalidateAsync(PartnerCache.PartnerTag(partner.Id));
        }

        return Result.Success();
    }
}

/// <summary>
/// <c>POST /integration/partners/{id}/keys</c>: a new key id and a random secret (32 bytes, base64url), the secret stored
/// encrypted (AES-256-GCM, D16) and returned this once. At most two active keys. The audit entry has the key id, never
/// the secret.
/// </summary>
public sealed class CreatePartnerKeyCommandHandler(
    IPartnerRepository partners, ISecretProtector protector, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user, ICacheInvalidator cache)
{
    public async Task<Result<CreatedPartnerKeyDto>> Handle(string partnerId, DateTime? expiresAtUtc, CancellationToken cancellationToken)
    {
        var partner = await partners.GetAsync(partnerId, cancellationToken);
        if (partner is null)
        {
            return Result.Failure<CreatedPartnerKeyDto>(PartnerErrors.NotFound(partnerId));
        }

        var now = clock.UtcNow;
        if (expiresAtUtc is { } expires && expires.ToUniversalTime() <= now)
        {
            return Result.Failure<CreatedPartnerKeyDto>(PartnerErrors.ExpiryInPast);
        }

        var keys = await partners.ListKeysAsync(partnerId, cancellationToken);
        if (keys.Count(k => k.IsActive(now)) >= PartnerErrors.MaxActiveKeys)
        {
            return Result.Failure<CreatedPartnerKeyDto>(PartnerErrors.TooManyActiveKeys);
        }

        var keyId = NewKeyId();
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expiry = expiresAtUtc?.ToUniversalTime();
        partners.AddKey(PartnerKey.Create(keyId, partnerId, protector.Protect(secret), now, expiry));
        partner.KeysChanged(now, Actor.Of(user));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await cache.InvalidateAsync(PartnerCache.PartnerTag(partnerId), PartnerCache.KeysTag);
        return new CreatedPartnerKeyDto(keyId, partnerId, secret, now, expiry);
    }

    /// <summary>Public, sent in <c>X-Partner-Key</c>: "pk-" and 24 random hex characters.</summary>
    internal static string NewKeyId() => "pk-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
}

/// <summary><c>POST /integration/partners/{id}/keys/{keyId}/revoke</c>: the key stops working on every Gateway pod within about a second.</summary>
public sealed class RevokePartnerKeyCommandHandler(
    IPartnerRepository partners, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user, ICacheInvalidator cache)
{
    public async Task<Result> Handle(string partnerId, string keyId, CancellationToken cancellationToken)
    {
        var partner = await partners.GetAsync(partnerId, cancellationToken);
        if (partner is null)
        {
            return Result.Failure(PartnerErrors.NotFound(partnerId));
        }

        var key = (await partners.ListKeysAsync(partnerId, cancellationToken)).FirstOrDefault(k => k.KeyId == keyId);
        if (key is null)
        {
            return Result.Failure(PartnerErrors.KeyNotFound(keyId));
        }

        var now = clock.UtcNow;
        if (!key.Revoke(now))
        {
            return Result.Failure(PartnerErrors.KeyAlreadyRevoked(keyId));
        }

        partner.KeysChanged(now, Actor.Of(user));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await cache.InvalidateAsync(PartnerCache.PartnerTag(partnerId), PartnerCache.KeysTag);
        return Result.Success();
    }
}

public sealed class GetPartnerQueryHandler(IPartnerRepository partners, IClock clock)
{
    public async Task<Result<PartnerDto>> Handle(string partnerId, CancellationToken cancellationToken)
    {
        var partner = await partners.GetAsync(partnerId, cancellationToken);
        return partner is null
            ? Result.Failure<PartnerDto>(PartnerErrors.NotFound(partnerId))
            : PartnerDto.From(partner, await partners.ListKeysAsync(partnerId, cancellationToken), clock.UtcNow);
    }
}

public interface IPartnerReadStore
{
    Task<IReadOnlyList<PartnerDto>> ListAsync(DateTime nowUtc, CancellationToken cancellationToken);
}

public sealed class ListPartnersQueryHandler(IPartnerReadStore store, IClock clock)
{
    public Task<IReadOnlyList<PartnerDto>> Handle(CancellationToken cancellationToken) => store.ListAsync(clock.UtcNow, cancellationToken);
}
