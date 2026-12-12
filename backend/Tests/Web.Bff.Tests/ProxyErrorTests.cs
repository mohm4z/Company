using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using BB.Observability;
using BB.Observability.Errors;
using BB.Observability.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;
using Web.Bff.Errors;
using Web.Bff.Routes;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/LOGGING-PLAN.md §6: Web.Bff turns proxy failures into 503 problems (Constitution 5.5: no 502 / 504) with a
/// <c>BFF</c> code and an error id, and passes a
/// service's own 5xx through unchanged. The gateway runs on a TestServer with Web.Bff's proxy pipeline
/// (<see cref="GatewayProxyExtensions.MapGatewayProxy"/>); the services behind it are real Kestrel servers.
/// </summary>
public sealed class ProxyErrorTests : IAsyncLifetime
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string TraceParent = $"00-{TraceId}-00f067aa0ba902b7-01";
    private const string ServiceErrorId = "7K3Q-9XMA";

    private readonly CapturingSink _sink = new();
    private WebApplication _service = null!;
    private string _serviceAddress = null!;
    private WebApplication _gateway = null!;
    private string? _traceSeenByService;

    public async Task InitializeAsync()
    {
        _service = await StartServiceAsync();
        _serviceAddress = _service.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _gateway = await StartGatewayAsync(_serviceAddress, ClosedPortAddress());
    }

    public async Task DisposeAsync()
    {
        await _gateway.DisposeAsync();
        await _service.DisposeAsync();
    }

    [Fact]
    public async Task Refused_connection_is_a_503_problem_with_an_error_id_and_one_error_line_with_the_destination()
    {
        var response = await Send("/api/down/customers");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        var problem = JsonDocument.Parse(body).RootElement;
        Assert.Equal(503, problem.GetProperty("status").GetInt32());
        Assert.Equal("Service Unavailable", problem.GetProperty("title").GetString());
        Assert.Equal(BffErrorCodes.Service.Unavailable.Code, Assert.Single(problem.GetProperty("codes").EnumerateArray()).GetString());
        Assert.Equal(BffErrorCodes.Service.Unavailable.Message, problem.GetProperty("detail").GetString());
        Assert.Equal(TraceId, problem.GetProperty("traceId").GetString());
        var errorId = problem.GetProperty("errorId").GetString();
        Assert.True(ErrorId.IsValid(errorId));
        // Nothing about the failure or the address in the answer.
        Assert.DoesNotContain("refused", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("127.0.0.1", body);

        var error = Assert.Single(_sink.Events, e => e.Level >= LogEventLevel.Error);
        Assert.Equal(LogEventLevel.Error, error.Level);
        Assert.Equal(errorId, CapturingSink.Scalar(error, LogFields.ErrorId));
        Assert.Equal(TraceId, CapturingSink.Scalar(error, LogFields.TraceId));
        Assert.Equal("down", CapturingSink.Scalar(error, "Cluster"));
        Assert.StartsWith("http://127.0.0.1:", CapturingSink.Scalar(error, "Destination"));
        Assert.Equal(nameof(ForwarderError.Request), CapturingSink.Scalar(error, "ProxyError"));
        Assert.IsType<HttpRequestException>(error.Exception);

        var line = Assert.Single(_sink.RequestLines);
        Assert.Equal(LogEventLevel.Warning, line.Level);
        Assert.Equal("503", CapturingSink.Scalar(line, LogFields.HttpResponseStatusCode));
        Assert.Equal(errorId, CapturingSink.Scalar(line, LogFields.ErrorId));
    }

    [Fact]
    public async Task Service_too_slow_is_a_503_problem_with_the_timeout_code_and_an_error_id()
    {
        var response = await Send("/api/slow/customers");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Service Unavailable", problem.GetProperty("title").GetString());
        Assert.Equal(BffErrorCodes.Service.TimedOut.Code, Assert.Single(problem.GetProperty("codes").EnumerateArray()).GetString());
        var errorId = problem.GetProperty("errorId").GetString();
        Assert.True(ErrorId.IsValid(errorId));
        var error = Assert.Single(_sink.Events, e => e.Level >= LogEventLevel.Error);
        Assert.Equal(nameof(ForwarderError.RequestTimedOut), CapturingSink.Scalar(error, "ProxyError"));
        Assert.Equal(_serviceAddress, CapturingSink.Scalar(error, "Destination"));
        Assert.Equal(errorId, CapturingSink.Scalar(Assert.Single(_sink.RequestLines), LogFields.ErrorId));
    }

    [Fact]
    public async Task No_destination_is_a_503_problem_with_an_error_id()
    {
        var response = await Send("/api/empty/customers");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Service Unavailable", problem.GetProperty("title").GetString());
        Assert.Equal(BffErrorCodes.Service.Unavailable.Code, Assert.Single(problem.GetProperty("codes").EnumerateArray()).GetString());
        Assert.True(ErrorId.IsValid(problem.GetProperty("errorId").GetString()));
        var error = Assert.Single(_sink.Events, e => e.Level >= LogEventLevel.Error);
        Assert.Equal(nameof(ForwarderError.NoAvailableDestinations), CapturingSink.Scalar(error, "ProxyError"));
        Assert.Equal("none", CapturingSink.Scalar(error, "Destination"));
    }

    [Fact]
    public async Task Service_500_passes_through_unchanged_with_its_own_error_id()
    {
        var response = await Send("/api/sales/fail");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(ServiceProblem, await response.Content.ReadAsStringAsync());
        // The trace went through to the service.
        Assert.Equal(TraceId, _traceSeenByService);

        // No error of the gateway's own: the service logged it. Only the gateway's Warning request line, without an id.
        Assert.DoesNotContain(_sink.Events, e => e.Level >= LogEventLevel.Error);
        var line = Assert.Single(_sink.RequestLines);
        Assert.Equal(LogEventLevel.Warning, line.Level);
        Assert.Equal("500", CapturingSink.Scalar(line, LogFields.HttpResponseStatusCode));
        Assert.Null(CapturingSink.Scalar(line, LogFields.ErrorId));
    }

    [Fact]
    public async Task Service_4xx_and_2xx_pass_through_and_are_not_errors()
    {
        var notFound = await Send("/api/sales/missing");
        var ok = await Send("/api/sales/customers");

        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.False((await notFound.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("errorId", out _));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.DoesNotContain(_sink.Events, e => e.Level >= LogEventLevel.Warning);
    }

    [Fact]
    public async Task Request_cancelled_by_the_browser_is_not_an_error()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _gateway.GetTestClient().GetAsync("/api/sales/wait", cancel.Token));

        for (var i = 0; i < 100 && _sink.RequestLines.Count == 0; i++)
        {
            await Task.Delay(20);
        }

        var line = Assert.Single(_sink.RequestLines);
        Assert.Equal("499", CapturingSink.Scalar(line, LogFields.HttpResponseStatusCode));
        Assert.Null(CapturingSink.Scalar(line, LogFields.ErrorId));
        Assert.DoesNotContain(_sink.Events, e => e.Level >= LogEventLevel.Warning);
    }

    private const string ServiceProblem =
        $$"""{"type":"https://tools.ietf.org/html/rfc9110#section-15.6.1","title":"An unexpected error occurred.","status":500,"errorId":"{{ServiceErrorId}}","traceId":"{{TraceId}}"}""";

    private Task<HttpResponseMessage> Send(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("traceparent", TraceParent);
        return _gateway.GetTestClient().SendAsync(request);
    }

    /// <summary>A service behind the gateway (a plain Kestrel app on a free port).</summary>
    private async Task<WebApplication> StartServiceAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/customers", () => TypedResults.Ok(Array.Empty<object>()));
        app.MapGet("/missing", () => TypedResults.Problem(statusCode: 404, title: "Not found"));
        app.MapGet("/fail", (HttpContext context) =>
        {
            _traceSeenByService = Activity.Current?.TraceId.ToHexString();
            return Results.Text(ServiceProblem, "application/problem+json", statusCode: 500);
        });
        app.MapGet("/wait", async (HttpContext context) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), context.RequestAborted);
            return TypedResults.Ok();
        });
        await app.StartAsync();
        return app;
    }

    private async Task<WebApplication> StartGatewayAsync(string serviceAddress, string closedAddress)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.AddPlatformObservability("web-bff", logger => logger.WriteTo.Sink(_sink));
        builder.Services.AddReverseProxy().LoadFromMemory(
            [
                Route("sales"),
                Route("down"),
                Route("slow"),
                Route("empty"),
            ],
            [
                new ClusterConfig { ClusterId = "sales", Destinations = Destination(serviceAddress) },
                new ClusterConfig { ClusterId = "down", Destinations = Destination(closedAddress) },
                new ClusterConfig
                {
                    ClusterId = "slow",
                    Destinations = Destination(serviceAddress),
                    HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromMilliseconds(300) },
                },
                new ClusterConfig { ClusterId = "empty", Destinations = new Dictionary<string, DestinationConfig>() },
            ]);

        var app = builder.Build();
        app.UsePlatformObservability();
        app.MapGatewayProxy();
        await app.StartAsync();
        return app;
    }

    private static RouteConfig Route(string cluster) => new()
    {
        RouteId = cluster,
        ClusterId = cluster,
        Match = new RouteMatch { Path = $"/api/{cluster}/{{**catch-all}}" },
        // The slow cluster calls the service's /wait.
        Transforms = cluster == "slow"
            ? [new Dictionary<string, string> { ["PathSet"] = "/wait" }]
            : [new Dictionary<string, string> { ["PathRemovePrefix"] = $"/api/{cluster}" }],
    };

    private static Dictionary<string, DestinationConfig> Destination(string address) =>
        new() { ["d1"] = new DestinationConfig { Address = address } };

    /// <summary>An address nobody listens on: connections are refused.</summary>
    private static string ClosedPortAddress()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"http://127.0.0.1:{port}";
    }
}
