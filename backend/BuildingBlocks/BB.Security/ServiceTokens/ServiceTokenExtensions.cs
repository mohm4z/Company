using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BB.Security.ServiceTokens;

public static class ServiceTokenExtensions
{
    /// <summary>
    /// <see cref="IServiceTokenProvider"/> for this deployable's machine client ("ServiceClient" section). The token
    /// endpoint defaults to the Identity service of <c>Authentication:Authority</c>. Missing settings stop the start.
    /// </summary>
    public static IServiceCollection AddServiceTokenProvider(this IServiceCollection services)
    {
        services.AddOptions<ServiceClientOptions>()
            .BindConfiguration(ServiceClientOptions.SectionName)
            .PostConfigure<IConfiguration>((options, configuration) =>
            {
                if (string.IsNullOrWhiteSpace(options.TokenEndpoint)
                    && Uri.TryCreate(configuration[$"{PlatformAuthenticationOptions.SectionName}:Authority"], UriKind.Absolute, out var authority))
                {
                    options.TokenEndpoint = new Uri(authority, "connect/token").ToString();
                }
            })
            .Validate(o => !string.IsNullOrWhiteSpace(o.ClientId) && !string.IsNullOrEmpty(o.ClientSecret),
                $"{ServiceClientOptions.SectionName}:ClientId and ClientSecret are required (the deployable's machine client).")
            .Validate(o => Uri.TryCreate(o.TokenEndpoint, UriKind.Absolute, out _),
                $"{ServiceClientOptions.SectionName}:TokenEndpoint (or Authentication:Authority) must be an absolute URL.")
            .Validate(o => o.RenewAt is > 0.1 and < 1, $"{ServiceClientOptions.SectionName}:RenewAt must be between 0.1 and 1.")
            .ValidateOnStart();

        services.AddHttpClient(ServiceTokenProvider.HttpClientName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IServiceTokenProvider, ServiceTokenProvider>();
        return services;
    }
}
