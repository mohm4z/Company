using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BB.Security;

/// <summary>
/// Settings of the <c>ForwardedHeaders</c> configuration section: which proxies may set <c>X-Forwarded-*</c>.
/// </summary>
/// <remarks>
/// <c>UseForwardedHeaders</c> trusts only loopback by default. That is right for development (Vite and Web.Bff on the
/// same machine) and wrong behind a real ingress, where the proxy is another pod: its headers would be ignored, every
/// request would look as if it came from the proxy (one rate-limit bucket for all users) and services behind Web.Bff
/// would see Web.Bff's host instead of the browser's. Production lists the ingress / pod network here
/// (docs/plans/CACHING-REALTIME-PLAN.md, phase C6). Loopback stays trusted.
/// </remarks>
public sealed class TrustedProxyOptions
{
    public const string SectionName = "ForwardedHeaders";

    /// <summary>CIDR networks whose addresses are trusted proxies, e.g. <c>10.244.0.0/16</c> (the pod network).</summary>
    public List<string> KnownNetworks { get; set; } = [];

    /// <summary>Single trusted proxy addresses, e.g. a fixed ingress address.</summary>
    public List<string> KnownProxies { get; set; } = [];

    /// <summary>
    /// How many proxy hops of <c>X-Forwarded-For</c> to apply (default 1: the right-most entry, the one our own ingress
    /// added). Raise it only when a trusted load balancer sits in front of the ingress.
    /// </summary>
    public int? ForwardLimit { get; set; }

    /// <summary>
    /// The host takes connections straight from browsers, with no proxy in front. Only then may a host that needs the
    /// client address (Web.Bff's rate limits) start outside Development with no <see cref="KnownNetworks"/> or
    /// <see cref="KnownProxies"/> (round-2 A-07).
    /// </summary>
    public bool DirectClients { get; set; }

    /// <summary>True when at least one network or proxy is trusted, or <see cref="DirectClients"/> is set.</summary>
    public bool IsConfigured =>
        DirectClients
        || KnownNetworks.Any(e => !string.IsNullOrWhiteSpace(e))
        || KnownProxies.Any(e => !string.IsNullOrWhiteSpace(e));
}

public static class TrustedProxiesExtensions
{
    /// <summary>
    /// Adds the networks and proxies of <see cref="TrustedProxyOptions"/> to <c>ForwardedHeadersOptions</c>. The host
    /// still decides which headers it applies and calls <c>UseForwardedHeaders</c>. Invalid entries stop the start.
    /// </summary>
    public static IServiceCollection AddTrustedProxies(this IServiceCollection services)
    {
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IConfigureOptions<ForwardedHeadersOptions>, TrustedProxiesSetup>());
        return services;
    }

    private sealed class TrustedProxiesSetup(IConfiguration configuration) : IConfigureOptions<ForwardedHeadersOptions>
    {
        public void Configure(ForwardedHeadersOptions options)
        {
            var settings = configuration.GetSection(TrustedProxyOptions.SectionName).Get<TrustedProxyOptions>()
                ?? new TrustedProxyOptions();

            foreach (var entry in settings.KnownNetworks.Where(e => !string.IsNullOrWhiteSpace(e)))
            {
                if (!IPNetwork.TryParse(entry.Trim(), out var network))
                {
                    throw new InvalidOperationException(
                        $"{TrustedProxyOptions.SectionName}:KnownNetworks: '{entry}' is not a CIDR network such as 10.0.0.0/8.");
                }

                options.KnownIPNetworks.Add(network);
            }

            foreach (var entry in settings.KnownProxies.Where(e => !string.IsNullOrWhiteSpace(e)))
            {
                if (!IPAddress.TryParse(entry.Trim(), out var address))
                {
                    throw new InvalidOperationException(
                        $"{TrustedProxyOptions.SectionName}:KnownProxies: '{entry}' is not an IP address.");
                }

                options.KnownProxies.Add(address);
            }

            if (settings.ForwardLimit is { } limit)
            {
                if (limit < 1)
                {
                    throw new InvalidOperationException($"{TrustedProxyOptions.SectionName}:ForwardLimit must be at least 1.");
                }

                options.ForwardLimit = limit;
            }
        }
    }
}
