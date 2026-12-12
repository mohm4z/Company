using BB.Application.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BB.Infrastructure.Idempotency;

/// <summary>
/// <see cref="IIdempotencyStore"/> on the service's own database: the primary key on KEY_HASH makes the claim atomic
/// across pods (the second insert fails and reads the first row). Every call uses its own scope, so nothing is tracked
/// by the request's DbContext. Expired rows are deleted now and then by the claims themselves (no job).
/// </summary>
public sealed class EfIdempotencyStore<TDbContext>(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, IOptions<IdempotencyOptions> options)
    : IIdempotencyStore
    where TDbContext : DbContext
{
    /// <summary>One claim in this many also deletes the expired rows.</summary>
    private const int CleanupEvery = 50;

    public async Task<IdempotencyClaim> ClaimAsync(string keyHash, string fingerprint, CancellationToken cancellationToken)
    {
        // A few rounds: a concurrent claim or an expired row can make an insert fail; the next round reads that row.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
            var records = db.Set<IdempotencyRecord>();
            var now = timeProvider.GetUtcNow().UtcDateTime;

            var existing = await records.AsNoTracking().SingleOrDefaultAsync(r => r.KeyHash == keyHash, cancellationToken);
            if (existing is not null)
            {
                var abandoned = existing.ResponseStatus is null && now - existing.CreatedAtUtc >= options.Value.InProgressTimeout;
                if (existing.ExpiresAtUtc <= now || abandoned)
                {
                    // Only that row: a claim that replaced it meanwhile has a new CREATED_AT_UTC and stays.
                    await records.Where(r => r.KeyHash == keyHash && r.CreatedAtUtc == existing.CreatedAtUtc
                        && (r.ExpiresAtUtc <= now || r.ResponseStatus == null)).ExecuteDeleteAsync(cancellationToken);
                    continue;
                }

                if (existing.Fingerprint != fingerprint)
                {
                    return IdempotencyClaim.Mismatch;
                }

                return existing.ResponseStatus is { } status
                    ? new IdempotencyClaim(IdempotencyClaimStatus.Completed, new IdempotentResponse(status, existing.ContentType, existing.Location, existing.Body ?? []))
                    : IdempotencyClaim.InProgress;
            }

            records.Add(new IdempotencyRecord
            {
                KeyHash = keyHash,
                Fingerprint = fingerprint,
                CreatedAtUtc = now,
                ExpiresAtUtc = now + options.Value.Retention,
            });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Another request claimed the key between the read and the insert: read its row.
                continue;
            }

            if (Random.Shared.Next(CleanupEvery) == 0)
            {
                await records.Where(r => r.ExpiresAtUtc <= now).ExecuteDeleteAsync(cancellationToken);
            }

            return IdempotencyClaim.Claimed with { ClaimedAtUtc = now };
        }

        return IdempotencyClaim.InProgress;
    }

    public async Task CompleteAsync(string keyHash, IdempotentResponse response, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        var record = await db.Set<IdempotencyRecord>().SingleOrDefaultAsync(r => r.KeyHash == keyHash, cancellationToken);
        if (record is null)
        {
            return;
        }

        record.ResponseStatus = response.StatusCode;
        record.ContentType = response.ContentType;
        record.Location = response.Location;
        record.Body = response.Body;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ReleaseAsync(string keyHash, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        await db.Set<IdempotencyRecord>().Where(r => r.KeyHash == keyHash && r.ResponseStatus == null).ExecuteDeleteAsync(cancellationToken);
    }
}
