using System.Net;
using System.Net.Http.Json;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.MockPartner.Vendor;
using Integration.Contracts.V1;

namespace Integration.Connectors.MockPartner;

/// <summary>
/// <c>party-verification.verify</c> against the mock registry (<c>POST /registry/verify</c>, docs/plans/INTEGRATION-PLAN.md
/// §16): a translation only (D6). The registry's "not valid" is a successful answer with <c>is_valid = false</c>; the
/// caller decides what that means. 400 → <c>Invalid</c>; 401/403 → permanent failure (wrong key); 5xx and 429 →
/// transient (the pipeline retries once and counts it for the circuit breaker). Unreachable and cancelled calls are left
/// to the pipeline (HttpRequestException, OperationCanceledException).
/// </summary>
internal sealed class MockPartnerVerifyHandler : ISyncHandler<VerifyRequest, VerifyPartyResult>
{
    public async Task<ConnectorResult<VerifyPartyResult>> HandleAsync(VerifyRequest request, ConnectorContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.GetSettings<MockPartnerSettings>();
        var apiKey = await context.Secrets.GetRequiredAsync(context, MockPartnerConnector.ApiKeySecret, cancellationToken);

        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(settings.BaseUrl), "registry/verify"))
        {
            Content = JsonContent.Create(new RegistryVerifyRequest(request.TaxNumber, request.HasCountryCode ? request.CountryCode : null)),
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
            return ConnectorResult<VerifyPartyResult>.PermanentFailure($"The registry refused the API key (HTTP {status}).");
        }

        if (status >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return ConnectorResult<VerifyPartyResult>.TransientFailure($"The registry is unavailable (HTTP {status}).");
        }

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            return ConnectorResult<VerifyPartyResult>.Invalid("The registry refused the request (HTTP 400).");
        }

        if (!response.IsSuccessStatusCode)
        {
            return ConnectorResult<VerifyPartyResult>.PermanentFailure($"The registry answered HTTP {status}.");
        }

        var answer = await response.Content.ReadFromJsonAsync<RegistryVerifyResponse>(cancellationToken);
        if (answer is null)
        {
            return ConnectorResult<VerifyPartyResult>.TransientFailure("The registry answered with an empty body.");
        }

        var result = new VerifyPartyResult { IsValid = answer.IsValid };
        if (answer.LegalName is { } legalName)
        {
            result.LegalName = legalName;
        }

        if (answer.Status is { } registryStatus)
        {
            result.Status = registryStatus;
        }

        return ConnectorResult<VerifyPartyResult>.Success(result);
    }
}
