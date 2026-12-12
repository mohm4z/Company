using System.Text.RegularExpressions;
using Integration.Contracts.V1;

namespace Integration.Application.Features.Invoke;

/// <summary>The contract checks of <c>party-verification.verify</c>.</summary>
public sealed partial class VerifyRequestValidator : ISyncRequestValidator<VerifyRequest>
{
    public IEnumerable<string> Validate(VerifyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TaxNumber().IsMatch(request.TaxNumber))
        {
            yield return "tax_number: 3-30 letters, digits or '-'";
        }

        if (request.HasCountryCode && !Country().IsMatch(request.CountryCode))
        {
            yield return "country_code: two upper-case letters (ISO 3166-1 alpha-2)";
        }
    }

    [GeneratedRegex("^[A-Za-z0-9-]{3,30}$")]
    private static partial Regex TaxNumber();

    [GeneratedRegex("^[A-Z]{2}$")]
    private static partial Regex Country();
}
