namespace Platform.Integration.Client;

/// <summary>Per-call options of a sync capability call (docs/plans/INTEGRATION-PLAN.md §7).</summary>
public sealed record InvokeOptions
{
    /// <summary>
    /// Required for non-idempotent operations (writes; the facade refuses the call without one): one value per business
    /// action, the same when that action is retried. Integration returns the kept reply for a repeated key, so the vendor
    /// is called at most once.
    /// </summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>A shorter deadline for this call than the capability's configured timeout.</summary>
    public TimeSpan? Timeout { get; init; }
}
