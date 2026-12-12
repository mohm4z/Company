namespace Sales.Application.Features.Customers.Queries.GetTaxNumberStatus;

/// <summary>
/// Query: does any customer have this tax number, and where does it stand (docs/plans/INTEGRATION-PLAN.md §16 flow 4, a
/// partner's query through Integration.Gateway). The answer carries no other customer data.
/// </summary>
public sealed record GetTaxNumberStatusQuery(string TaxNumber);

/// <summary>The answer: <see cref="Status"/> is null when no customer has the number.</summary>
public sealed record TaxNumberStatusDto(bool Exists, Domain.Customers.TaxNumberStatus? Status);
