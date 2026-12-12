using System.Net;
using BB.Grpc.Client;
using BB.Grpc.Tests.V1;
using BB.Security.ServiceTokens;
using Grpc.Net.Client.Balancer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Grpc.Tests.Support;

/// <summary>A caller's container: AddPlatformGrpcClient for the test Echo service, as a service would register it.</summary>
internal static class TestClient
{
    public const string Target = "echo";

    public static ServiceProvider Create(
        string address,
        FakeServiceTokenProvider tokens,
        Func<IReadOnlyList<IPEndPoint>>? pods = null,
        string environment = "Development",
        IDictionary<string, string?>? settings = null,
        ILoggerProvider? logs = null)
    {
        var values = new Dictionary<string, string?>
        {
            [$"Grpc:Clients:{Target}:Address"] = address,
            [$"Grpc:Clients:{Target}:Timeout"] = "00:00:05",
            ["ServiceClient:ClientId"] = "caller-api",
            ["ServiceClient:ClientSecret"] = "test-secret",
            ["ServiceClient:TokenEndpoint"] = TestTokens.Issuer + "connect/token",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        services.AddLogging(logging =>
        {
            if (logs is not null)
            {
                logging.AddProvider(logs);
            }
        });
        services.AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = environment, ApplicationName = "BB.Grpc.Tests" });
        services.AddPlatformGrpcClient<Echo.EchoClient>(Target, TestTokens.ServiceAudience, TestTokens.Scope);
        services.AddSingleton<IServiceTokenProvider>(tokens);
        if (pods is not null)
        {
            // "static:///": the pods of the test, the way DNS returns every pod of a headless Service.
            services.AddSingleton<ResolverFactory>(new StaticResolverFactory(_ => pods().Select(p => new BalancerAddress(p.Address.ToString(), p.Port))));
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }

    /// <summary>Runs the start-up validation of the target's settings, as ValidateOnStart does in a host.</summary>
    public static GrpcClientOptions ValidatedOptions(this IServiceProvider provider) =>
        provider.GetRequiredService<IOptionsMonitor<GrpcClientOptions>>().Get(Target);
}
