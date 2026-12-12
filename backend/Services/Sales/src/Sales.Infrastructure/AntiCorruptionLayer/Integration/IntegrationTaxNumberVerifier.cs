using Integration.Contracts.V1;
using Platform.Integration.Client;
using Sales.Application.Abstractions;

namespace Sales.Infrastructure.AntiCorruptionLayer.Integration;

/// <summary>
/// <see cref="ITaxNumberVerifier"/> over Integration's <c>party-verification.verify</c> (docs/plans/INTEGRATION-PLAN.md §7,
/// §16 flow 1), through <c>Platform.Integration.Client</c>: a sync gRPC call, round-robin over every Integration.Api
/// pod. Success + valid → Valid; Success + not valid, or Rejected → Invalid; Timeout → TimedOut; every other outcome
/// (Unavailable, Disabled, NotConfigured, Invalid, Forbidden) → Unavailable with the error id. The client already logged
/// the failure with that id.
/// </summary>
internal sealed class IntegrationTaxNumberVerifier(IIntegrationClient integration, TaxNumberRegistryOptions registry) : ITaxNumberVerifier
{
    public async Task<TaxNumberCheck> VerifyAsync(string taxNumber, CancellationToken cancellationToken)
    {
        var request = new VerifyRequest { TaxNumber = taxNumber };
        if (!string.IsNullOrWhiteSpace(registry.CountryCode))
        {
            request.CountryCode = registry.CountryCode;
        }

        var result = await integration.PartyVerification.VerifyAsync(request, cancellationToken);
        if (result.IsSuccess)
        {
            return result.Value!.IsValid
                ? new TaxNumberCheck(TaxNumberCheckOutcome.Valid, result.Value.HasLegalName ? result.Value.LegalName : null)
                : new TaxNumberCheck(TaxNumberCheckOutcome.Invalid);
        }

        return result.Outcome switch
        {
            IntegrationOutcome.Rejected => new TaxNumberCheck(TaxNumberCheckOutcome.Invalid, ErrorId: result.ErrorId),
            IntegrationOutcome.Timeout => new TaxNumberCheck(TaxNumberCheckOutcome.TimedOut, ErrorId: result.ErrorId),
            _ => new TaxNumberCheck(TaxNumberCheckOutcome.Unavailable, ErrorId: result.ErrorId),
        };
    }
}

/// <summary>Section <c>Sales:Customers:TaxRegistry</c>: the registry's country sent with every check (default SA).</summary>
internal sealed class TaxNumberRegistryOptions
{
    public string CountryCode { get; set; } = "SA";
}

/// <summary>Used when <c>Sales:Customers:TaxNumberVerification = Off</c>: never asked (the rule stores Unverified).</summary>
internal sealed class NoTaxNumberVerifier : ITaxNumberVerifier
{
    public Task<TaxNumberCheck> VerifyAsync(string taxNumber, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Tax number verification is Off in this environment.");
}
