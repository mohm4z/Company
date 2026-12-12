using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BB.Security.ServiceCallers;

public static class ServiceCallerExtensions
{
    /// <summary>
    /// Lets this service accept <b>service tokens</b> (docs/plans/INTEGRATION-PLAN.md §5.1): a second JWT bearer scheme,
    /// <see cref="ServiceCallerDefaults.AuthenticationScheme"/>, with the same Identity authority and the service's own
    /// audience <c>Authentication:ServiceAudience</c> (e.g. <c>sales</c>), plus the handler of
    /// <see cref="RequireServiceCallerAttribute"/>. User tokens keep going through the default scheme
    /// (<c>AddPlatformAuthentication</c>).
    /// </summary>
    public static IServiceCollection AddServiceCallerAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(PlatformAuthenticationOptions.SectionName).Get<PlatformAuthenticationOptions>()
            ?? new PlatformAuthenticationOptions();
        if (string.IsNullOrWhiteSpace(options.ServiceAudience))
        {
            throw new InvalidOperationException(
                $"{PlatformAuthenticationOptions.SectionName}:ServiceAudience is required to accept service tokens (e.g. sales).");
        }

        if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException(
                $"{PlatformAuthenticationOptions.SectionName}:Authority must be the Identity issuer URL, e.g. http://localhost:5061/.");
        }

        services.AddAuthentication()
            .AddJwtBearer(ServiceCallerDefaults.AuthenticationScheme, jwt =>
                PlatformAuthenticationExtensions.ConfigureJwtBearer(jwt, options, options.ServiceAudience));
        services.AddAuthorization();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, ServiceCallerAuthorizationHandler>());
        return services;
    }

    /// <summary>Only a service token with <paramref name="scope"/> may call the endpoint (see <see cref="RequireServiceCallerAttribute"/>).</summary>
    public static TBuilder RequireServiceCaller<TBuilder>(this TBuilder builder, string scope)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(new RequireServiceCallerAttribute(scope));
}
