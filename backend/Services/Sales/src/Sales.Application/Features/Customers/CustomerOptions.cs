namespace Sales.Application.Features.Customers;

/// <summary>Section <c>Sales:Customers</c> (registered as a singleton by Infrastructure).</summary>
public sealed class CustomerOptions
{
    public const string SectionName = "Sales:Customers";

    /// <summary>
    /// <see cref="TaxNumberVerification.Required"/> (default): a new or changed tax number is checked with the registry
    /// through Integration and nothing is saved without its answer. <see cref="TaxNumberVerification.Off"/>: for
    /// environments without Integration; the tax number is saved as Unverified.
    /// </summary>
    public TaxNumberVerification TaxNumberVerification { get; set; } = TaxNumberVerification.Required;

    /// <summary>
    /// <see cref="CrmSync.Enabled"/> (default): a customer with a verified tax number is upserted into the partner CRM
    /// through Integration's async <c>crm.upsert-customer</c> when it is created or changed (docs/plans/INTEGRATION-PLAN.md §16
    /// flow 2). <see cref="CrmSync.Off"/>: nothing is sent (also implied by <see cref="TaxNumberVerification.Off"/>).
    /// </summary>
    public CrmSync CrmSync { get; set; } = CrmSync.Enabled;
}

public enum CrmSync
{
    Enabled = 1,
    Off = 2,
}

public enum TaxNumberVerification
{
    Required = 1,
    Off = 2,
}
