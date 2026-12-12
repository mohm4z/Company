using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BB.Domain;
using BB.Domain.Errors;
using BB.Observability.Errors;
using BB.Observability.Tests.Support;
using Microsoft.AspNetCore.TestHost;
using Serilog.Events;

namespace BB.Observability.Tests;

/// <summary>
/// Every non-2xx a building block produces is the one Problem Details answer with at least one platform code
/// (Constitution 5.6; docs/plans/ERROR-HANDLING-PLAN.md §6, §7, phase E2): the status-code pages give a body and a code to
/// the pipeline's empty 400 / 401 / 403 / 404 / 405 / 429, the exception handler answers an unreadable request with its
/// own status and a lost race or duplicate with 409, and a 500 carries its error id.
/// </summary>
public sealed partial class ProblemDetailsAnswerTests
{
    public static TheoryData<string, string, HttpStatusCode, string> Answers => new()
    {
        { "POST", "/body", HttpStatusCode.BadRequest, PlatformErrorCodes.Request.Malformed.Code },
        { "GET", "/empty-bad-request", HttpStatusCode.BadRequest, PlatformErrorCodes.Request.Malformed.Code },
        { "GET", "/unauthorized", HttpStatusCode.Unauthorized, PlatformErrorCodes.Authentication.Required.Code },
        { "GET", "/forbidden", HttpStatusCode.Forbidden, PlatformErrorCodes.Permission.Denied.Code },
        { "GET", "/no-such-route", HttpStatusCode.NotFound, PlatformErrorCodes.Route.NotFound.Code },
        { "DELETE", "/customers/42", HttpStatusCode.MethodNotAllowed, PlatformErrorCodes.Route.NotFound.Code },
        { "PUT", "/lost-race", HttpStatusCode.Conflict, PlatformErrorCodes.Concurrency.Conflict.Code },
        { "POST", "/duplicate", HttpStatusCode.Conflict, PlatformErrorCodes.Record.Duplicate.Code },
        { "POST", "/too-large", HttpStatusCode.RequestEntityTooLarge, PlatformErrorCodes.Request.PayloadTooLarge.Code },
        { "GET", "/rate-limited", HttpStatusCode.TooManyRequests, PlatformErrorCodes.RateLimit.Exceeded.Code },
        { "GET", "/fail", HttpStatusCode.InternalServerError, PlatformErrorCodes.Unexpected.Code },
    };

    [Theory]
    [MemberData(nameof(Answers))]
    public async Task Every_answer_has_its_platform_code_and_the_problem_shape(string method, string path, HttpStatusCode status, string code)
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        var response = await app.GetTestClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            // Malformed JSON for the body endpoint; ignored by the others.
            Content = new StringContent("{\"name\": ", Encoding.UTF8, "application/json"),
        });

        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.Equal(ErrorProblems.TitleOf((int)status), problem.GetProperty("title").GetString());
        Assert.Equal(ErrorProblems.TypeOf((int)status), problem.GetProperty("type").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));
        Assert.Equal([code], problem.GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToArray());
        Assert.Equal(code, Assert.Single(problem.GetProperty("details").EnumerateArray()).GetProperty("code").GetString());
        Assert.True(problem.TryGetProperty("traceId", out _));
        Assert.Matches(CodeFormat(), code);
        // Only the unexpected failure has an error id; the client errors are not errors (07 §2).
        Assert.Equal(status == HttpStatusCode.InternalServerError, problem.TryGetProperty("errorId", out var errorId));
        if (status == HttpStatusCode.InternalServerError)
        {
            Assert.True(ErrorId.IsValid(errorId.GetString()));
            Assert.Equal(ErrorProblems.UnexpectedDetail, problem.GetProperty("detail").GetString());
        }
        else
        {
            Assert.DoesNotContain(sink.Events, e => e.Level >= LogEventLevel.Error);
        }
    }

    [Fact]
    public async Task An_unreadable_body_is_a_client_error_without_the_reader_s_message()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        var response = await app.GetTestClient().PostAsync("/body", new StringContent("{\"name\": ", Encoding.UTF8, "application/json"));

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(PlatformErrorCodes.Request.Malformed.Message, body, StringComparison.Ordinal);
        Assert.DoesNotContain("JsonException", body, StringComparison.Ordinal);
        Assert.DoesNotContain("BodyRequest", body, StringComparison.Ordinal);
        Assert.Null(CapturingSink.Scalar(Assert.Single(sink.RequestLines), LogFields.ErrorId));
    }

    [Fact]
    public async Task A_hand_made_problem_keeps_its_codes_and_gets_its_details()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        // "/missing" is a hand-made 404 without a code (as some services still answer until phases E3 / E4).
        var response = await app.GetTestClient().GetAsync("/missing");
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("Not found", problem.GetProperty("title").GetString());
        Assert.Equal(PlatformErrorCodes.Route.NotFound.Code, problem.GetProperty("codes")[0].GetString());
        Assert.Equal(PlatformErrorCodes.Route.NotFound.Code, problem.GetProperty("details")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void Every_status_the_pipeline_answers_has_a_platform_code_of_its_kind()
    {
        foreach (var status in new[] { 400, 401, 403, 404, 405, 412, 413, 415, 428, 429, 500, 502, 503, 504 })
        {
            var code = ErrorProblems.FallbackCodeOf(status);
            Assert.NotNull(code);
            Assert.StartsWith("PLT", code.Code[4..], StringComparison.Ordinal);
            Assert.NotNull(ErrorProblems.TitleOf(status));
        }

        // Only the kinds whose status is generic have one: a 409 or 422 needs the code of what conflicted.
        Assert.Null(ErrorProblems.FallbackCodeOf(409));
        Assert.Null(ErrorProblems.FallbackCodeOf(422));
        Assert.Equal(ErrorType.Unauthenticated, ErrorProblems.FallbackCodeOf(401)!.Kind);
    }

    [GeneratedRegex("^(VAL|BUS|SEC|INT|SYS)-[A-Z]{3}-[0-9]{4}$")]
    private static partial Regex CodeFormat();
}
