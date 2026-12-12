using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Internal;

namespace Integration.Connectors.MockPartner;

/// <summary>
/// The mock partner's query <c>customer-status</c> (docs/plans/INTEGRATION-PLAN.md §9 "Query", §16 flow 4):
/// <c>GET /partners/v1/queries/customer-status?taxNumber=300123456700003</c> →
/// <code>{ "exists": true, "status": "verified" }</code>
/// <c>status</c> is <c>verified</c>, <c>unverified</c>, <c>revoked</c>, or null when no customer has the number. Nothing
/// else about the customers leaves. <c>taxNumber</c> is required (3-30 letters, digits or '-'; spaces and case do not
/// matter); any other parameter is refused, so a typo is not silently ignored.
/// </summary>
internal sealed class MockPartnerCustomerStatusHandler(ICustomerDirectory customers) : IInboundQueryHandler
{
    public const string TaxNumberParameter = "taxNumber";

    public async Task<ConnectorResult<object>> HandleAsync(
        string queryName, IReadOnlyDictionary<string, string> parameters, ConnectorContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(context);
        if (queryName != MockPartnerConnector.CustomerStatusQuery)
        {
            return ConnectorResult<object>.Invalid($"Unexpected query '{queryName}'.");
        }

        var unknown = parameters.Keys.Where(k => !string.Equals(k, TaxNumberParameter, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            return ConnectorResult<object>.Invalid($"Unknown parameter(s): {string.Join(", ", unknown)}. Only '{TaxNumberParameter}' is accepted.");
        }

        var taxNumber = parameters.GetValueOrDefault(TaxNumberParameter)?.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (taxNumber is not { Length: >= 3 and <= 30 } || !taxNumber.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return ConnectorResult<object>.Invalid($"'{TaxNumberParameter}' is required: 3-30 letters, digits or '-'.");
        }

        var answer = await customers.GetStatusByTaxNumberAsync(taxNumber, context.Deadline, cancellationToken);
        return answer.Kind switch
        {
            ConnectorResultKind.Success => ConnectorResult<object>.Success(new CustomerStatusAnswer(
                answer.Value!.Exists,
                answer.Value.Status switch
                {
                    CustomerTaxNumberState.Verified => "verified",
                    CustomerTaxNumberState.Unverified => "unverified",
                    CustomerTaxNumberState.Revoked => "revoked",
                    _ => null,
                })),
            ConnectorResultKind.Invalid => ConnectorResult<object>.Invalid(answer.Message ?? "The tax number was refused."),
            ConnectorResultKind.PermanentFailure => ConnectorResult<object>.PermanentFailure(answer.Message ?? "Sales refused the query."),
            _ => ConnectorResult<object>.TransientFailure(answer.Message ?? "Sales did not answer."),
        };
    }
}

/// <summary>The partner's answer to <c>customer-status</c> (JSON: <c>exists</c>, <c>status</c>).</summary>
public sealed record CustomerStatusAnswer(bool Exists, string? Status);
