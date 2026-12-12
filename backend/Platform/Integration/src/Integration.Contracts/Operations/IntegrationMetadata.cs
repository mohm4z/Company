namespace Integration.Contracts.Operations;

/// <summary>gRPC metadata and trailers of the capability services (docs/plans/INTEGRATION-PLAN.md §7).</summary>
public static class IntegrationMetadata
{
    /// <summary>
    /// Request metadata: the idempotency key of a non-idempotent sync operation (one per business action, the same when
    /// it is retried). Integration keeps the reply for 24 h per caller, operation and key, and passes the key to the
    /// connector.
    /// </summary>
    public const string IdempotencyKey = "idempotency-key";

    /// <summary>Trailer of a non-OK status: the error id Integration logged (same as BB.Grpc's server trailer).</summary>
    public const string ErrorIdTrailer = "error-id";

    /// <summary>Trailer of a non-OK status Integration decided (PERMISSION_DENIED): the calls-log row.</summary>
    public const string CallIdTrailer = "call-id";
}
