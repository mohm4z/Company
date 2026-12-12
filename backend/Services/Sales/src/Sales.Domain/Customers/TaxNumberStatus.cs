namespace Sales.Domain.Customers;

/// <summary>Where a customer's tax number stands with the tax registry (docs/plans/INTEGRATION-PLAN.md §16 flow 1).</summary>
public enum TaxNumberStatus
{
    /// <summary>Saved without a registry check (verification is Off in this environment).</summary>
    Unverified = 1,

    /// <summary>The registry confirmed it when it was set or last changed.</summary>
    Verified = 2,

    /// <summary>The registry withdrew it later (inbound webhook, phase I5).</summary>
    Revoked = 3,
}
