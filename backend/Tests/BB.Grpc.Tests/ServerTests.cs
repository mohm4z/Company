using System.Net;
using BB.Domain.Errors;
using BB.Grpc.Server;
using BB.Grpc.Tests.Support;
using BB.Grpc.Tests.V1;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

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

    /// <summary>
    /// The test pods accept the test tokens with a fixed configuration, so no JWT scheme may look up the authority
    /// (<c>identity.test</c> does not exist). While one did, every call on every pod waited for a DNS lookup of it, and
    /// one lookup that ran into the resolver's 5 s timeout on a CI runner held every pod of the process at once (the
    /// several <c>DEADLINE_EXCEEDED</c> of <see cref="ClientTests.Idempotent_calls_do_not_fail_when_a_pod_stops_under_load"/>).
    /// </summary>
    [Fact]
    public async Task No_authentication_scheme_of_a_test_pod_looks_up_the_authority()
    {
        var schemes = await _server.App.Services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        var jwtSchemes = schemes.Where(s => s.HandlerType == typeof(JwtBearerHandler)).Select(s => s.Name).ToList();
        var options = _server.App.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();

        Assert.NotEmpty(jwtSchemes);
        Assert.All(jwtSchemes, name => Assert.IsType<StaticConfigurationManager<OpenIdConnectConfiguration>>(options.Get(name).ConfigurationManager));
    }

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

        // The caller reads SYS-PLT-0001 and the same error id (docs/plans/ERROR-HANDLING-PLAN.md E5).
        var received = Assert.Single(error.ToErrors());
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, received.Code);
        Assert.Equal(BB.Domain.ErrorType.Unexpected, received.Type);
        Assert.Equal(errorId, received.ErrorId);
        Assert.DoesNotContain("secret detail", received.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_result_reaches_the_caller_with_its_codes_fields_and_params()
    {
        var error = await Assert.ThrowsAsync<RpcException>(
            () => Call(TestTokens.Service()).WhoAsync(new WhoRequest { Note = "refuse" }).ResponseAsync);

        // The most severe kind decides the status: Conflict (ABORTED) before Unprocessable (FAILED_PRECONDITION).
        Assert.Equal(StatusCode.Aborted, error.StatusCode);
        var errors = error.ToErrors();
        Assert.Equal(2, errors.Count);
        var limit = Assert.Single(errors, e => e.Code == EchoService.LimitExceeded.Code);
        Assert.Equal(BB.Domain.ErrorType.Unprocessable, limit.Type);
        Assert.Equal("amount", limit.Field);
        Assert.Equal("The amount is over the limit of 250.", limit.Message);
        Assert.Equal("250", limit.Params["limit"]);
        Assert.Null(limit.ErrorId);
        var duplicate = Assert.Single(errors, e => e.Code == PlatformErrorCodes.Record.Duplicate.Code);
        Assert.Equal(BB.Domain.ErrorType.Conflict, duplicate.Type);
        Assert.Equal(PlatformErrorCodes.Record.Duplicate.Code, error.ToError().Code);
        Assert.Equal("amount", Assert.Single(error.GetRpcStatus()!.GetDetail<Google.Rpc.BadRequest>()!.FieldViolations).Field);
        Assert.False(error.ToResult().IsSuccess);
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
        var received = Assert.Single(error.ToErrors());
        Assert.Equal(PlatformErrorCodes.Request.Malformed.Code, received.Code);
        Assert.Equal("note", received.Field);
        Assert.Equal("must not be 'invalid'", received.Message);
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
