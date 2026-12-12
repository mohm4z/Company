using System.Security.Claims;
using System.Text.Encodings.Web;
using BB.Security;
using BB.Security.ServiceCallers;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Authorization.Client.Enforcement;

namespace Integration.IntegrationTests.Live;

/// <summary>A <see cref="FactAttribute"/> that runs only when <c>COMPANY_INTEGRATION_LIVE_TESTS=1</c> (Oracle INTEGRATION, Redis and Kafka of the local stack up).</summary>
public sealed class IntegrationLiveFactAttribute : FactAttribute
{
    public const string Variable = "COMPANY_INTEGRATION_LIVE_TESTS";

    public IntegrationLiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
        {
            Skip = $"Set {Variable}=1 with the local stack up (Oracle user INTEGRATION, Redis, Kafka) to run the live Integration API tests.";
        }
    }
}

/// <summary>
/// One Integration.Api instance as in Development (real Oracle INTEGRATION schema, Redis, Kafka; migrates and seeds on
/// start), with two test seams only: the access token is replaced by a fixed test user, and the permission cache by
/// "has every permission" (no token can be fetched in tests). The mockpartner connector's HTTP calls go to the real
/// MockPartner app given as <paramref name="partner"/> (in memory). Two instances share Oracle and Redis but nothing else,
/// like two pods.
/// </summary>
public sealed class IntegrationApiFactory(Func<HttpMessageHandler> partner) : WebApplicationFactory<Program>
{
    public static readonly Guid UserId = Guid.Parse("7f1d3c52-0d8e-4b8e-9a51-2f8c0e6a9b11");

    /// <summary>The gRPC port the host filter expects; nothing listens on it, calls go through <see cref="WebApplicationFactory{T}.Server"/>.</summary>
    public const int GrpcPort = 5194;

    /// <summary>
    /// This test run's tag: the API instances publish async results (a cancel) to <c>it.integration.results.&lt;service&gt;.&lt;tag&gt;</c>,
    /// never to a real results topic. The async live tests create that topic; the stack deletes it at the end.
    /// </summary>
    public static readonly string RunTag = Guid.NewGuid().ToString("N")[..10];

    public static string ResultsTopicFormat => $"it.integration.results.{{0}}.{RunTag}";

    /// <summary>
    /// The test service token: <c>Bearer test-service:&lt;client_id&gt;:&lt;scope&gt;</c> stands for a validated service
    /// token of that machine client with that scope (the real JwtBearer validation is BB.Grpc.Tests' business).
    /// </summary>
    public static string ServiceToken(string clientId, string scope = "integration.invoke") => $"test-service:{clientId}:{scope}";

    /// <summary>A gRPC channel to this instance's capability services, with the service token of <paramref name="clientId"/> (none: no token).</summary>
    public GrpcChannel Channel(string? clientId, string scope = "integration.invoke")
    {
        var credentials = CallCredentials.FromInterceptor((_, metadata) =>
        {
            if (clientId is not null)
            {
                metadata.Add("Authorization", "Bearer " + ServiceToken(clientId, scope));
            }

            return Task.CompletedTask;
        });
        return GrpcChannel.ForAddress($"http://localhost:{GrpcPort}", new GrpcChannelOptions
        {
            HttpHandler = Server.CreateHandler(),
            Credentials = ChannelCredentials.Create(ChannelCredentials.Insecure, credentials),
            UnsafeUseInsecureChannelCallCredentials = true,
        });
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        // The gRPC host filter's port: test calls go to http://localhost:5194 through the in-memory server (GrpcPort).
        builder.UseSetting("Grpc:Port", GrpcPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Integration:Async:ResultsTopicFormat", ResultsTopicFormat);
        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                foreach (var scheme in options.Schemes)
                {
                    if (scheme.Name == JwtBearerDefaults.AuthenticationScheme)
                    {
                        scheme.HandlerType = typeof(TestUserHandler);
                    }
                    else if (scheme.Name == ServiceCallerDefaults.AuthenticationScheme)
                    {
                        scheme.HandlerType = typeof(TestServiceHandler);
                    }
                }
            });
            services.RemoveAll<IPermissionChecker>();
            services.AddSingleton<IPermissionChecker, EveryPermission>();
            services.AddHttpClient("connector:mockpartner").ConfigurePrimaryHttpMessageHandler(partner);
        });
    }

    private sealed class TestUserHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [new Claim(TokenClaimTypes.Subject, UserId.ToString()), new Claim(TokenClaimTypes.Name, "Integration test")],
                Scheme.Name, TokenClaimTypes.Name, "role");
            // A test may narrow the user's permissions (e.g. a View-only user): X-Test-Permissions: a,b,c.
            if (Request.Headers.TryGetValue(PermissionsHeader, out var granted))
            {
                identity.AddClaims(granted.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(p => new Claim(PermissionClaim, p)));
                identity.AddClaim(new Claim(PermissionClaim, "-"));
            }

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    internal sealed class TestServiceHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            const string Prefix = "Bearer test-service:";
            if (!header.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var parts = header[Prefix.Length..].Split(':', 2);
            var identity = new ClaimsIdentity(
                [
                    new Claim(ServiceCallerDefaults.TokenUseClaim, ServiceCallerDefaults.ServiceTokenUse),
                    new Claim(ServiceCallerDefaults.ClientIdClaim, parts[0]),
                    new Claim("scope", parts.Length > 1 ? parts[1] : string.Empty),
                ],
                Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    /// <summary>The header that narrows the test user's permissions (comma separated); without it the user has all of them.</summary>
    public const string PermissionsHeader = "X-Test-Permissions";

    private const string PermissionClaim = "test-permission";

    /// <summary>Every Integration permission, unless the request named the user's permissions in <see cref="PermissionsHeader"/>.</summary>
    private sealed class EveryPermission : IPermissionChecker
    {
        private static readonly string[] All =
            ["Integration.Connections.View", "Integration.Connections.Manage", "Integration.Secrets.Manage", "Integration.Payloads.View", "Integration.Messages.Replay"];

        public bool IsReady => true;

        public bool HasAny(ClaimsPrincipal user, IEnumerable<string> permissions) =>
            user.Identity?.IsAuthenticated == true && permissions.Any(GetPermissions(user).Contains);

        public IReadOnlySet<string> GetPermissions(ClaimsPrincipal user)
        {
            var named = user.FindAll(PermissionClaim).Select(c => c.Value).ToList();
            return new HashSet<string>(named.Count == 0 ? All : named, StringComparer.Ordinal);
        }
    }
}
