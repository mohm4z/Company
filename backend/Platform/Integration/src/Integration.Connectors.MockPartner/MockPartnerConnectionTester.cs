using System.Net;
using System.Net.Http.Json;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.MockPartner.Vendor;

namespace Integration.Connectors.MockPartner;

/// <summary>
/// "Test connection": one registry lookup of a fixed, always-valid tax number with the connection's API key. Read-only
/// at the vendor. 401/403 means the key is wrong; 5xx, a timeout or a refused connection means the partner is down.
/// </summary>
internal sealed class MockPartnerConnectionTester : IConnectionTester
{
    /// <summary>A number the mock partner always answers as valid (it does not end in 000, 503 or 999).</summary>
    internal const string ProbeTaxNumber = "300000000000003";

    public async Task<ConnectorResult<ConnectionTestInfo>> TestAsync(ConnectorContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.GetSettings<MockPartnerSettings>();
        var apiKey = await context.Secrets.GetRequiredAsync(context, MockPartnerConnector.ApiKeySecret, cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(settings.BaseUrl), "registry/verify"))
        {
            Content = JsonContent.Create(new RegistryVerifyRequest(ProbeTaxNumber, "SA")),
        };
        request.Headers.Add("X-Api-Key", apiKey);

        HttpResponseMessage response;
        try
        {
            response = await context.Http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            return ConnectorResult<ConnectionTestInfo>.TransientFailure($"The mock partner cannot be reached ({exception.HttpRequestError}).");
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return ConnectorResult<ConnectionTestInfo>.PermanentFailure($"The mock partner refused the API key (HTTP {(int)response.StatusCode}).");
            }

            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return ConnectorResult<ConnectionTestInfo>.TransientFailure($"The mock partner is unavailable (HTTP {(int)response.StatusCode}).");
            }

            if (!response.IsSuccessStatusCode)
            {
                return ConnectorResult<ConnectionTestInfo>.PermanentFailure($"The mock partner answered HTTP {(int)response.StatusCode}.");
            }

            var answer = await response.Content.ReadFromJsonAsync<RegistryVerifyResponse>(cancellationToken);
            return answer is { IsValid: true }
                ? ConnectorResult<ConnectionTestInfo>.Success(new ConnectionTestInfo("The registry answered and accepted the API key."))
                : ConnectorResult<ConnectionTestInfo>.PermanentFailure("The registry answered, but not as expected for the probe number.");
        }
    }
}
