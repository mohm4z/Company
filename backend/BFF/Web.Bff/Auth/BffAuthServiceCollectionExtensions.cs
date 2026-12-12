using BB.Redis.DataProtection;
using BB.Security;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Web.Bff.Auth;

public static class BffAuthServiceCollectionExtensions
{
    /// <summary>
    /// Token validation for <c>/api/*</c> and <c>/bff/auth/me</c> (<c>BB.Security</c>, fail closed) plus the OIDC client
    /// side of <c>/bff/auth/*</c>. The cookie keys and the refresh coordination live in the Coordination Redis
    /// (docs/plans/CACHING-REALTIME-PLAN.md §8), so any pod reads any pod's cookies and a refresh token reaches Identity once.
    /// </summary>
    public static IServiceCollection AddBffAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddPlatformAuthentication(configuration);

        var section = configuration.GetSection(BffAuthOptions.SectionName);
        var options = section.Get<BffAuthOptions>() ?? new BffAuthOptions();
        if (string.IsNullOrWhiteSpace(options.ClientSecret) || options.RedirectUris.Count == 0)
        {
            throw new InvalidOperationException($"{BffAuthOptions.SectionName}:ClientSecret and {BffAuthOptions.SectionName}:RedirectUris are required.");
        }

        if (options.RefreshLockTimeout <= options.IdentityRequestTimeout + TimeSpan.FromSeconds(2))
        {
            throw new InvalidOperationException(
                $"{BffAuthOptions.SectionName}:RefreshLockTimeout must be longer than IdentityRequestTimeout (by more than 2 s): a live owner must never look dead.");
        }

        services.Configure<BffAuthOptions>(section);

        // Keys that encrypt the auth cookies and the shared refresh results: one ring for every pod, {env}:dp:web-bff.
        // Application name, purposes and cookie names are unchanged (only the key storage moved).
        services.AddPlatformDataProtection(configuration, environment, "Company.Web.Bff", "web-bff");

        var authority = configuration[$"{PlatformAuthenticationOptions.SectionName}:{nameof(PlatformAuthenticationOptions.Authority)}"]!;
        services.AddHttpClient<IdentityTokenClient>(client =>
        {
            client.BaseAddress = new Uri(authority.EndsWith('/') ? authority : authority + "/");
            client.Timeout = options.IdentityRequestTimeout;
        });

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<AuthCookies>();
        services.AddSingleton<RefreshCoordinator>();
        return services;
    }
}
