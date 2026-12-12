using System.Net;
using BB.Grpc.Server;
using BB.Grpc.Tests.Support;
using BB.Grpc.Tests.V1;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;

namespace BB.Grpc.Tests;

/// <summary>
/// The server side of BB.Grpc on a real Kestrel (docs/plans/INTEGRATION-PLAN.md §5.1, §5.2): service tokens only, the two
/// ports kept apart, errors with an error id, validation, and the startup permission guard.
/// </summary>
public sealed class ServerTests : IAsyncLifetime
{
    private TestGrpcServer _server = null!;

    public async Task InitializeAsync() =>
        _server = await TestGrpcServer.StartAsync("pod-a", IPAddress.Loopback, TestGrpcServer.FreePort());

    public async Task DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task A_service_token_with_the_scope_is_accepted()
    {
        var reply = await Call(TestTokens.Service(clientId: "sales-api")).WhoAsync(new WhoRequest());

        Assert.Equal("pod-a", reply.Server);
        Assert.Equal("sales-api", reply.Caller);
    }

    [Fact]
    public async Task A_user_token_is_refused()
    {
        var error = await Assert.ThrowsAsync<RpcException>(() => Call(TestTokens.User()).WhoAsync(new WhoRequest()).ResponseAsync);

        Assert.Equal(StatusCode.Unauthenticated, error.StatusCode);
    }

    [Fact]
    public async Task A_user_token_for_the_service_audience_is_refused_because_it_is_not_a_service_token()
    {
        var error = await Assert.ThrowsAsync<RpcException>(
            () => Call(TestTokens.User(audience: TestTokens.ServiceAudience)).WhoAsync(new WhoRequest()).ResponseAsync);

        Assert.Equal(StatusCode.PermissionDenied, error.StatusCode);
    }

    [Fact]
    public async Task A_service_token_without_the_scope_is_refused()
    {
        var error = await Assert.ThrowsAsync<RpcException>(
            () => Call(TestTokens.Service(scope: "integration.invoke")).WhoAsync(new WhoRequest()).ResponseAsync);

        Assert.Equal(StatusCode.PermissionDenied, error.StatusCode);
    }

    [Fact]
    public async Task A_service_token_for_another_service_is_refused()
    {
        var error = await Assert.ThrowsAsync<RpcException>(
            () => Call(TestTokens.Service(audience: "integration")).WhoAsync(new WhoRequest()).ResponseAsync);

        Assert.Equal(StatusCode.Unauthenticated, error.StatusCode);
    }

    [Fact]
    public async Task An_expired_service_token_is_refused()
    {
        var expired = TestTokens.Service(lifetime: TimeSpan.FromMinutes(5), now: DateTime.UtcNow.AddMinutes(-6));

        var error = await Assert.ThrowsAsync<RpcException>(() => Call(expired).WhoAsync(new WhoRequest()).ResponseAsync);

        Assert.Equal(StatusCode.Unauthenticated, error.StatusCode);
    }

    [Fact]
    public async Task A_call_without_a_token_is_refused()
    {
        var error = await Assert.ThrowsAsync<RpcException>(() => Call(token: null).WhoAsync(new WhoRequest()).ResponseAsync);

        Assert.Equal(StatusCode.Unauthenticated, error.StatusCode);
    }

    [Fact]
    public async Task An_unexpected_exception_becomes_internal_with_an_error_id_and_no_detail()
    {
        var error = await Assert.ThrowsAsync<RpcException>(() => Call(TestTokens.Service()).FailAsync(new WhoRequest()).ResponseAsync);

        Assert.Equal(StatusCode.Internal, error.StatusCode);
        var errorId = error.Trailers.GetValue(ServerExceptionInterceptor.ErrorIdTrailer);
        Assert.True(BB.Observability.Errors.ErrorId.IsValid(errorId), errorId);
        Assert.Contains(errorId!, error.Status.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("secret detail", error.Status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_invalid_request_is_refused_with_the_field_errors()
    {
        var error = await Assert.ThrowsAsync<RpcException>(
            () => Call(TestTokens.Service()).WhoAsync(new WhoRequest { Note = "invalid" }).ResponseAsync);

        Assert.Equal(StatusCode.InvalidArgument, error.StatusCode);
        var details = error.GetRpcStatus()?.GetDetail<Google.Rpc.BadRequest>();
        Assert.NotNull(details);
        Assert.Equal("note", Assert.Single(details.FieldViolations).Field);
    }

    [Fact]
    public async Task gRPC_services_are_not_served_on_the_REST_port()
    {
        var error = await Assert.ThrowsAsync<RpcException>(
            () => Call(TestTokens.Service(), port: _server.RestPort).WhoAsync(new WhoRequest()).ResponseAsync);

        Assert.NotEqual(StatusCode.OK, error.StatusCode);
        Assert.Equal(0, _server.Served);
    }

    [Fact]
    public async Task REST_endpoints_are_not_served_on_the_gRPC_port()
    {
        using var http = new HttpClient(new SocketsHttpHandler())
        {
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };

        var onRest = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_server.RestPort}/health")
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        });
        var onGrpc = await http.GetAsync($"http://127.0.0.1:{_server.GrpcPort}/health");

        Assert.Equal(HttpStatusCode.OK, onRest.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, onGrpc.StatusCode);
    }

    private Echo.EchoClient Call(string? token, int? port = null)
    {
        var channel = GrpcChannel.ForAddress($"http://127.0.0.1:{port ?? _server.GrpcPort}");
        var headers = new Metadata();
        if (token is not null)
        {
            headers.Add("authorization", "Bearer " + token);
        }

        return new Echo.EchoClient(channel.Intercept(m => { foreach (var h in headers) { m.Add(h); } return m; }));
    }
}
