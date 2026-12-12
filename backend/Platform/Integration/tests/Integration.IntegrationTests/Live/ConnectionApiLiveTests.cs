extern alias mockpartner;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using MockPartnerEntryPoint = mockpartner::MockPartner.MockPartnerEntryPoint;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Two Integration.Api instances (two hosts with their own memory caches, one Oracle schema, one Redis) and the real
/// MockPartner app: the phase I2 exit checks of docs/plans/INTEGRATION-PLAN.md. Everything the console shows (the Development
/// log sink) while the hosts run is captured, so the tests can prove a secret never reaches a log.
/// </summary>
public sealed class LiveStack : IAsyncLifetime
{
    private readonly StringWriter _console = new();
    private TextWriter? _original;

    public WebApplicationFactory<MockPartnerEntryPoint> Partner { get; } = new();

    public IntegrationApiFactory A { get; private set; } = null!;

    public IntegrationApiFactory B { get; private set; } = null!;

    public string ConsoleText
    {
        get
        {
            lock (_console)
            {
                return _console.ToString();
            }
        }
    }

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable(IntegrationLiveFactAttribute.Variable) != "1")
        {
            return;
        }

        _original = Console.Out;
        Console.SetOut(new Tee(_original, _console));
        A = new IntegrationApiFactory(() => Partner.Server.CreateHandler());
        B = new IntegrationApiFactory(() => Partner.Server.CreateHandler());
        // Start one after the other: the first migrates and seeds, the second finds everything in place.
        _ = A.Server;
        _ = B.Server;
        // The tests point the shared mockpartner connection at http://localhost:5099; the compose stack uses
        // http://mockpartner:8080 on the same row, so the settings found here are put back at the end.
        var connection = await A.CreateClient().GetFromJsonAsync<JsonElement>(SharedConnection);
        _originalSettings = connection.GetProperty("settings").Clone();
    }

    public async Task DisposeAsync()
    {
        if (A is not null)
        {
            await RestoreSettingsAsync();
            await LiveOutbox.SettleAsync(A.Services, [string.Format(System.Globalization.CultureInfo.InvariantCulture, IntegrationApiFactory.ResultsTopicFormat, "sales")]);
            await A.DisposeAsync();
            await B.DisposeAsync();
            await AsyncWorkerLiveTests.DeleteResultsTopicAsync();
        }

        await Partner.DisposeAsync();
        if (_original is not null)
        {
            Console.SetOut(_original);
        }
    }

    private const string SharedConnection = "/integration/connections/mockpartner";

    private JsonElement? _originalSettings;

    private async Task RestoreSettingsAsync()
    {
        if (_originalSettings is not { } settings)
        {
            return;
        }

        var api = A.CreateClient();
        using var current = await api.GetAsync(new Uri(SharedConnection, UriKind.Relative));
        var etag = current.Headers.ETag!.Tag;
        var now = await current.Content.ReadFromJsonAsync<JsonElement>();
        if (now.GetProperty("settings").GetRawText() == settings.GetRawText())
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Put, SharedConnection) { Content = JsonContent.Create(new { settings }) };
        request.RequestUri = new Uri(SharedConnection + "/settings", UriKind.Relative);
        request.Headers.IfMatch.Add(System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag));
        using var response = await api.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private sealed class Tee(TextWriter first, StringWriter second) : TextWriter
    {
        public override Encoding Encoding => first.Encoding;

        public override void Write(char value)
        {
            first.Write(value);
            lock (second)
            {
                second.Write(value);
            }
        }

        public override void Write(string? value)
        {
            first.Write(value);
            lock (second)
            {
                second.Write(value);
            }
        }

        public override void WriteLine(string? value)
        {
            first.WriteLine(value);
            lock (second)
            {
                second.WriteLine(value);
            }
        }
    }
}

[CollectionDefinition(Name)]
public sealed class LiveCollection : ICollectionFixture<LiveStack>
{
    public const string Name = "Integration live stack";
}

[Collection(LiveCollection.Name)]
public sealed class ConnectionApiLiveTests(LiveStack stack)
{
    private const string Connection = "/integration/connections/mockpartner";
    private const string DevApiKey = "mock-partner-dev-key";

    [IntegrationLiveFact]
    public async Task A_connection_is_configured_and_tested_through_the_API_and_the_test_reaches_the_mock_partner()
    {
        var api = stack.A.CreateClient();
        var partner = stack.Partner.CreateClient();
        (await partner.PostAsync(new Uri("/admin/reset", UriKind.Relative), null)).EnsureSuccessStatusCode();
        await EnsureEnabledAsync(api);

        // Settings, validated against the connector's schema.
        var etag = await ETagAsync(api);
        using (var settings = await SendAsync(api, HttpMethod.Put, Connection + "/settings", new { settings = new { baseUrl = "http://localhost:5099" } }, etag))
        {
            Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
            etag = settings.Headers.ETag!.Tag;
        }

        // The secret, write-only.
        using (var secret = await SendAsync(api, HttpMethod.Put, Connection + "/secrets/ApiKey", new { value = DevApiKey }, etag))
        {
            Assert.Equal(HttpStatusCode.NoContent, secret.StatusCode);
            Assert.NotNull(secret.Headers.ETag);
        }

        using var test = await SendAsync(api, HttpMethod.Post, Connection + "/test", null, ifMatch: null, idempotencyKey: Guid.NewGuid().ToString());
        var result = await test.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        Assert.Equal("Success", result.GetProperty("outcome").GetString());
        var stats = await partner.GetFromJsonAsync<JsonElement>("/admin/stats");
        Assert.Equal(1, stats.GetProperty("requests").GetProperty("registry.verify").GetInt64());

        var connection = await api.GetFromJsonAsync<JsonElement>(Connection);
        var apiKey = connection.GetProperty("secrets").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "ApiKey");
        Assert.True(apiKey.GetProperty("isSet").GetBoolean());
        Assert.Equal(["isSet", "name", "updatedAtUtc"], apiKey.EnumerateObject().Select(p => p.Name).Order());
    }

    [IntegrationLiveFact]
    public async Task A_wrong_key_makes_the_test_fail_permanently_without_showing_the_key()
    {
        var api = stack.A.CreateClient();
        var wrong = "wrong-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var set = await SendAsync(api, HttpMethod.Put, Connection + "/secrets/ApiKey", new { value = wrong }, await ETagAsync(api)))
            {
                Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
            }

            using var test = await SendAsync(api, HttpMethod.Post, Connection + "/test", null, ifMatch: null, idempotencyKey: Guid.NewGuid().ToString());
            var body = await test.Content.ReadAsStringAsync();

            // A permanent vendor failure is Unavailable for callers (D7); the detail tells the operator why.
            Assert.Equal(HttpStatusCode.OK, test.StatusCode);
            Assert.Contains("\"outcome\":\"Unavailable\"", body, StringComparison.Ordinal);
            Assert.Contains("401", body, StringComparison.Ordinal);
            Assert.DoesNotContain(wrong, body, StringComparison.Ordinal);
        }
        finally
        {
            using var restore = await SendAsync(api, HttpMethod.Put, Connection + "/secrets/ApiKey", new { value = DevApiKey }, await ETagAsync(api));
            restore.EnsureSuccessStatusCode();
        }
    }

    [IntegrationLiveFact]
    public async Task Secrets_are_never_readable_through_any_API_or_log()
    {
        var a = stack.A.CreateClient();
        var b = stack.B.CreateClient();
        // A unique value, so any trace of it anywhere is this test's.
        var value = "it-secret-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var set = await SendAsync(a, HttpMethod.Put, Connection + "/secrets/ApiKey", new { value }, await ETagAsync(a)))
            {
                Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
            }

            // Used once (decrypted, cached in memory, sent to the partner as a header), so a leak on that path would show.
            using (await SendAsync(a, HttpMethod.Post, Connection + "/test", null, ifMatch: null, idempotencyKey: Guid.NewGuid().ToString()))
            {
            }

            foreach (var client in new[] { a, b })
            {
                foreach (var path in new[]
                         {
                             "/integration/connectors", "/integration/connections", Connection, Connection + "/effective",
                             "/integration/bindings", "/openapi/v1.json",
                         })
                {
                    var body = await client.GetStringAsync(path);
                    Assert.DoesNotContain(value, body, StringComparison.Ordinal);
                }
            }

            Assert.Contains("Integration", stack.ConsoleText, StringComparison.Ordinal);
            Assert.DoesNotContain(value, stack.ConsoleText, StringComparison.Ordinal);
        }
        finally
        {
            using var restore = await SendAsync(a, HttpMethod.Put, Connection + "/secrets/ApiKey", new { value = DevApiKey }, await ETagAsync(a));
            restore.EnsureSuccessStatusCode();
        }
    }

    [IntegrationLiveFact]
    public async Task Enable_and_disable_on_one_instance_are_seen_by_the_other_within_about_a_second()
    {
        var a = stack.A.CreateClient();
        var b = stack.B.CreateClient();
        await EnsureEnabledAsync(a);
        // B reads (and caches) the enabled connection first, so it has something to invalidate.
        Assert.True((await b.GetFromJsonAsync<JsonElement>(Connection + "/effective")).GetProperty("enabled").GetBoolean());

        var disabled = await ToggleAndWaitAsync(a, b, enable: false);
        var enabled = await ToggleAndWaitAsync(a, b, enable: true);

        Console.WriteLine($"[I2 exit] instance B saw disable after {disabled.TotalMilliseconds:F0} ms, enable after {enabled.TotalMilliseconds:F0} ms");
        Assert.True(disabled < TimeSpan.FromSeconds(1.5), $"disable seen after {disabled.TotalMilliseconds:F0} ms");
        Assert.True(enabled < TimeSpan.FromSeconds(1.5), $"enable seen after {enabled.TotalMilliseconds:F0} ms");
    }

    [IntegrationLiveFact]
    public async Task Changes_need_If_Match_and_POSTs_an_Idempotency_Key()
    {
        var api = stack.A.CreateClient();
        var body = new { settings = new { baseUrl = "http://localhost:5099" } };

        using (var missing = await SendAsync(api, HttpMethod.Put, Connection + "/settings", body, ifMatch: null))
        {
            Assert.Equal((HttpStatusCode)428, missing.StatusCode);
            Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);
        }

        // The ETag goes stale once someone else changes the connection.
        var loaded = await ETagAsync(api);
        using (var first = await SendAsync(api, HttpMethod.Put, Connection + "/settings", body, loaded))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.NotEqual(loaded, first.Headers.ETag!.Tag);
        }

        using (var stale = await SendAsync(api, HttpMethod.Put, Connection + "/settings", body, loaded))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using (var noKey = await SendAsync(api, HttpMethod.Post, Connection + "/disable", null, await ETagAsync(api)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        }

        using (var invalid = await SendAsync(api, HttpMethod.Put, Connection + "/settings", new { settings = new { baseUrl = "ftp://x", extra = 1 } }, await ETagAsync(api)))
        {
            var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.True(problem.GetProperty("errors").TryGetProperty("settings.baseUrl", out _));
            Assert.True(problem.GetProperty("errors").TryGetProperty("settings.extra", out _));
        }

        using (var unknownSecret = await SendAsync(api, HttpMethod.Put, Connection + "/secrets/Nope", new { value = "x" }, await ETagAsync(api)))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknownSecret.StatusCode);
        }

        using (var unknown = await api.GetAsync(new Uri("/integration/connections/no-such", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
    }

    [IntegrationLiveFact]
    public async Task The_catalog_shows_the_connector_with_its_settings_schema()
    {
        var api = stack.B.CreateClient();

        var connectors = await api.GetFromJsonAsync<JsonElement>("/integration/connectors");
        var mock = connectors.EnumerateArray().Single(c => c.GetProperty("id").GetString() == "mockpartner");

        Assert.Equal("uri", mock.GetProperty("settingsSchema").GetProperty("properties").GetProperty("baseUrl").GetProperty("format").GetString());
        var bindings = await api.GetFromJsonAsync<JsonElement>("/integration/bindings");
        Assert.Contains(bindings.EnumerateArray(), b => b.GetProperty("capabilityId").GetString() == "party-verification");
    }

    private static async Task<TimeSpan> ToggleAndWaitAsync(HttpClient a, HttpClient b, bool enable)
    {
        using (var toggle = await SendAsync(a, HttpMethod.Post, Connection + (enable ? "/enable" : "/disable"), null, await ETagAsync(a), Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.NoContent, toggle.StatusCode);
        }

        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            var effective = await b.GetFromJsonAsync<JsonElement>(Connection + "/effective");
            if (effective.GetProperty("enabled").GetBoolean() == enable)
            {
                return clock.Elapsed;
            }

            await Task.Delay(25);
        }

        return clock.Elapsed;
    }

    private static async Task EnsureEnabledAsync(HttpClient api)
    {
        var connection = await api.GetFromJsonAsync<JsonElement>(Connection);
        if (!connection.GetProperty("enabled").GetBoolean())
        {
            using var enable = await SendAsync(api, HttpMethod.Post, Connection + "/enable", null, await ETagAsync(api), Guid.NewGuid().ToString());
            enable.EnsureSuccessStatusCode();
        }
    }

    private static async Task<string> ETagAsync(HttpClient api)
    {
        using var response = await api.GetAsync(new Uri(Connection, UriKind.Relative));
        response.EnsureSuccessStatusCode();
        return response.Headers.ETag!.Tag;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient api, HttpMethod method, string path, object? body, string? ifMatch, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (ifMatch is not null)
        {
            request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(ifMatch));
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await api.SendAsync(request);
    }
}
