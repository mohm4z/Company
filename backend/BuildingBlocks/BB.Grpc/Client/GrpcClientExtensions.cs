using BB.Security.ServiceTokens;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client.Balancer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BB.Grpc.Client;

public static class GrpcClientExtensions
{
    /// <summary>
    /// The one way to call another service's gRPC API (docs/plans/INTEGRATION-PLAN.md §5.2; an architecture test forbids
    /// any other). Registers <typeparamref name="TClient"/> (a generated client) for <paramref name="target"/>, set up
    /// from <c>Grpc:Clients:&lt;target&gt;</c>:
    /// <list type="bullet">
    /// <item><c>dns:///</c> address of the target's headless Service, DNS refreshed every 15 s, round-robin per call
    /// over every pod (D23); any other address stops the start outside Development;</item>
    /// <item>a service token for <paramref name="audience"/> with <paramref name="scope"/> on every call
    /// (<see cref="IServiceTokenProvider"/>, section <c>ServiceClient</c>);</item>
    /// <item>several HTTP/2 connections per pod and keep-alive pings;</item>
    /// <item>a deadline on every call (default <c>Timeout</c>), the incoming deadline and cancellation inside a gRPC call;</item>
    /// <item>retry of <c>UNAVAILABLE</c> for methods marked idempotent in the proto only, on another pod (a pod that
    /// refused a new connection is skipped until it has connected again, and a call waits at most the connect timeout
    /// for a connection);</item>
    /// <item>a circuit breaker per target and client metrics;</item>
    /// <item>failures: a failed call without an error of ours is logged once with an error id, which
    /// <c>exception.ToErrors()</c> then carries (<see cref="GrpcErrors"/>, docs/plans/ERROR-HANDLING-PLAN.md §7).</item>
    /// </list>
    /// </summary>
    public static IServiceCollection AddPlatformGrpcClient<TClient>(
        this IServiceCollection services, string target, string audience, string scope)
        where TClient : ClientBase<TClient>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        var registry = Registry(services);
        if (!registry.Targets.TryGetValue(target, out var registration))
        {
            registration = new GrpcClientRegistration(target, audience, scope);
            registry.Targets.Add(target, registration);

            services.AddOptions<GrpcClientOptions>(target)
                .BindConfiguration($"{GrpcClientOptions.SectionName}:{target}")
                .ValidateOnStart();
            services.AddKeyedSingleton(target, (provider, _) =>
                CircuitBreakerInterceptor.CreatePipeline(
                    provider.GetRequiredService<IOptionsMonitor<GrpcClientOptions>>().Get(target).CircuitBreaker,
                    provider.GetRequiredService<TimeProvider>()));
        }
        else if (registration.Audience != audience || registration.Scope != scope)
        {
            throw new InvalidOperationException(
                $"gRPC target '{target}' is already registered with audience '{registration.Audience}' and scope '{registration.Scope}'.");
        }

        registration.AddIdempotentMethodsOf(typeof(TClient));

        services.AddTransient(provider => (TClient)Activator.CreateInstance(typeof(TClient), CreateInvoker(provider, target))!);
        return services;
    }

    private static CallInvoker CreateInvoker(IServiceProvider provider, string target)
    {
        var settings = provider.GetRequiredService<IOptionsMonitor<GrpcClientOptions>>().Get(target);
        var channel = provider.GetRequiredService<PlatformGrpcChannels>().Get(target);
        var interceptors = new List<Interceptor>
        {
            // Outermost first: metrics see the final status, after retries and the breaker.
            new ClientMetricsInterceptor(target),
            // Outside the breaker and the deadline: it sees the circuit-open and deadline answers too.
            new ClientErrorInterceptor(
                target,
                (provider.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger("BB.Grpc.Client")),
            new DeadlineInterceptor(settings.Timeout, provider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>(), provider.GetRequiredService<TimeProvider>()),
        };
        if (settings.CircuitBreaker.Enabled)
        {
            interceptors.Add(new CircuitBreakerInterceptor(target, provider.GetRequiredKeyedService<Polly.ResiliencePipeline>(target)));
        }

        return channel.CreateCallInvoker().Intercept([.. interceptors]);
    }

    private static GrpcClientRegistry Registry(IServiceCollection services)
    {
        if (services.FirstOrDefault(d => d.ServiceType == typeof(GrpcClientRegistry))?.ImplementationInstance is GrpcClientRegistry existing)
        {
            return existing;
        }

        var registry = new GrpcClientRegistry();
        services.AddSingleton(registry);
        services.AddServiceTokenProvider();
        services.AddHttpContextAccessor();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<PlatformGrpcChannels>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<GrpcClientOptions>, GrpcClientOptionsValidator>());
        // Round-robin that skips a pod which refused a new connection (the channels find it through their service provider).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<LoadBalancerFactory, SkipRefusingRoundRobinBalancerFactory>());
        // Every channel resolves dns:/// names again every DnsRefreshInterval (the smallest configured; 15 s by default)
        // and at once when a sub-connection fails.
        services.AddSingleton<ResolverFactory>(provider =>
        {
            var monitor = provider.GetRequiredService<IOptionsMonitor<GrpcClientOptions>>();
            var refresh = registry.Targets.Keys.Select(t => monitor.Get(t).DnsRefreshInterval).DefaultIfEmpty(TimeSpan.FromSeconds(15)).Min();
            return new DnsResolverFactory(refresh);
        });
        return registry;
    }
}
