using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BB.Observability;
using BB.Observability.Logging;
using BB.Observability.Tests.Support;
using Elastic.CommonSchema.Serilog;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Serilog.Events;
using Web.Bff.ClientErrors;
using Web.Bff.Errors;
using Web.Bff.RateLimiting;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/LOGGING-PLAN.md §10 "Browser errors": <c>POST /bff/client-errors</c> takes JavaScript errors of signed-in users
/// and writes one <c>web-frontend</c> <c>Error</c> document per report. The gateway runs on a TestServer with Web.Bff's
/// own registration (<see cref="ClientErrorEndpoints"/>, <see cref="AuthRateLimiting"/>) and the pipeline order of
/// Program.cs; a test scheme stands in for the access token.
/// </summary>
public sealed class ClientErrorTests : IAsyncLifetime
{
    private const string UserHeader = "X-Test-User";
    private const string UserId = "3f2a0c1e-7d4b-4a59-9f0e-1c2d3e4f5a6b";
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string LastTraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string ErrorIdValue = "Q4MZ-81RD";

    private readonly CapturingSink _sink = new();
    private WebApplication _gateway = null!;

    public async Task InitializeAsync() => _gateway = await StartGatewayAsync();

    public async Task DisposeAsync() => await _gateway.DisposeAsync();

    private IReadOnlyList<LogEvent> BrowserErrors =>
        _sink.Events.Where(e => CapturingSink.Scalar(e, LogFields.ServiceName) == "web-frontend").ToList();

    [Fact]
    public async Task Without_a_token_the_report_is_refused_with_401_and_nothing_is_logged_as_web_frontend()
    {
        var response = await Post(Report(), user: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(BrowserErrors);
    }

    [Fact]
    public async Task A_report_is_accepted_and_written_as_exactly_one_web_frontend_error_with_the_plan_fields()
    {
        var response = await Post(Report());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(0, response.Content.Headers.ContentLength ?? 0);

        var error = Assert.Single(BrowserErrors);
        Assert.Equal(LogEventLevel.Error, error.Level);
        Assert.Null(error.Exception);
        Assert.Equal(
            $"Browser error {ErrorIdValue} (render) on /sales/customers/:id: Cannot read properties of undefined (reading 'name')",
            EcsFormatting.RenderLiteral(error));
        Assert.Equal("browser", CapturingSink.Scalar(error, "SourceContext"));
        Assert.Equal("0.0.0+7438c48", CapturingSink.Scalar(error, LogFields.ServiceVersion));
        Assert.Equal("development", CapturingSink.Scalar(error, LogFields.ServiceEnvironment));
        Assert.Equal(ErrorIdValue, CapturingSink.Scalar(error, LogFields.ErrorId));
        Assert.Equal("TypeError", CapturingSink.Scalar(error, LogFields.ErrorType));
        Assert.Equal("Cannot read properties of undefined (reading 'name')", CapturingSink.Scalar(error, LogFields.ErrorMessage));
        Assert.StartsWith("TypeError: Cannot read", CapturingSink.Scalar(error, LogFields.ErrorStackTrace));
        Assert.Equal("render", CapturingSink.Scalar(error, LogFields.ErrorKind));
        Assert.Equal("/sales/customers/:id", CapturingSink.Scalar(error, LogFields.Route));
        Assert.Equal("/sales/customers/3f2a", CapturingSink.Scalar(error, LogFields.UrlPath));
        Assert.Equal("0.0.0+7438c48", CapturingSink.Scalar(error, LogFields.AppVersion));
        Assert.Equal(LastTraceId, CapturingSink.Scalar(error, LogFields.LastTraceId));
        Assert.Equal("Test browser/1.0", CapturingSink.Scalar(error, LogFields.UserAgentOriginal));
        Assert.Equal(UserId, CapturingSink.Scalar(error, LogFields.UserId));
        // The report request's trace: the same as Web.Bff's request line of it.
        Assert.Equal(TraceId, CapturingSink.Scalar(error, LogFields.TraceId));

        // The report itself is an ordinary web-bff request line.
        var line = Assert.Single(_sink.RequestLines);
        Assert.Equal(LogEventLevel.Information, line.Level);
        Assert.Equal("web-bff", CapturingSink.Scalar(line, LogFields.ServiceName));
        Assert.Equal("202", CapturingSink.Scalar(line, LogFields.HttpResponseStatusCode));
        Assert.Equal(TraceId, CapturingSink.Scalar(line, LogFields.TraceId));
        Assert.DoesNotContain(_sink.Events, e => e.Level >= LogEventLevel.Error && e != error);
    }

    [Fact]
    public async Task The_document_has_the_fields_in_their_ecs_places_on_the_console_and_in_the_elasticsearch_sink()
    {
        await Post(Report());
        var error = Assert.Single(BrowserErrors);

        var console = new StringWriter();
        new EcsTextFormatter<PlatformLogDocument>(EcsFormatting.Configuration()).Format(error, console);
        // What the Elasticsearch sink sends: the document serialized with System.Text.Json.
        var sink = JsonSerializer.Serialize(LogEventConverter.ConvertToEcs(error, EcsFormatting.Configuration()));

        foreach (var json in new[] { console.ToString(), sink })
        {
            var document = JsonDocument.Parse(json).RootElement;
            Assert.Equal("Error", document.GetProperty("log.level").GetString());
            Assert.Equal("browser", document.GetProperty("log").GetProperty("logger").GetString());
            Assert.StartsWith($"Browser error {ErrorIdValue} (render) on /sales/customers/:id: ", document.GetProperty("message").GetString());
            var service = document.GetProperty("service");
            Assert.Equal("web-frontend", service.GetProperty("name").GetString());
            Assert.Equal("0.0.0+7438c48", service.GetProperty("version").GetString());
            var errorField = document.GetProperty("error");
            Assert.Equal(ErrorIdValue, errorField.GetProperty("id").GetString());
            Assert.Equal("TypeError", errorField.GetProperty("type").GetString());
            Assert.Equal("Cannot read properties of undefined (reading 'name')", errorField.GetProperty("message").GetString());
            Assert.StartsWith("TypeError: Cannot read", errorField.GetProperty("stack_trace").GetString());
            var labels = document.GetProperty("labels");
            Assert.Equal("render", labels.GetProperty("error_kind").GetString());
            Assert.Equal("/sales/customers/:id", labels.GetProperty("route").GetString());
            Assert.Equal("0.0.0+7438c48", labels.GetProperty("app_version").GetString());
            Assert.Equal(LastTraceId, labels.GetProperty("last_trace_id").GetString());
            // The template copies of the id and message are not repeated as labels.
            Assert.False(labels.TryGetProperty("BrowserErrorId", out _));
            Assert.False(labels.TryGetProperty("BrowserErrorMessage", out _));
            Assert.False(document.TryGetProperty("metadata", out var metadata) && metadata.TryGetProperty("BrowserOccurredAt", out _));
            Assert.Equal("/sales/customers/3f2a", document.GetProperty("url").GetProperty("path").GetString());
            Assert.Equal(UserId, document.GetProperty("user").GetProperty("id").GetString());
            Assert.Equal("Test browser/1.0", document.GetProperty("user_agent").GetProperty("original").GetString());
            Assert.Equal(TraceId, document.GetProperty("trace.id").GetString());
            Assert.Equal(
                DateTimeOffset.Parse("2026-12-08T18:20:11.482Z", System.Globalization.CultureInfo.InvariantCulture),
                document.GetProperty("event").GetProperty("created").GetDateTimeOffset());
        }
    }

    [Theory]
    [InlineData("errorId", "Q4MZ81RD")]
    [InlineData("errorId", "q4mz-81rd")]
    [InlineData("errorId", "Q4MZ-81RU")]
    [InlineData("errorId", null)]
    [InlineData("kind", "console")]
    [InlineData("kind", null)]
    public async Task An_invalid_error_id_or_kind_is_a_400_and_nothing_is_logged(string field, string? value)
    {
        var report = Report();
        report[field] = value;

        var response = await Post(report);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Bad Request", problem.GetProperty("title").GetString());
        var code = field == "errorId" ? BffErrorCodes.ClientError.ErrorId.Invalid : BffErrorCodes.ClientError.Kind.Unknown;
        Assert.Equal(code.Code, Assert.Single(problem.GetProperty("codes").EnumerateArray()).GetString());
        Assert.False(problem.TryGetProperty("errorId", out _));
        Assert.Empty(BrowserErrors);
    }

    [Fact]
    public async Task A_body_that_is_not_json_is_a_400()
    {
        var response = await Send(new StringContent("not json", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(BrowserErrors);
    }

    [Fact]
    public async Task A_report_over_16_KB_is_a_413_with_or_without_a_content_length()
    {
        var report = Report();
        report["stack"] = new string('x', ClientErrorEndpoints.MaxBodyBytes);
        var json = JsonSerializer.Serialize(report);

        var withLength = await Send(new StringContent(json, Encoding.UTF8, "application/json"));
        // Chunked: no Content-Length, so the endpoint stops reading at the limit.
        var chunked = await Send(new StreamContent(new NoLengthStream(Encoding.UTF8.GetBytes(json))));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, withLength.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, chunked.StatusCode);
        var problem = await withLength.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(BffErrorCodes.ClientError.Report.TooLarge.Code, Assert.Single(problem.GetProperty("codes").EnumerateArray()).GetString());
        Assert.Equal(
            ClientErrorEndpoints.MaxBodyBytes,
            Assert.Single(problem.GetProperty("details").EnumerateArray()).GetProperty("params").GetProperty("max").GetInt32());
        Assert.Empty(BrowserErrors);
    }

    [Fact]
    public async Task Message_and_stack_are_cut_to_their_limits()
    {
        var report = Report();
        report["message"] = new string('m', 3_000);
        report["stack"] = new string('s', 12_000);

        Assert.Equal(HttpStatusCode.Accepted, (await Post(report)).StatusCode);

        var error = Assert.Single(BrowserErrors);
        Assert.Equal(ClientErrorEndpoints.MaxMessageLength, CapturingSink.Scalar(error, LogFields.ErrorMessage)!.Length);
        Assert.Equal(ClientErrorEndpoints.MaxStackLength, CapturingSink.Scalar(error, LogFields.ErrorStackTrace)!.Length);
    }

    [Fact]
    public async Task The_31st_report_of_a_user_in_a_minute_is_refused_with_429_and_other_users_are_not_affected()
    {
        for (var i = 0; i < 30; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await Post(Report())).StatusCode);
        }

        var refused = await Post(Report());
        var otherUser = await Post(Report(), user: "another-user");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.Accepted, otherUser.StatusCode);
        Assert.Equal(31, BrowserErrors.Count);
    }

    [Theory]
    [InlineData("/sales/customers/3f2a?token=secret-value#section", "/sales/customers/3f2a")]
    [InlineData("/sales/customers?search=secret-value", "/sales/customers")]
    [InlineData("https://evil.example/secret-value", null)]
    public async Task Url_path_never_holds_a_query_string_or_hash(string path, string? expected)
    {
        var report = Report();
        report["path"] = path;

        Assert.Equal(HttpStatusCode.Accepted, (await Post(report)).StatusCode);

        var error = Assert.Single(BrowserErrors);
        Assert.Equal(expected, CapturingSink.Scalar(error, LogFields.UrlPath));
        Assert.DoesNotContain("secret-value", CapturingSink.Everything(error));
    }

    [Fact]
    public async Task The_user_comes_from_the_token_only()
    {
        var report = Report();
        report["userId"] = "someone-else";
        report["user"] = "someone-else";
        report["user.id"] = "someone-else";

        Assert.Equal(HttpStatusCode.Accepted, (await Post(report)).StatusCode);

        var error = Assert.Single(BrowserErrors);
        Assert.Equal(UserId, CapturingSink.Scalar(error, LogFields.UserId));
        Assert.DoesNotContain("someone-else", CapturingSink.Everything(error));
    }

    [Fact]
    public async Task A_last_trace_id_that_is_not_a_trace_id_is_left_out()
    {
        var report = Report();
        report["lastTraceId"] = "not-a-trace-id";

        Assert.Equal(HttpStatusCode.Accepted, (await Post(report)).StatusCode);

        Assert.Null(CapturingSink.Scalar(Assert.Single(BrowserErrors), LogFields.LastTraceId));
    }

    private static Dictionary<string, string?> Report() => new()
    {
        ["errorId"] = ErrorIdValue,
        ["kind"] = "render",
        ["type"] = "TypeError",
        ["message"] = "Cannot read properties of undefined (reading 'name')",
        ["stack"] = "TypeError: Cannot read properties of undefined (reading 'name')\n    at CustomerCard (assets/index-3f9a.js:1:20412)",
        ["path"] = "/sales/customers/3f2a",
        ["route"] = "/sales/customers/:id",
        ["appVersion"] = "0.0.0+7438c48",
        ["lastTraceId"] = LastTraceId,
        ["occurredAt"] = "2026-12-08T18:20:11.482Z",
    };

    private Task<HttpResponseMessage> Post(Dictionary<string, string?> report, string? user = UserId) =>
        Send(JsonContent.Create(report), user);

    private Task<HttpResponseMessage> Send(HttpContent content, string? user = UserId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, ClientErrorEndpoints.Path) { Content = content };
        request.Headers.Add("traceparent", $"00-{TraceId}-00f067aa0ba902b7-01");
        request.Headers.UserAgent.ParseAdd("Test browser/1.0");
        if (user is not null)
        {
            request.Headers.Add(UserHeader, user);
        }

        return _gateway.GetTestClient().SendAsync(request);
    }

    private async Task<WebApplication> StartGatewayAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        // Only the capturing sink: these tests write nothing to a local Elasticsearch.
        builder.Configuration["Observability:Elasticsearch:Enabled"] = "false";
        // No Redis: the rate limits fall back to this host's own windows (the shared counters: SharedStateTests).
        builder.Configuration["Redis:Cache:ConnectionString"] = "127.0.0.1:1";
        builder.Configuration["Redis:Coordination:ConnectionString"] = "127.0.0.1:1";
        builder.AddPlatformObservability("web-bff", logger => logger.WriteTo.Sink(_sink));
        builder.Services.AddAuthentication(TestAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthentication>(TestAuthentication.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddAuthRateLimiting(builder.Configuration);
        builder.AddClientErrorReporting();

        var app = builder.Build();
        // The order of Program.cs.
        app.UsePlatformObservability();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapClientErrorEndpoints();
        await app.StartAsync();
        return app;
    }

    /// <summary>Stands in for the access token: the <c>sub</c> of the signed-in user, from a test header.</summary>
    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(UserHeader, out var subject))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity(
                [new Claim("sub", subject.ToString()), new Claim("name", "Alice Example"), new Claim("email", "alice@example.com")],
                SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    /// <summary>A request body whose length is unknown (sent chunked).</summary>
    private sealed class NoLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();
    }
}
