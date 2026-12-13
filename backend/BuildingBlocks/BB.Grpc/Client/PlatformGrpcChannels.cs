using System.Collections.Concurrent;
using BB.Security.ServiceTokens;
using Grpc.Core;
using Grpc.Net.Client;
using Grpc.Net.Client.Balancer;
using Grpc.Net.Client.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Grpc.Client;

/// <summary>
/// One long-lived <see cref="GrpcChannel"/> per target, the only place channels are made (docs/plans/INTEGRATION-PLAN.md
/// §5.2, §5.3). The channel resolves every pod behind the <c>dns:///</c> name, keeps a sub-connection per pod and sends
/// calls round-robin across the ready ones; a channel lives as long as the process, so its sub-connections and DNS
/// refresh keep working (a channel per call would lose both).
/// </summary>
internal sealed class PlatformGrpcChannels(
    GrpcClientRegistry registry,
    IOptionsMonitor<GrpcClientOptions> options,
    IServiceTokenProvider tokens,
    IServiceProvider services,
    ILoggerFactory loggerFactory,
    TimeProvider time) : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<GrpcChannel>> _channels = new(StringComparer.Ordinal);

    public GrpcChannel Get(string target) =>
        _channels.GetOrAdd(target, name => new Lazy<GrpcChannel>(() => Create(name))).Value;

    public void Dispose()
    {
        foreach (var channel in _channels.Values.Where(c => c.IsValueCreated))
        {
            channel.Value.Dispose();
        }
    }

    private GrpcChannel Create(string target)
    {
        var registration = registry.Targets[target];
        var settings = options.Get(target);

        // A bearer service token on every call (D10). The cluster is cleartext h2c, as all in-cluster HTTP today (§19 mTLS).
        var credentials = CallCredentials.FromInterceptor(async (context, metadata) =>
        {
            var token = await tokens.GetTokenAsync(registration.Audience, registration.Scope, context.CancellationToken);
            metadata.Add("authorization", "Bearer " + token);
        });

        return GrpcChannel.ForAddress(settings.Address, new GrpcChannelOptions
        {
            HttpHandler = new ConnectTimeoutHandler(CreateHandler(settings), settings.EffectiveConnectTimeout, time),
            Credentials = ChannelCredentials.Create(ChannelCredentials.Insecure, credentials),
            UnsafeUseInsecureChannelCallCredentials = true,
            ServiceConfig = CreateServiceConfig(registration, settings),
            // The DnsResolverFactory with the 15 s refresh and the balancer (AddPlatformGrpcClient) come from here.
            ServiceProvider = services,
            LoggerFactory = loggerFactory,
            MaxReceiveMessageSize = 4 * 1024 * 1024,
            MaxSendMessageSize = 4 * 1024 * 1024,
            DisposeHttpClient = true,
        });
    }

    /// <summary>
    /// Several HTTP/2 connections to one pod when more than 100 calls run at once (instead of queueing), keep-alive
    /// pings so a dead connection is found without waiting for a call to time out, and a short connect timeout
    /// (<see cref="GrpcClientOptions.EffectiveConnectTimeout"/>) so a pod that went away fails a call fast with <c>UNAVAILABLE</c>,
    /// which is retried on another pod, instead of holding it until its deadline. <see cref="ConnectTimeoutHandler"/>
    /// around it bounds a call's whole wait for a connection by the same time.
    /// </summary>
    internal static SocketsHttpHandler CreateHandler(GrpcClientOptions settings) => new()
    {
        EnableMultipleHttp2Connections = true,
        KeepAlivePingDelay = TimeSpan.FromSeconds(60),
        KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
        KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always,
        PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
        ConnectTimeout = settings.EffectiveConnectTimeout,
    };

    /// <summary>
    /// Round-robin over every resolved pod (D23) that skips a pod which just refused a new connection
    /// (<see cref="SkipRefusingRoundRobinBalancer"/>), and for idempotent methods only, a retry of <c>UNAVAILABLE</c>
    /// (the pod was going away or unreachable), which therefore goes to another pod.
    /// </summary>
    internal static ServiceConfig CreateServiceConfig(GrpcClientRegistration registration, GrpcClientOptions settings)
    {
        var config = new ServiceConfig { LoadBalancingConfigs = { SkipRefusingRoundRobinBalancer.Config() } };
        if (settings.MaxAttempts > 1 && registration.IdempotentMethods.Count > 0)
        {
            var retry = new MethodConfig
            {
                RetryPolicy = new RetryPolicy
                {
                    MaxAttempts = settings.MaxAttempts,
                    InitialBackoff = TimeSpan.FromMilliseconds(100),
                    MaxBackoff = TimeSpan.FromMilliseconds(500),
                    BackoffMultiplier = 2,
                    RetryableStatusCodes = { StatusCode.Unavailable },
                },
            };
            foreach (var (service, method) in registration.IdempotentMethods)
            {
                retry.Names.Add(new MethodName { Service = service, Method = method });
            }

            config.MethodConfigs.Add(retry);
        }

        return config;
    }
}
