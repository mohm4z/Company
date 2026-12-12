using BB.Domain;
using Sales.Domain.Customers;

namespace Sales.Application.Features.Customers.Queries.GetTaxNumberStatus;

/// <summary>
/// Handles <see cref="GetTaxNumberStatusQuery"/>: the number is normalised as Create and Update store it (an invalid one
/// is a validation error), then read straight from the source (never cached: a revoke must show at once). With several
/// customers the strongest status wins: Verified, then Revoked, then Unverified.
/// </summary>
public sealed class GetTaxNumberStatusQueryHandler(ICustomerReadStore readStore)
{
    public async Task<Result<TaxNumberStatusDto>> Handle(GetTaxNumberStatusQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var normalized = Customer.NormalizeTaxNumber(query.TaxNumber);
        if (normalized.IsFailure)
        {
            return Result.Failure<TaxNumberStatusDto>([.. normalized.Errors]);
        }

        if (normalized.Value is null)
        {
            return CustomerErrors.TaxNumberInvalid;
        }

        var statuses = await readStore.GetTaxNumberStatusesAsync(normalized.Value, cancellationToken);
        return statuses.Count == 0
            ? new TaxNumberStatusDto(false, null)
            : new TaxNumberStatusDto(true, Strongest(statuses));
    }

    private static TaxNumberStatus Strongest(IReadOnlyCollection<TaxNumberStatus> statuses) =>
        statuses.Contains(TaxNumberStatus.Verified) ? TaxNumberStatus.Verified
        : statuses.Contains(TaxNumberStatus.Revoked) ? TaxNumberStatus.Revoked
        : TaxNumberStatus.Unverified;
}
