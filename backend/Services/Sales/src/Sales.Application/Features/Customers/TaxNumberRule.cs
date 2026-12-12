using BB.Domain;
using Sales.Application.Abstractions;
using Sales.Domain.Customers;

namespace Sales.Application.Features.Customers;

/// <summary>
/// The tax-number step of creating and changing a customer (docs/plans/INTEGRATION-PLAN.md §16 flow 1): a new or changed
/// number is checked with the registry and the use case <b>waits</b>. Valid → stored Verified with the legal name;
/// not valid → 422 and nothing is saved; no answer (unavailable, disabled, timeout) → 503 with the error id and nothing
/// is saved. With verification Off the number is stored Unverified.
/// </summary>
public static class TaxNumberRule
{
    /// <summary>Applies <paramref name="normalizedTaxNumber"/> to <paramref name="customer"/>, or returns why it cannot.</summary>
    public static async Task<Result> ApplyAsync(
        Customer customer, string? normalizedTaxNumber, ITaxNumberVerifier verifier, CustomerOptions options, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (!customer.TaxNumberChangesTo(normalizedTaxNumber))
        {
            return Result.Success();
        }

        if (normalizedTaxNumber is null || options.TaxNumberVerification == TaxNumberVerification.Off)
        {
            customer.SetTaxNumber(normalizedTaxNumber, verified: false, verifiedLegalName: null, nowUtc);
            return Result.Success();
        }

        var check = await verifier.VerifyAsync(normalizedTaxNumber, cancellationToken);
        switch (check.Outcome)
        {
            case TaxNumberCheckOutcome.Valid:
                customer.SetTaxNumber(normalizedTaxNumber, verified: true, check.LegalName, nowUtc);
                return Result.Success();
            case TaxNumberCheckOutcome.Invalid:
                return Result.Failure(CustomerErrors.TaxNumberRejected);
            case TaxNumberCheckOutcome.TimedOut:
                return Result.Failure(CustomerErrors.TaxNumberVerificationTimedOut(check.ErrorId));
            default:
                return Result.Failure(CustomerErrors.TaxNumberVerificationUnavailable(check.ErrorId));
        }
    }
}
