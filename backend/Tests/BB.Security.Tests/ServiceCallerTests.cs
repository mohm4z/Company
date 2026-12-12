using System.Security.Claims;
using BB.Security.ServiceCallers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Authorization.Client.Enforcement;

namespace BB.Security.Tests;

/// <summary><c>RequireServiceCaller(scope)</c> (docs/plans/INTEGRATION-PLAN.md §5.1): service tokens with the scope only.</summary>
public sealed class ServiceCallerTests
{
    [Theory]
    [InlineData("sales.internal", true)]
    [InlineData("integration.invoke sales.internal", true)]
    [InlineData("integration.invoke", false)]
    [InlineData("sales.internal.extra", false)]
    public async Task A_service_token_needs_the_scope(string scopes, bool allowed)
    {
        var user = Principal(("token_use", "service"), ("scope", scopes));

        Assert.Equal(allowed, await Authorize(user, "sales.internal"));
    }

    [Fact]
    public async Task Scopes_given_as_several_claims_count_too()
    {
        var user = Principal(("token_use", "service"), ("scope", "integration.invoke"), ("scope", "sales.internal"));

        Assert.True(await Authorize(user, "sales.internal"));
    }

    [Fact]
    public async Task A_user_token_is_refused_even_with_the_scope()
    {
        var user = Principal(("sub", Guid.NewGuid().ToString()), ("scope", "sales.internal"));

        Assert.False(await Authorize(user, "sales.internal"));
    }

    [Fact]
    public async Task An_anonymous_caller_is_refused()
    {
        Assert.False(await Authorize(new ClaimsPrincipal(new ClaimsIdentity()), "sales.internal"));
    }

    [Fact]
    public void The_attribute_uses_the_service_token_scheme()
    {
        var attribute = new RequireServiceCallerAttribute("sales.internal");

        Assert.Equal(ServiceCallerDefaults.AuthenticationScheme, attribute.AuthenticationSchemes);
        Assert.Equal("sales.internal", Assert.IsType<ServiceCallerRequirement>(Assert.Single(attribute.GetRequirements())).Scope);
    }

    [Fact]
    public void The_startup_guard_accepts_an_endpoint_for_service_callers()
    {
        var app = WebApplication.CreateBuilder().Build();
        app.MapGet("/health", () => "ok").AllowAnonymous();
        app.MapPost("/internal/ping", () => "ok").RequireServiceCaller("sales.internal");

        app.VerifyEveryEndpointRequiresAPermission();
    }

    [Fact]
    public void Accepting_service_tokens_needs_the_service_audience()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "http://identity.test/",
        }).Build();

        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddServiceCallerAuthentication(configuration));

        Assert.Contains("ServiceAudience", error.Message, StringComparison.Ordinal);
    }

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), authenticationType: "test"));

    private static async Task<bool> Authorize(ClaimsPrincipal user, string scope)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "http://identity.test/",
            ["Authentication:ServiceAudience"] = "sales",
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddServiceCallerAuthentication(configuration);
        await using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();

        var result = await authorization.AuthorizeAsync(user, resource: null, new RequireServiceCallerAttribute(scope).GetRequirements());
        return result.Succeeded;
    }
}
