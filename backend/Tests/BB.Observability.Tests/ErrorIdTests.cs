using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BB.Domain.Errors;
using BB.Observability.Errors;
using BB.Observability.Logging;
using BB.Observability.Tests.Support;
using Elastic.CommonSchema.Serilog;
using Microsoft.AspNetCore.TestHost;
using Serilog.Events;

namespace BB.Observability.Tests;

/// <summary>docs/plans/LOGGING-PLAN.md §6: the error id, the 500 answer and the one Error line per failure.</summary>
public class ErrorIdTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string TraceParent = $"00-{TraceId}-00f067aa0ba902b7-01";

    [Fact]
    public void New_error_id_is_eight_crockford_characters_with_a_hyphen()
    {
        for (var i = 0; i < 1000; i++)
        {
            var id = ErrorId.New().ToString();
            Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$", id);
            Assert.True(ErrorId.IsValid(id));
        }
    }

    [Fact]
    public void Error_ids_are_random()
    {
        var ids = Enumerable.Range(0, 10_000).Select(_ => ErrorId.New().Value).ToHashSet();

        // 40 random bits: a collision among 10 000 has a probability of about 1 in 20 000.
        Assert.True(ids.Count >= 9_999);
        // Every character of the alphabet is used, in both halves.
        Assert.Equal(ErrorId.Alphabet.Length, ids.Select(id => id[0]).Distinct().Count());
        Assert.Equal(ErrorId.Alphabet.Length, ids.Select(id => id[8]).Distinct().Count());
    }

    [Theory]
    [InlineData("7K3Q-9XMA", true)]
    [InlineData("7K3Q9XMA", false)]
    [InlineData("7k3q-9xma", false)]
    [InlineData("7K3Q-9XMI", false)]
    [InlineData("7K3Q-9XMU", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Is_valid(string? value, bool expected) => Assert.Equal(expected, ErrorId.IsValid(value));

    [Fact]
    public async Task Unhandled_exception_answers_500_with_error_id_and_trace_id_and_no_exception_detail()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);
        var request = new HttpRequestMessage(HttpMethod.Get, "/orders/42/fail");
        request.Headers.Add("traceparent", TraceParent);

        var response = await app.GetTestClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        var problem = JsonDocument.Parse(body).RootElement;
        Assert.Equal(
            ["codes", "detail", "details", "errorId", "status", "title", "traceId", "type"],
            problem.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.6.1", problem.GetProperty("type").GetString());
        Assert.Equal("Internal Server Error", problem.GetProperty("title").GetString());
        Assert.Equal("An unexpected error occurred.", problem.GetProperty("detail").GetString());
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, problem.GetProperty("codes")[0].GetString());
        Assert.Equal(500, problem.GetProperty("status").GetInt32());
        Assert.True(ErrorId.IsValid(problem.GetProperty("errorId").GetString()));
        Assert.Equal(TraceId, problem.GetProperty("traceId").GetString());
        // Development environment, and still nothing about the exception.
        Assert.DoesNotContain("ORA-12541", body);
        Assert.DoesNotContain("InvalidOperationException", body);
        Assert.DoesNotContain("at ", body);
    }

    [Fact]
    public async Task One_error_line_per_error_id_with_the_exception_and_the_request_line_carries_the_same_id()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);
        var request = new HttpRequestMessage(HttpMethod.Get, "/orders/42/fail");
        request.Headers.Add("traceparent", TraceParent);

        var response = await app.GetTestClient().SendAsync(request);
        var errorId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorId").GetString();

        var error = Assert.Single(sink.Events, e => e.Level >= LogEventLevel.Error);
        Assert.Equal(LogEventLevel.Error, error.Level);
        Assert.IsType<InvalidOperationException>(error.Exception);
        Assert.Equal(errorId, CapturingSink.Scalar(error, LogFields.ErrorId));
        Assert.Equal(TraceId, CapturingSink.Scalar(error, LogFields.TraceId));
        Assert.Equal("Unhandled exception for GET /orders/{id}/fail", EcsFormatting.RenderLiteral(error));

        var line = Assert.Single(sink.RequestLines);
        Assert.Equal(LogEventLevel.Warning, line.Level);
        Assert.Equal(errorId, CapturingSink.Scalar(line, LogFields.ErrorId));
        Assert.Equal("500", CapturingSink.Scalar(line, LogFields.HttpResponseStatusCode));
        Assert.Equal("/orders/{id}/fail", CapturingSink.Scalar(line, LogFields.HttpRoute));
        Assert.Equal(1, sink.Events.Count(e => CapturingSink.Scalar(e, LogFields.ErrorId) == errorId && e.Level == LogEventLevel.Error));
    }

    [Fact]
    public async Task Error_document_has_the_error_id_next_to_the_exception_fields()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);
        var response = await app.GetTestClient().GetAsync("/orders/42/fail");
        var errorId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorId").GetString();
        var error = Assert.Single(sink.Events, e => e.Level == LogEventLevel.Error);

        // What the Elasticsearch sink sends.
        var json = JsonSerializer.Serialize(LogEventConverter.ConvertToEcs(error, EcsFormatting.Configuration()));

        var document = JsonDocument.Parse(json).RootElement;
        var errorField = document.GetProperty("error");
        Assert.Equal(errorId, errorField.GetProperty("id").GetString());
        Assert.Equal("System.InvalidOperationException", errorField.GetProperty("type").GetString());
        Assert.Contains("ORA-12541", errorField.GetProperty("message").GetString());
        Assert.Contains("TestService", errorField.GetProperty("stack_trace").GetString(), StringComparison.Ordinal);
        Assert.Equal("Error", document.GetProperty("log.level").GetString());
    }

    [Theory]
    [InlineData("POST", "/customers", HttpStatusCode.BadRequest)]
    [InlineData("GET", "/missing", HttpStatusCode.NotFound)]
    [InlineData("GET", "/conflict", HttpStatusCode.Conflict)]
    [InlineData("GET", "/no-such-route", HttpStatusCode.NotFound)]
    public async Task Client_errors_have_no_error_id_and_are_not_errors(string method, string path, HttpStatusCode status)
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        var response = await app.GetTestClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(problem.TryGetProperty("errorId", out _));
        Assert.True(problem.TryGetProperty("traceId", out _));
        Assert.DoesNotContain(sink.Events, e => e.Level >= LogEventLevel.Warning);
        Assert.Null(CapturingSink.Scalar(Assert.Single(sink.RequestLines), LogFields.ErrorId));
    }

    [Fact]
    public async Task Validation_problem_keeps_its_field_errors()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        var response = await app.GetTestClient().PostAsync("/customers", content: null);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Required", problem.GetProperty("errors").GetProperty("Name")[0].GetString());
    }

    [Fact]
    public async Task Request_cancelled_by_the_client_is_not_an_error()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.GetTestClient().GetAsync("/slow", cancel.Token));

        var line = await WaitForRequestLine(sink);
        Assert.Equal(LogEventLevel.Information, line.Level);
        Assert.Equal("499", CapturingSink.Scalar(line, LogFields.HttpResponseStatusCode));
        Assert.Null(CapturingSink.Scalar(line, LogFields.ErrorId));
        Assert.DoesNotContain(sink.Events, e => e.Level >= LogEventLevel.Warning);
    }

    private static async Task<LogEvent> WaitForRequestLine(CapturingSink sink)
    {
        for (var i = 0; i < 100 && sink.RequestLines.Count == 0; i++)
        {
            await Task.Delay(20);
        }

        return Assert.Single(sink.RequestLines);
    }
}
