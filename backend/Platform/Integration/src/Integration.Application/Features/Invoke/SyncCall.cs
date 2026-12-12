using Integration.Contracts.Operations;

namespace Integration.Application.Features.Invoke;

/// <summary>
/// One sync call as the capability service received it (docs/plans/INTEGRATION-PLAN.md §7 "Inside Integration").
/// </summary>
/// <param name="Operation">The contract operation (mode Sync).</param>
/// <param name="Caller">The calling machine client (<c>client_id</c> of the service token).</param>
/// <param name="Deadline">The caller's gRPC deadline; null when it sent none (the client always sends one).</param>
/// <param name="IdempotencyKey">The <c>idempotency-key</c> metadata; required for non-idempotent operations.</param>
public sealed record SyncCall(OperationInfo Operation, string Caller, DateTimeOffset? Deadline, string? IdempotencyKey = null);
