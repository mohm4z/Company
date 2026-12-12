using System.Diagnostics;
using System.Net;
using BB.Redis.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Authorization.Client;
using ReadinessRegistration = Platform.Authorization.Client.DependencyInjection;

namespace BB.Redis.Tests;

/// <summary>
/// A pod starts and stays ready while Redis is down (docs/plans/CACHING-REALTIME-PLAN.md D10, §9): <c>abortConnect=false</c>,
/// connections made in the background, and the <c>redis</c> health check outside <c>/health/ready</c>.
/// </summary>
public sealed class RedisDownTests : IAsyncLifetime
{
    // Nothing listens on port 1; a short connect timeout keeps the test fast.
    private const string Unreachable = "127.0.0.1:1,connectTimeout=500";

    private readonly CapturingLoggerProvider _logs = new();
    private WebApplication _app = null!;
    private TimeSpan _startup;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders().AddProvider(_logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Redis:Environment"] = "dev",
            ["Redis:Cache:ConnectionString"] = Unreachable,
            ["Redis:Coordination:ConnectionString"] = Unreachable,
        });
        builder.Services.AddPlatformRedis(builder.Configuration);
        // Stands in for the permission cache: the service's real readiness check.
        builder.Services.AddHealthChecks().AddCheck("permissions", () => HealthCheckResult.Healthy(), tags: [ReadinessRegistration.ReadinessTag]);

        _app = builder.Build();
        _app.MapPlatformReadiness();
        _app.MapHealthChecks("/health/details");

        var clock = Stopwatch.StartNew();
        await _app.StartAsync();
        _startup = clock.Elapsed;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public async Task The_host_starts_without_waiting_for_redis()
    {
        Assert.True(_startup < TimeSpan.FromSeconds(2), $"Startup took {_startup}.");

        await WaitForAsync(() => _logs.Redis.Count(line => line.EventId == 2) == 2);
        var connections = _app.Services.GetRequiredService<IRedisConnections>();
        Assert.False(connections.Cache.IsConnected);
        Assert.False(connections.Coordination.IsConnected);
    }

    [Fact]
    public async Task Each_role_logs_not_reachable_once_however_many_retries_fail()
    {
        await WaitForAsync(() => _logs.Redis.Count(line => line.EventId == 2) == 2);
        // Several reconnect attempts (the heartbeat retries about once a second).
        await Task.Delay(TimeSpan.FromSeconds(3));

        var lines = _logs.Redis;
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line =>
        {
            Assert.Equal(LogLevel.Warning, line.Level);
            Assert.Equal(2, line.EventId);
            Assert.EndsWith("not reachable at 127.0.0.1:1 on startup; retrying in the background", line.Message, StringComparison.Ordinal);
        });
        Assert.Equal(["Cache", "Coordination"], lines.Select(line => line.Message.Split(' ')[1]).Order());
    }

    [Fact]
    public async Task Readiness_stays_healthy_while_the_redis_check_reports_down()
    {
        var client = _app.GetTestClient();

        var ready = await client.GetAsync("/health/ready");
        var details = await client.GetAsync("/health/details");

        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("Healthy", await ready.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, details.StatusCode);
        Assert.Equal("Unhealthy", await details.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_redis_check_reports_both_roles_down()
    {
        var health = _app.Services.GetRequiredService<HealthCheckService>();

        var report = await health.CheckHealthAsync(check => check.Name == "redis");

        var entry = report.Entries["redis"];
        Assert.Equal(HealthStatus.Unhealthy, entry.Status);
        Assert.Equal("Redis Cache and Coordination down.", entry.Description);
        Assert.Equal("not connected", entry.Data["cache"]);
        Assert.Equal("not connected", entry.Data["coordination"]);
    }

    [Fact]
    public void The_redis_check_is_never_tagged_for_readiness()
    {
        var registration = Assert.Single(
            _app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations,
            check => check.Name == "redis");

        Assert.Equal(["redis"], registration.Tags);
        Assert.DoesNotContain(ReadinessRegistration.ReadinessTag, registration.Tags);
    }

    [Fact]
    public void Adding_redis_twice_registers_it_once()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        services.AddPlatformRedis(configuration).AddPlatformRedis(configuration);

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IRedisConnections));
        Assert.Single(services, descriptor => descriptor.ImplementationType == typeof(RedisConnectionStarter));
    }

    [Theory]
    [InlineData("localhost:6379")]
    [InlineData("localhost:6379,abortConnect=true")]
    public void Abort_on_connect_fail_is_always_off(string connectionString)
    {
        var configuration = RedisConnections.Configure(RedisRole.Cache, connectionString);

        Assert.False(configuration.AbortOnConnectFail);
    }

    [Fact]
    public void The_cache_role_fails_fast_while_disconnected_and_coordination_waits_for_the_reconnect()
    {
        Assert.Same(StackExchange.Redis.BacklogPolicy.FailFast, RedisConnections.Configure(RedisRole.Cache, "localhost:6379").BacklogPolicy);
        Assert.Same(StackExchange.Redis.BacklogPolicy.Default, RedisConnections.Configure(RedisRole.Coordination, "localhost:6379").BacklogPolicy);
    }

    [Fact]
    public void The_client_name_names_the_process_and_role_unless_configured()
    {
        Assert.EndsWith("-coordination", RedisConnections.Configure(RedisRole.Coordination, "localhost:6379").ClientName, StringComparison.Ordinal);
        Assert.Equal("custom", RedisConnections.Configure(RedisRole.Cache, "localhost:6379,name=custom").ClientName);
    }

    [Fact]
    public void A_separate_connection_has_the_role_settings_its_own_client_name_and_a_channel_prefix()
    {
        var configuration = RedisConnections.ConfigureSeparate(RedisRole.Coordination, "localhost:6379,abortConnect=true", "signalr", "dev:signalr:");

        Assert.False(configuration.AbortOnConnectFail);
        Assert.Same(StackExchange.Redis.BacklogPolicy.Default, configuration.BacklogPolicy);
        Assert.EndsWith("-signalr", configuration.ClientName, StringComparison.Ordinal);
        Assert.Equal("dev:signalr:", configuration.ChannelPrefix.ToString());
        Assert.Equal("custom", RedisConnections.ConfigureSeparate(RedisRole.Coordination, "localhost:6379,name=custom", "signalr", "dev:signalr:").ClientName);
        Assert.Throws<ArgumentException>(() => RedisConnections.ConfigureSeparate(RedisRole.Coordination, "localhost:6379", "signalr", " "));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the condition.");
            await Task.Delay(50);
        }
    }
}
