using BB.Security;
using Microsoft.AspNetCore.HttpOverrides;

namespace Web.Bff.Ingress;

/// <summary>
/// Web.Bff behind the ingress (docs/plans/CACHING-REALTIME-PLAN.md phase C6): the TCP connection comes from the ingress pod,
/// the browser's address, scheme and host arrive in <c>X-Forwarded-For</c> / <c>-Proto</c> / <c>-Host</c>.
/// </summary>
/// <remarks>
/// Applied only when the connection comes from a trusted proxy: loopback (development: Vite) or the networks / addresses
/// of the <c>ForwardedHeaders</c> section (<see cref="TrustedProxyOptions"/>; production: the pod network, multipod
/// compose: the container networks). From anywhere else the headers are ignored, so a client cannot choose its own
/// address. Only the right-most <c>X-Forwarded-For</c> entry is used (the one the ingress added), unless
/// <c>ForwardLimit</c> says otherwise. Effects:
/// <list type="bullet">
/// <item>The per-IP rate limits (<c>sign-in</c>, <c>sign-in-flow</c>, <c>refresh</c>) count each browser, not the
/// ingress: without this every user behind nginx would share one bucket.</item>
/// <item>The YARP routes (<c>"X-Forwarded": "Set"</c>) pass the browser's address, scheme and host on to the services,
/// so Identity builds its sign-in redirects for the browser's origin.</item>
/// <item>Request logs show the browser's address.</item>
/// </list>
/// </remarks>
public static class IngressForwardedHeaders
{
    public static IServiceCollection AddIngressForwardedHeaders(this IServiceCollection services)
    {
        services.Configure<ForwardedHeadersOptions>(options =>
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
                | ForwardedHeaders.XForwardedHost);
        return services.AddTrustedProxies();
    }

    /// <summary>Right after observability, before authentication and the rate limiter, which read the client address.</summary>
    public static IApplicationBuilder UseIngressForwardedHeaders(this IApplicationBuilder app) => app.UseForwardedHeaders();
}
