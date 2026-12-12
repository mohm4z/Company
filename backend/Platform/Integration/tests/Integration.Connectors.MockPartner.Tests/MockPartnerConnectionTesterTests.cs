using System.Net;
using System.Net.Http.Json;
using Integration.Connectors.Abstractions;
using Microsoft.AspNetCore.Mvc.Testing;
using MockPartner;

namespace Integration.Connectors.MockPartner.Tests;

/// <summary>
/// The mockpartner connector's "test connection" against the real mock partner app (backend/Tools/MockPartner, in
/// memory): a good key passes, a wrong key is a permanent failure, a partner answering 503 a transient one.
/// </summary>
public sealed class MockPartnerConnectionTesterTests : IClassFixture<WebApplicationFactory<MockPartnerEntryPoint>>, IAsyncLifetime
{
    private const string ApiKey = "mock-partner-dev-key";

    private readonly WebApplicationFactory<MockPartnerEntryPoint> _partner;
    private readonly HttpClient _admin;

    public MockPartnerConnectionTesterTests(WebApplicationFactory<MockPartnerEntryPoint> partner)
    {
        _partner = partner;
        _admin = partner.CreateClient();
    }

    public async Task InitializeAsync() => (await _admin.PostAsync(new Uri("/admin/reset", UriKind.Relative), null)).EnsureSuccessStatusCode();

    public Task DisposeAsync() => Task.CompletedTask;

    private ConnectorContext Context(string? apiKey) => new()
    {
        ConnectionId = "mockpartner",
        ConnectorId = MockPartnerConnector.Id,
        Settings = new MockPartnerSettings { BaseUrl = "http://localhost/" },
        Secrets = new Secrets(apiKey),
        Http = _partner.CreateClient(),
        CallId = Guid.NewGuid().ToString(),
    };

    [Fact]
    public async Task The_right_key_succeeds_and_reaches_the_partner()
    {
        var result = await new MockPartnerConnectionTester().TestAsync(Context(ApiKey), CancellationToken.None);

        Assert.Equal(ConnectorResultKind.Success, result.Kind);
        var stats = await _admin.GetFromJsonAsync<Stats>("/admin/stats");
        Assert.Equal(1, stats!.Requests["registry.verify"]);
    }

    [Fact]
    public async Task A_wrong_key_is_a_permanent_failure_and_the_message_never_holds_the_key()
    {
        var result = await new MockPartnerConnectionTester().TestAsync(Context("wrong-key-value"), CancellationToken.None);

        Assert.Equal(ConnectorResultKind.PermanentFailure, result.Kind);
        Assert.Contains("401", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong-key-value", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_key_throws_secret_not_set()
    {
        var exception = await Assert.ThrowsAsync<SecretNotSetException>(() =>
            new MockPartnerConnectionTester().TestAsync(Context(null), CancellationToken.None));

        Assert.Equal("ApiKey", exception.SecretName);
    }

    [Fact]
    public async Task A_partner_answering_503_is_a_transient_failure()
    {
        (await _admin.PutAsJsonAsync("/admin/mode", new { mode = "all503" })).EnsureSuccessStatusCode();

        var result = await new MockPartnerConnectionTester().TestAsync(Context(ApiKey), CancellationToken.None);

        Assert.Equal(ConnectorResultKind.TransientFailure, result.Kind);
    }

    [Theory]
    [InlineData("300000000000003", true, HttpStatusCode.OK)]
    [InlineData("300000000000000", false, HttpStatusCode.OK)]
    [InlineData("300000000000503", null, HttpStatusCode.ServiceUnavailable)]
    public async Task The_registry_answers_by_the_test_numbers(string taxNumber, bool? valid, HttpStatusCode status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/registry/verify") { Content = JsonContent.Create(new { taxNumber, country = "SA" }) };
        request.Headers.Add("X-Api-Key", ApiKey);

        using var response = await _admin.SendAsync(request);

        Assert.Equal(status, response.StatusCode);
        if (valid is { } expected)
        {
            var body = await response.Content.ReadFromJsonAsync<Verify>();
            Assert.Equal(expected, body!.IsValid);
        }
    }

    [Fact]
    public async Task The_registry_refuses_a_call_without_a_key()
    {
        using var response = await _admin.PostAsJsonAsync("/registry/verify", new { taxNumber = "300000000000003" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private sealed class Secrets(string? apiKey) : ISecretReader
    {
        public ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken) =>
            ValueTask.FromResult(name == MockPartnerConnector.ApiKeySecret ? apiKey : null);
    }

    private sealed record Stats(Dictionary<string, long> Requests);

    private sealed record Verify(bool IsValid);
}
