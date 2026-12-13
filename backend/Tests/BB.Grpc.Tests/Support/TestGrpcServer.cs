using System.Net;
using System.Net.Sockets;
using BB.Grpc.Server;
using BB.Grpc.Tests.V1;
using BB.Security;
using BB.Security.ServiceCallers;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Authorization.Client.Enforcement;

namespace BB.Grpc.Tests.Support;

/// <summary>
/// A real Kestrel host set up like a service (AddPlatformGrpcServer + MapPlatformGrpcService), on its own loopback
/// address (127.0.0.N) so several "pods" share one gRPC port, as pods of a Kubernetes Service do.
/// </summary>
internal sealed class TestGrpcServer : IAsyncDisposable
{
    private TestGrpcServer(WebApplication app, string name, IPAddress address, int restPort, int grpcPort)
    {
        App = app;
        Name = name;
        Address = address;
        RestPort = restPort;
        GrpcPort = grpcPort;
    }

    public WebApplication App { get; }

    public string Name { get; }

    public IPAddress Address { get; }

    public int RestPort { get; }

    public int GrpcPort { get; }

    public int Served => App.Services.GetRequiredService<EchoService.Counter>().Value;

    /// <summary>Slow calls that reached the service (started, finished or not).</summary>
    public int SlowStarted => App.Services.GetRequiredService<EchoService.Counter>().SlowStarted;

    public static async Task<TestGrpcServer> StartAsync(string name, IPAddress address, int grpcPort, string environment = "Development")
    {
        var restPort = FreePort(address);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Grpc:Port"] = grpcPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Authentication:Authority"] = TestTokens.Issuer,
            ["Authentication:ServiceAudience"] = TestTokens.ServiceAudience,
            ["Authentication:RequireHttpsMetadata"] = "false",
        });
        builder.AddPlatformGrpcServer();
        // Each "pod" on its own loopback address; the gRPC port is the same for all, as in a cluster.
        builder.WebHost.UseUrls($"http://{address}:{restPort}", $"http://{address}:{grpcPort}");
        builder.Services.AddPlatformAuthentication(builder.Configuration);
        builder.Services.AcceptTestTokens();
        builder.Services.AddSingleton(new EchoService.Identity(name));
        builder.Services.AddSingleton<EchoService.Counter>();
        builder.Services.AddSingleton<IGrpcRequestValidator<WhoRequest>, WhoRequestValidator>();

        var app = builder.Build();
        app.UsePlatformAuthentication();
        app.MapGet("/health", () => "ok").AllowAnonymous();
        app.MapPlatformGrpcService<EchoService>().RequireServiceCaller(TestTokens.Scope);
        app.VerifyEveryEndpointRequiresAPermission();
        await app.StartAsync();
        return new TestGrpcServer(app, name, address, restPort, grpcPort);
    }

    public static int FreePort(IPAddress? address = null)
    {
        using var listener = new TcpListener(address ?? IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public Task StopAsync() => App.StopAsync();

    /// <summary>
    /// Whether a new TCP connection to the gRPC port is accepted now. Windows answers a closed loopback port only after
    /// about 2 s, so no answer within 300 ms counts as refused.
    /// </summary>
    public async Task<bool> AcceptsConnectionsAsync()
    {
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        try
        {
            await socket.ConnectAsync(new IPEndPoint(Address, GrpcPort), timeout.Token);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await App.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        }
        catch (Exception)
        {
            // Already stopped.
        }

        await App.DisposeAsync();
    }
}

internal sealed class WhoRequestValidator : IGrpcRequestValidator<WhoRequest>
{
    public IEnumerable<GrpcFieldError> Validate(WhoRequest request)
    {
        if (request.Note == "invalid")
        {
            yield return new GrpcFieldError("note", "must not be 'invalid'");
        }
    }
}

internal sealed class EchoService(EchoService.Identity identity, EchoService.Counter counter) : Echo.EchoBase
{
    /// <summary>A catalog-style code of the tests, with a field and a placeholder (BB.Domain checks both).</summary>
    internal static readonly BB.Domain.ErrorCode LimitExceeded = new(
        BB.Domain.Errors.PlatformErrorCodes.Dependency.Rejected.Code, "Test.LimitExceeded", BB.Domain.ErrorType.Unprocessable, "amount", "The amount is over the limit of {limit}.", ["limit"]);

    public override async Task<WhoResponse> Who(WhoRequest request, ServerCallContext context)
    {
        counter.Increment();
        if (request.Note == "refuse")
        {
            // A handler's failed Result, as SalesInternalGrpcService returns it (docs/plans/ERROR-HANDLING-PLAN.md E5).
            throw BB.Domain.Result.Failure(LimitExceeded.ToError(("limit", 250)), BB.Domain.Errors.PlatformErrorCodes.Record.Duplicate.ToError()).ToRpcException();
        }

        if (request.DelayMs > 0)
        {
            await Task.Delay(request.DelayMs, context.CancellationToken);
        }

        return Answer(context);
    }

    public override Task<WhoResponse> Write(WhoRequest request, ServerCallContext context)
    {
        counter.Increment();
        return Task.FromResult(Answer(context));
    }

    public override Task<WhoResponse> Fail(WhoRequest request, ServerCallContext context) =>
        throw new InvalidOperationException("secret detail that must not reach the caller");

    public override async Task<WhoResponse> Slow(WhoRequest request, ServerCallContext context)
    {
        counter.StartSlow();
        await Task.Delay(request.DelayMs, context.CancellationToken);
        return Answer(context);
    }

    private WhoResponse Answer(ServerCallContext context) => new()
    {
        Server = identity.Name,
        Caller = context.GetHttpContext().User.FindFirst(ServiceCallerDefaults.ClientIdClaim)?.Value ?? string.Empty,
    };

    internal sealed record Identity(string Name);

    internal sealed class Counter
    {
        private int _value;
        private int _slowStarted;

        public int Value => Volatile.Read(ref _value);

        public int SlowStarted => Volatile.Read(ref _slowStarted);

        public void Increment() => Interlocked.Increment(ref _value);

        public void StartSlow() => Interlocked.Increment(ref _slowStarted);
    }
}
