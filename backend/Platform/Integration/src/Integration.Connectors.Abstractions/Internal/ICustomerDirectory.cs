namespace Integration.Connectors.Abstractions.Internal;

/// <summary>
/// Sales' internal customer API as connectors see it (docs/plans/INTEGRATION-PLAN.md D15, §9 "Query", §16 flow 4). An inbound
/// query handler asks through this port; Integration.Gateway implements it over gRPC
/// (<c>sales.internal.v1.SalesInternal</c>, its own service token with the scope <c>sales.internal</c>, round-robin over
/// every Sales pod, the partner's deadline passed on), so connectors stay free of gRPC, tokens and service addresses.
/// Outside the Gateway every call answers <see cref="ConnectorResultKind.PermanentFailure"/>.
/// </summary>
public interface ICustomerDirectory
{
    /// <summary>
    /// Whether any customer has <paramref name="taxNumber"/> and where the number stands. <see cref="ConnectorResultKind.Invalid"/>
    /// when Sales does not accept the number; <see cref="ConnectorResultKind.TransientFailure"/> when Sales cannot answer
    /// (down, too slow for <paramref name="deadline"/>, no service token); <see cref="ConnectorResultKind.PermanentFailure"/>
    /// when Sales refuses the Gateway (a configuration error).
    /// </summary>
    Task<ConnectorResult<CustomerTaxNumberStatus>> GetStatusByTaxNumberAsync(string taxNumber, DateTimeOffset? deadline, CancellationToken cancellationToken);
}

/// <summary>Where a tax number stands with Sales' customers. No other customer data.</summary>
/// <param name="Exists">True when at least one customer has the number.</param>
/// <param name="Status">Null when none has it; else <c>Verified</c>, <c>Unverified</c> or <c>Revoked</c>.</param>
public sealed record CustomerTaxNumberStatus(bool Exists, CustomerTaxNumberState? Status);

/// <summary>Sales' tax-number states, as connectors see them.</summary>
public enum CustomerTaxNumberState
{
    Unverified = 1,
    Verified = 2,
    Revoked = 3,
}
