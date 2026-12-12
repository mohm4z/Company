using System.Net;
using System.Net.Http.Json;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.MockPartner.Vendor;
using Integration.Contracts.V1;

namespace Integration.Connectors.MockPartner;

/// <summary>
/// <c>crm.upsert-customer</c> (async) against the mock CRM (<c>PUT /crm/customers/{externalRef}</c>,
/// docs/plans/INTEGRATION-PLAN.md §16). Integration.Worker runs it with retries; the request id travels as
/// <c>Idempotency-Key</c>, so a repeated attempt (a retry after a timeout, or after a killed worker) has one effect at the
/// vendor. 401/403 → permanent failure (wrong key); 400 → invalid; 422 → rejected; 5xx and 429 → transient (retried later).
/// </summary>
internal sealed class MockPartnerUpsertCustomerHandler : IAsyncHandler<UpsertCustomerRequest, UpsertCustomerResult>
{
    public async Task<ConnectorResult<UpsertCustomerResult>> HandleAsync(
        UpsertCustomerRequest request, ConnectorContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.GetSettings<MockPartnerSettings>();
        var apiKey = await context.Secrets.GetRequiredAsync(context, MockPartnerConnector.ApiKeySecret, cancellationToken);

        var uri = new Uri(new Uri(settings.BaseUrl), "crm/customers/" + Uri.EscapeDataString(request.ExternalRef));
        using var message = new HttpRequestMessage(HttpMethod.Put, uri)
        {
            Content = JsonContent.Create(new CrmCustomerRequest(
                request.Name, request.Email, request.HasTaxNumber ? request.TaxNumber : null, request.HasLegalName ? request.LegalName : null)),
        };
        message.Headers.Add("X-Api-Key", apiKey);
        if (context.IdempotencyKey is { } key)
        {
            message.Headers.Add("Idempotency-Key", key);
        }

        using var response = await context.Http.SendAsync(message, cancellationToken);
        var status = (int)response.StatusCode;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return ConnectorResult<UpsertCustomerResult>.PermanentFailure($"The CRM refused the API key (HTTP {status}).");
        }

        if (status >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return ConnectorResult<UpsertCustomerResult>.TransientFailure($"The CRM is unavailable (HTTP {status}).");
        }

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            return ConnectorResult<UpsertCustomerResult>.Invalid("The CRM refused the request (HTTP 400).");
        }

        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            return ConnectorResult<UpsertCustomerResult>.Rejected("crm.refused", "The CRM refused the customer (HTTP 422).");
        }

        if (!response.IsSuccessStatusCode)
        {
            return ConnectorResult<UpsertCustomerResult>.PermanentFailure($"The CRM answered HTTP {status}.");
        }

        var answer = await response.Content.ReadFromJsonAsync<CrmCustomerResponse>(cancellationToken);
        return answer is { CrmCustomerId.Length: > 0 }
            ? ConnectorResult<UpsertCustomerResult>.Success(new UpsertCustomerResult { CrmCustomerId = answer.CrmCustomerId })
            : ConnectorResult<UpsertCustomerResult>.TransientFailure("The CRM answered without a customer id.");
    }
}
