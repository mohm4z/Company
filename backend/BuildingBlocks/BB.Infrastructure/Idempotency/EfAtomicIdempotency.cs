using BB.Application.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BB.Infrastructure.Idempotency;

internal sealed class EfAtomicIdempotency<TDbContext>(TDbContext db) : IAtomicIdempotency where TDbContext : DbContext
{
    public async Task<IIdempotentTransaction?> BeginAsync(string keyHash, DateTime claimedAt, CancellationToken cancellationToken)
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var claim = Owned(keyHash, claimedAt);
            // A conditional write locks the receipt until the command and response commit, even past its claim timeout.
            var locked = await claim.ExecuteUpdateAsync(set => set.SetProperty(row => row.Fingerprint, row => row.Fingerprint), cancellationToken);
            if (locked == 1)
            {
                return new RequestTransaction(transaction, claim);
            }
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }

        await transaction.DisposeAsync();
        return null;
    }

    public async Task ReleaseAsync(string keyHash, DateTime claimedAt, CancellationToken cancellationToken) =>
        await Owned(keyHash, claimedAt).ExecuteDeleteAsync(cancellationToken);

    private IQueryable<IdempotencyRecord> Owned(string keyHash, DateTime claimedAt) =>
        db.Set<IdempotencyRecord>().Where(row => row.KeyHash == keyHash && row.CreatedAtUtc == claimedAt && row.ResponseStatus == null);

    private sealed class RequestTransaction(IDbContextTransaction transaction, IQueryable<IdempotencyRecord> claim) : IIdempotentTransaction
    {
        public async Task CompleteAsync(IdempotentResponse response, CancellationToken cancellationToken)
        {
            var rows = await claim.ExecuteUpdateAsync(set => set
                .SetProperty(row => row.ResponseStatus, response.StatusCode)
                .SetProperty(row => row.ContentType, response.ContentType)
                .SetProperty(row => row.Location, response.Location)
                .SetProperty(row => row.Body, response.Body), cancellationToken);
            if (rows != 1)
            {
                throw new InvalidOperationException("The request lost its idempotency receipt.");
            }

            await transaction.CommitAsync(cancellationToken);
        }

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
