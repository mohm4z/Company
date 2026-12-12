namespace BB.Application.Idempotency;

/// <summary>Completes the HTTP replay record and the endpoint's database writes in one request transaction.</summary>
public interface IAtomicIdempotency
{
    Task<IIdempotentTransaction?> BeginAsync(string keyHash, DateTime claimedAt, CancellationToken cancellationToken);
    Task ReleaseAsync(string keyHash, DateTime claimedAt, CancellationToken cancellationToken);
}

public interface IIdempotentTransaction : IAsyncDisposable
{
    Task CompleteAsync(IdempotentResponse response, CancellationToken cancellationToken);
}
