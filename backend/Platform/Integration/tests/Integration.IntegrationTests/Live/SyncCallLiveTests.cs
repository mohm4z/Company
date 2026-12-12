using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Phase I3 of docs/plans/INTEGRATION-PLAN.md through the real Integration.Api (gRPC capability service, Oracle, Redis, the
/// mockpartner connector calling the real MockPartner app): every row of the §7 outcome table a caller can meet, the
/// vendor call cancelled at the caller's deadline, the per-pod circuit breaker, and the calls log behind GET
/// /integration/calls.
/// </summary>
[Collection(LiveCollection.Name)]
public sealed class SyncCallLiveTests(LiveStack stack)
{
    private const string Connection = "/integration/connections/mockpartner";
    private const string Caller = "sales-api";

    [IntegrationLiveFact]
    public async Task A_valid_number_is_verified_and_its_call_is_in_the_calls_log()
    {
        await ReadyAsync();

        var reply = await VerifyAsync("300123456700003");

        Assert.Equal(Outcome.Success, reply.Info.Outcome);
        Assert.True(reply.Result.IsValid);
        Assert.Equal("Mock Trading Company 0003", reply.Result.LegalName);
        Assert.Empty(reply.Info.ErrorId);

        var call = await CallAsync(reply.Info.CallId);
        Assert.Equal(("Sync", "party-verification.verify", "mockpartner", Caller, "Success"),
            (Text(call, "direction"), Text(call, "operation"), Text(call, "connectionId"), Text(call, "caller"), Text(call, "outcome")));
    }

    [IntegrationLiveFact]
    public async Task A_number_the_registry_does_not_know_is_a_success_that_says_not_valid()
    {
        await ReadyAsync();

        var reply = await VerifyAsync("300123456789000");

        Assert.Equal(Outcome.Success, reply.Info.Outcome);
        Assert.False(reply.Result.IsValid);
    }

    [IntegrationLiveFact]
    public async Task The_registry_answering_503_is_unavailable_after_one_retry_with_an_error_id()
    {
        await ReadyAsync();
        await ModeAsync("all503");
        try
        {
            var reply = await VerifyAsync("300123456700003");

            Assert.Equal(Outcome.Unavailable, reply.Info.Outcome);
            Assert.Matches("^[0-9A-Z]{4}-[0-9A-Z]{4}$", reply.Info.ErrorId);
            Assert.Equal(2, await CounterAsync("registry.verify"));
            var call = await CallAsync(reply.Info.CallId);
            Assert.Equal((2, reply.Info.ErrorId), (call.GetProperty("attempt").GetInt32(), Text(call, "errorId")));
        }
        finally
        {
            await ModeAsync("normal");
        }
    }

    [IntegrationLiveFact]
    public async Task A_slow_registry_is_a_timeout_at_the_callers_deadline_and_the_vendor_call_is_cancelled()
    {
        await ReadyAsync();
        var watch = Stopwatch.StartNew();

        var reply = await VerifyAsync("300123456700999", TimeSpan.FromSeconds(2));
        watch.Stop();

        // The answer comes back before the caller's deadline (2 s − the 250 ms reserve), as a Timeout, not DEADLINE_EXCEEDED.
        Assert.Equal(Outcome.Timeout, reply.Info.Outcome);
        Assert.False(reply.Info.OutcomeUnknown);
        Assert.NotEmpty(reply.Info.ErrorId);
        Assert.InRange(watch.ElapsedMilliseconds, 1_500, 2_000);
        await WaitForAsync(async () => await CounterAsync("registry.verify.cancelled") == 1);
        Console.WriteLine($"[I3] slow registry: Timeout after {watch.ElapsedMilliseconds} ms with a 2 s deadline; vendor call cancelled");
    }

    [IntegrationLiveFact]
    public async Task A_disabled_connection_answers_disabled_without_a_vendor_call()
    {
        var api = stack.A.CreateClient();
        await ReadyAsync();
        await ToggleAsync(api, enable: false);
        try
        {
            var reply = await VerifyAsync("300123456700003");

            Assert.Equal(Outcome.Disabled, reply.Info.Outcome);
            Assert.NotEmpty(reply.Info.ErrorId);
            Assert.Equal(0, await CounterAsync("registry.verify"));
        }
        finally
        {
            await ToggleAsync(api, enable: true);
        }
    }

    [IntegrationLiveFact]
    public async Task A_caller_not_in_the_allow_list_gets_permission_denied_with_an_error_id()
    {
        await ReadyAsync();
        var client = new PartyVerification.PartyVerificationClient(stack.A.Channel("inventory-api"));

        var failure = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.VerifyAsync(new VerifyRequest { TaxNumber = "300123456700003" }));

        Assert.Equal(StatusCode.PermissionDenied, failure.StatusCode);
        Assert.NotNull(failure.Trailers.GetValue(IntegrationMetadata.ErrorIdTrailer));
        Assert.Equal(0, await CounterAsync("registry.verify"));
    }

    [IntegrationLiveFact]
    public async Task Without_a_service_token_or_the_scope_the_call_is_refused()
    {
        var anonymous = new PartyVerification.PartyVerificationClient(stack.A.Channel(clientId: null));
        var wrongScope = new PartyVerification.PartyVerificationClient(stack.A.Channel(Caller, scope: "sales.internal"));

        var none = await Assert.ThrowsAsync<RpcException>(async () => await anonymous.VerifyAsync(new VerifyRequest { TaxNumber = "300123456700003" }));
        var scope = await Assert.ThrowsAsync<RpcException>(async () => await wrongScope.VerifyAsync(new VerifyRequest { TaxNumber = "300123456700003" }));

        Assert.Equal(StatusCode.Unauthenticated, none.StatusCode);
        Assert.Equal(StatusCode.PermissionDenied, scope.StatusCode);
    }

    [IntegrationLiveFact]
    public async Task A_malformed_number_is_invalid_without_a_vendor_call()
    {
        await ReadyAsync();

        var reply = await VerifyAsync("no spaces allowed");

        Assert.Equal(Outcome.Invalid, reply.Info.Outcome);
        Assert.Equal(0, await CounterAsync("registry.verify"));
    }

    [IntegrationLiveFact]
    public async Task The_circuit_opens_after_the_policys_failures_and_then_no_vendor_call_is_made()
    {
        var api = stack.A.CreateClient();
        await ReadyAsync();
        await PolicyAsync(api, maxAttempts: 1, minimumThroughput: 3);
        await ModeAsync("all503");
        try
        {
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(Outcome.Unavailable, (await VerifyAsync("300123456700003")).Info.Outcome);
            }

            var open = await VerifyAsync("300123456700003");

            Assert.Equal(Outcome.Unavailable, open.Info.Outcome);
            Assert.Equal(3, await CounterAsync("registry.verify"));
            Assert.Contains("circuit", Text(await CallAsync(open.Info.CallId), "detail"), StringComparison.Ordinal);
        }
        finally
        {
            await ModeAsync("normal");
            // The default policy again: a changed policy also starts a fresh breaker.
            await PolicyAsync(api, maxAttempts: 8, minimumThroughput: 20);
        }

        Assert.Equal(Outcome.Success, (await VerifyAsync("300123456700003")).Info.Outcome);
    }

    [IntegrationLiveFact]
    public async Task The_calls_list_filters_and_pages_and_bodies_need_the_payloads_level()
    {
        var api = stack.A.CreateClient();
        await ReadyAsync();
        await LogLevelAsync(api, "Masked");
        try
        {
            var first = await VerifyAsync("300123456700003");
            var second = await VerifyAsync("300123456789000");

            var page = await api.GetFromJsonAsync<JsonElement>("/integration/calls?operation=party-verification.verify&caller=sales-api&pageSize=1");
            Assert.Equal(second.Info.CallId, Text(Assert.Single(page.GetProperty("items").EnumerateArray()), "callId"));
            var next = page.GetProperty("nextCursor").GetString();
            var older = await api.GetFromJsonAsync<JsonElement>($"/integration/calls?operation=party-verification.verify&caller=sales-api&pageSize=1&cursor={next}");
            Assert.Equal(first.Info.CallId, Text(Assert.Single(older.GetProperty("items").EnumerateArray()), "callId"));

            var details = await api.GetFromJsonAsync<JsonElement>($"/integration/calls/{first.Info.CallId}");
            Assert.True(details.GetProperty("payloadsVisible").GetBoolean());
            var request = Text(details, "requestPayload");
            Assert.Contains("***********0003", request, StringComparison.Ordinal);
            Assert.DoesNotContain("300123456700003", request, StringComparison.Ordinal);
            Assert.Contains("Mock Trading Company 0003", Text(details, "responsePayload"), StringComparison.Ordinal);

            using var missing = await api.GetAsync(new Uri($"/integration/calls/{Guid.NewGuid()}", UriKind.Relative));
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            await LogLevelAsync(api, "Metadata");
        }
    }

    private async Task<VerifyResponse> VerifyAsync(string taxNumber, TimeSpan? deadline = null)
    {
        var client = new PartyVerification.PartyVerificationClient(stack.A.Channel(Caller));
        return await client.VerifyAsync(
            new VerifyRequest { TaxNumber = taxNumber, CountryCode = "SA" },
            deadline: DateTime.UtcNow + (deadline ?? TimeSpan.FromSeconds(10)));
    }

    /// <summary>The connection enabled with the dev key and the partner reset, as every test starts.</summary>
    private async Task ReadyAsync()
    {
        var api = stack.A.CreateClient();
        var connection = await api.GetFromJsonAsync<JsonElement>(Connection);
        if (!connection.GetProperty("enabled").GetBoolean())
        {
            await ToggleAsync(api, enable: true);
        }

        var partner = stack.Partner.CreateClient();
        await ModeAsync("normal");
        (await partner.PostAsync(new Uri("/admin/reset", UriKind.Relative), null)).EnsureSuccessStatusCode();
    }

    private async Task ModeAsync(string mode)
    {
        using var response = await stack.Partner.CreateClient().PutAsJsonAsync("/admin/mode", new { mode });
        response.EnsureSuccessStatusCode();
    }

    private async Task<long> CounterAsync(string name)
    {
        var stats = await stack.Partner.CreateClient().GetFromJsonAsync<JsonElement>("/admin/stats");
        return stats.GetProperty("requests").TryGetProperty(name, out var value) ? value.GetInt64() : 0;
    }

    private async Task<JsonElement> CallAsync(string callId)
    {
        var details = await stack.A.CreateClient().GetFromJsonAsync<JsonElement>($"/integration/calls/{callId}");
        return details.GetProperty("call");
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task ToggleAsync(HttpClient api, bool enable)
    {
        using var toggle = await SendAsync(api, HttpMethod.Post, Connection + (enable ? "/enable" : "/disable"), null, await ETagAsync(api), Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NoContent, toggle.StatusCode);
    }

    private static async Task PolicyAsync(HttpClient api, int maxAttempts, int minimumThroughput)
    {
        var body = new
        {
            timeoutMs = 10_000, maxAttempts, retryInitialDelayMs = 30_000, retryMaxDelayMs = 3_600_000, breakerFailureRatioPercent = 50,
            breakerMinimumThroughput = minimumThroughput, breakerBreakSeconds = 15, concurrencyLimit = 50, rateLimitPerSecond = 0, ordered = true,
        };
        using var response = await SendAsync(api, HttpMethod.Put, $"{Connection}/policies/{IntegrationOperations.PartyVerificationVerify}", body, await ETagAsync(api));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task LogLevelAsync(HttpClient api, string level)
    {
        var connection = await api.GetFromJsonAsync<JsonElement>(Connection);
        var body = new { settings = connection.GetProperty("settings"), logLevel = level };
        using var response = await SendAsync(api, HttpMethod.Put, Connection + "/settings", body, await ETagAsync(api));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var until = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(until.Elapsed < TimeSpan.FromSeconds(5), "Timed out waiting.");
            await Task.Delay(50);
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
