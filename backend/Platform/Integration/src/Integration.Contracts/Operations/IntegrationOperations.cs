using Integration.Contracts.V1;

namespace Integration.Contracts.Operations;

/// <summary>
/// Every capability operation with its mode (docs/plans/INTEGRATION-PLAN.md §6). A connector may implement only operations
/// listed here; the connector registry refuses to start otherwise. Ids are never renamed: a breaking change is a new
/// operation or a new package version (<c>integration.v2</c>).
/// </summary>
public static class IntegrationOperations
{
    public const string PartyVerificationVerify = "party-verification.verify";
    public const string CrmUpsertCustomer = "crm.upsert-customer";

    public static IReadOnlyList<OperationInfo> All { get; } =
    [
        new(PartyVerificationVerify, IntegrationCapabilities.PartyVerification, OperationMode.Sync, Idempotent: true)
        {
            RequestType = typeof(VerifyRequest),
            ResultType = typeof(VerifyPartyResult),
        },
        new(CrmUpsertCustomer, IntegrationCapabilities.Crm, OperationMode.Async, Idempotent: false)
        {
            RequestType = typeof(UpsertCustomerRequest),
            ResultType = typeof(UpsertCustomerResult),
        },
    ];

    /// <summary>The operation with <paramref name="operationId"/>, or null when the contract has no such operation.</summary>
    public static OperationInfo? Find(string operationId) =>
        All.FirstOrDefault(o => string.Equals(o.Id, operationId, StringComparison.Ordinal));

    /// <summary>The operation with <paramref name="operationId"/>; throws when the contract has no such operation.</summary>
    public static OperationInfo Get(string operationId) =>
        Find(operationId) ?? throw new ArgumentException($"Operation '{operationId}' is not in the contract.", nameof(operationId));
}
