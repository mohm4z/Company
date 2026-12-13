using System.Security.Claims;
using System.Text;
using BB.Security.ServiceCallers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace BB.Grpc.Tests.Support;

/// <summary>Signed test access tokens and the JWT bearer settings that accept them without a real Identity service.</summary>
internal static class TestTokens
{
    public const string Issuer = "http://identity.test/";
    public const string ServiceAudience = "test";
    public const string Scope = "test.internal";

    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("bb-grpc-tests-signing-key-0123456789-abcdef"));

    public static string Service(string clientId = "caller-api", string scope = Scope, string audience = ServiceAudience, TimeSpan? lifetime = null, DateTime? now = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = clientId,
            [ServiceCallerDefaults.ClientIdClaim] = clientId,
            [ServiceCallerDefaults.TokenUseClaim] = ServiceCallerDefaults.ServiceTokenUse,
            ["scope"] = scope,
        };
        return Create(claims, audience, lifetime ?? TimeSpan.FromMinutes(5), now);
    }

    /// <summary>A user's access token (no <c>token_use</c>), by default for the users' audience.</summary>
    public static string User(string audience = "company-api", string scope = Scope) =>
        Create(new Dictionary<string, object> { ["sub"] = Guid.NewGuid().ToString(), ["name"] = "Test User", ["scope"] = scope }, audience, TimeSpan.FromMinutes(5), null);

    public static void AcceptTestTokens(this IServiceCollection services) =>
        services.PostConfigureAll<JwtBearerOptions>(jwt =>
        {
            // A fixed configuration: no discovery request to the (fake) authority. Setting Configuration alone is not
            // enough: JwtBearer's own post-configure has already made a ConfigurationManager from the Authority by now,
            // and it tried a discovery of identity.test on every call (ServerTests checks it).
            var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
            configuration.SigningKeys.Add(Key);
            jwt.Configuration = configuration;
            jwt.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            jwt.TokenValidationParameters.IssuerSigningKey = Key;
            jwt.TokenValidationParameters.ValidIssuer = Issuer;
            jwt.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
        });

    private static string Create(Dictionary<string, object> claims, string audience, TimeSpan lifetime, DateTime? now)
    {
        var issued = now ?? DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = issued,
            NotBefore = issued,
            Expires = issued + lifetime,
            TokenType = "at+jwt",
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
        });
    }
}

/// <summary>Returns whatever token the test sets; counts requests.</summary>
internal sealed class FakeServiceTokenProvider : BB.Security.ServiceTokens.IServiceTokenProvider
{
    public Func<string> Token { get; set; } = () => TestTokens.Service();

    public int Requests;

    public ValueTask<string> GetTokenAsync(string audience, string scope, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Requests);
        return ValueTask.FromResult(Token());
    }
}
