namespace BB.Application.Idempotency;

/// <summary>
/// Where <c>Idempotency-Key</c> requests are remembered (round-3 B-03): one row per key, claimed before the endpoint runs
/// and completed with its response, kept for <see cref="IdempotencyOptions.Retention"/>. Implemented on the service's own
/// database (BB.Infrastructure <c>EfIdempotencyStore</c>), so it is available exactly when the create itself is.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>Claims <paramref name="keyHash"/> for this request, or says why it cannot (and what to answer instead).</summary>
    Task<IdempotencyClaim> ClaimAsync(string keyHash, string fingerprint, CancellationToken cancellationToken);

    /// <summary>Records the response of a claimed key: later requests with the key get it back.</summary>
    Task CompleteAsync(string keyHash, IdempotentResponse response, CancellationToken cancellationToken);

    /// <summary>Drops a claimed key whose request failed (5xx, exception): a retry with the key runs again.</summary>
    Task ReleaseAsync(string keyHash, CancellationToken cancellationToken);
}

public enum IdempotencyClaimStatus
{
    /// <summary>The key is new (or expired): run the request.</summary>
    Claimed,

    /// <summary>Another request with the key is still running.</summary>
    InProgress,

    /// <summary>The key was used with a different request (other body, route values or path).</summary>
    Mismatch,

    /// <summary>The key's request already finished: answer with <see cref="IdempotencyClaim.Response"/>.</summary>
    Completed,
}

public sealed record IdempotencyClaim(IdempotencyClaimStatus Status, IdempotentResponse? Response = null)
{
    public DateTime? ClaimedAtUtc { get; init; }

    public static readonly IdempotencyClaim Claimed = new(IdempotencyClaimStatus.Claimed);
    public static readonly IdempotencyClaim InProgress = new(IdempotencyClaimStatus.InProgress);
    public static readonly IdempotencyClaim Mismatch = new(IdempotencyClaimStatus.Mismatch);
}

/// <summary>What is replayed: status, the two headers a create sets, and the body.</summary>
public sealed record IdempotentResponse(int StatusCode, string? ContentType, string? Location, byte[] Body);

public sealed class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    /// <summary>How long a key and its response are kept. Default 24 h.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// A claim older than this with no response is taken as abandoned (the pod stopped mid-request) and may be claimed
    /// again. Longer than any request runs. Default 2 min.
    /// </summary>
    public TimeSpan InProgressTimeout { get; set; } = TimeSpan.FromMinutes(2);
}
