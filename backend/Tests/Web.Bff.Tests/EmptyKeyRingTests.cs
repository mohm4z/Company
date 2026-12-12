using System.Diagnostics;
using BB.Redis.DataProtection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using Web.Bff.Tests.Support;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md phase C6: pods that start together on an <b>empty</b> key ring. Without coordination
/// each pod created its own first key; Data Protection reloads the ring for an unknown key only during a short window
/// after start, so afterwards a cookie written by one pod was unreadable on the others (seen with three Web.Bff
/// containers: web-bff-1's cookie refused by web-bff-2 and -3 three minutes after the start). The shared repository
/// now lets one pod create the first key while the others wait for it. Testcontainers Valkey: Docker must run.
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class EmptyKeyRingTests(RedisContainerFixture redis)
{
    private const string Ring = "web-bff";

    [Fact]
    public async Task Pods_starting_together_on_an_empty_ring_create_one_key_and_use_it()
    {
        var environment = "t" + Guid.NewGuid().ToString("N")[..10];
        var pods = Enumerable.Range(0, 4).Select(_ => StartPod(environment)).ToList();
        try
        {
            // All pods protect at the same moment: each loads the (empty) ring and needs a key.
            using var start = new Barrier(pods.Count);
            var payloads = await Task.WhenAll(pods.Select(pod => Task.Run(() =>
            {
                var protector = pod.GetRequiredService<IDataProtectionProvider>().CreateProtector("c6");
                start.SignalAndWait();
                return protector.Protect("hello");
            })));

            Assert.Equal(1, await redis.Admin.GetDatabase().ListLengthAsync($"{environment}:dp:{Ring}"));
            // Same key id in every payload (bytes 4..19 after the magic header).
            Assert.Single(payloads.Select(p => Convert.ToHexString(Base64UrlDecode(p)[4..20])).Distinct());
            foreach (var reader in pods)
            {
                var protector = reader.GetRequiredService<IDataProtectionProvider>().CreateProtector("c6");
                Assert.All(payloads, payload => Assert.Equal("hello", protector.Unprotect(payload)));
            }

            Assert.False(await redis.Admin.GetDatabase().KeyExistsAsync($"{environment}:dp:{Ring}:first-key"));
        }
        finally
        {
            foreach (var pod in pods)
            {
                await pod.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_pod_that_died_while_creating_the_first_key_delays_the_others_only_until_its_claim_expires()
    {
        var environment = "t" + Guid.NewGuid().ToString("N")[..10];
        // A pod claimed the first key and died before storing it.
        await redis.Admin.GetDatabase().StringSetAsync($"{environment}:dp:{Ring}:first-key", "dead-pod", TimeSpan.FromSeconds(2));
        await using var pod = StartPod(environment);

        var watch = Stopwatch.StartNew();
        var payload = pod.GetRequiredService<IDataProtectionProvider>().CreateProtector("c6").Protect("hello");

        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
        Assert.Equal(1, await redis.Admin.GetDatabase().ListLengthAsync($"{environment}:dp:{Ring}"));
        Assert.Equal("hello", pod.GetRequiredService<IDataProtectionProvider>().CreateProtector("c6").Unprotect(payload));
    }

    [Fact]
    public async Task An_existing_ring_is_read_without_any_claim()
    {
        var environment = "t" + Guid.NewGuid().ToString("N")[..10];
        await using (var first = StartPod(environment))
        {
            first.GetRequiredService<IDataProtectionProvider>().CreateProtector("c6").Protect("hello");
        }

        // A claim left by someone else does not matter once the ring has a key.
        await redis.Admin.GetDatabase().StringSetAsync($"{environment}:dp:{Ring}:first-key", "other", TimeSpan.FromSeconds(30));
        await using var second = StartPod(environment);
        var watch = Stopwatch.StartNew();
        second.GetRequiredService<IDataProtectionProvider>().CreateProtector("c6").Protect("hello");

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"took {watch.Elapsed}");
        Assert.Equal(1, await redis.Admin.GetDatabase().ListLengthAsync($"{environment}:dp:{Ring}"));
    }

    private ServiceProvider StartPod(string environment)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Redis:Environment"] = environment,
            ["Redis:Cache:ConnectionString"] = redis.ConnectionString,
            ["Redis:Coordination:ConnectionString"] = redis.ConnectionString,
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        var hostEnvironment = new DevelopmentEnvironment();
        services.AddSingleton<IHostEnvironment>(hostEnvironment);
        services.AddPlatformDataProtection(configuration, hostEnvironment, "Company.Web.Bff", Ring);
        return services.BuildServiceProvider();
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '='));
    }

    private sealed class DevelopmentEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = "Web.Bff.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
