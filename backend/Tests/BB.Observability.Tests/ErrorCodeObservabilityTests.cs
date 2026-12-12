using System.Net;
using BB.Domain.Errors;
using System.Text.Json;
using BB.Observability.Metrics;
using BB.Observability.Tests.Support;
using Microsoft.AspNetCore.TestHost;

namespace BB.Observability.Tests;

/// <summary>
/// docs/plans/ERROR-HANDLING-PLAN.md E5: the codes of a failed answer reach the request line (<c>error.code</c>,
/// <c>error_codes</c>) and the failure counter (<c>company_http_server_failures_total</c>), next to the error id.
/// </summary>
public class ErrorCodeObservabilityTests
{
    [Fact]
    public async Task A_refusal_puts_its_codes_on_the_request_line()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        var response = await app.GetTestClient().PostAsync("/refused", content: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var codes = await CodesAsync(response);
        Assert.Equal([PlatformErrorCodes.Concurrency.VersionRequired.Code, PlatformErrorCodes.Idempotency.KeyRequired.Code], codes.Order(StringComparer.Ordinal));
        var line = Assert.Single(sink.RequestLines);
        Assert.Equal(codes[0], CapturingSink.Scalar(line, LogFields.ErrorCode));
        Assert.Equal(string.Join(',', codes), CapturingSink.Scalar(line, LogFields.ErrorCodes));
        Assert.Null(CapturingSink.Scalar(line, LogFields.ErrorId));
    }

    [Fact]
    public async Task An_unexpected_failure_has_its_code_and_its_error_id_on_the_request_line()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        var response = await app.GetTestClient().GetAsync("/fail");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var line = Assert.Single(sink.RequestLines);
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, CapturingSink.Scalar(line, LogFields.ErrorCode));
        Assert.Null(CapturingSink.Scalar(line, LogFields.ErrorCodes));
        Assert.Equal(body.RootElement.GetProperty("errorId").GetString(), CapturingSink.Scalar(line, LogFields.ErrorId));
    }

    [Fact]
    public async Task A_pipeline_answer_gets_the_code_of_its_status()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        await app.GetTestClient().GetAsync("/forbidden");

        Assert.Equal(PlatformErrorCodes.Permission.Denied.Code, CapturingSink.Scalar(Assert.Single(sink.RequestLines), LogFields.ErrorCode));
    }

    [Fact]
    public async Task A_success_has_no_code()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        await app.GetTestClient().GetAsync("/customers/42");

        Assert.Null(CapturingSink.Scalar(Assert.Single(sink.RequestLines), LogFields.ErrorCode));
    }

    [Fact]
    public async Task Failures_are_counted_by_code_and_status()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);
        var client = app.GetTestClient();

        await client.PostAsync("/refused", content: null);
        await client.GetAsync("/fail");
        var body = await (await client.GetAsync(PlatformMetrics.ScrapePath)).Content.ReadAsStringAsync();

        Assert.Equal("company.http.server.failures", FailureMetrics.InstrumentName);
        Assert.Matches(Series(PlatformErrorCodes.Concurrency.VersionRequired.Code, 400), body);
        Assert.Matches(Series(PlatformErrorCodes.Idempotency.KeyRequired.Code, 400), body);
        Assert.Matches(Series(PlatformErrorCodes.Unexpected.Code, 500), body);
    }

    private static string Series(string code, int status) =>
        $"company_http_server_failures_total\\{{[^}}]*error_code=\"{code}\"[^}}]*http_response_status_code=\"{status}\"";

    private static async Task<string[]> CodesAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("codes").EnumerateArray().Select(code => code.GetString()!).ToArray();
    }
}
