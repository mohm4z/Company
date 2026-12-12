using System.Net;
using Notification.IntegrationTests.Support;

namespace Notification.IntegrationTests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §6 "Readiness", decision D10: <c>/health/ready</c> = permission cache warm + topic
/// manifests caught up. Redis is not part of it: the host here has no Redis at all.
/// </summary>
public sealed class ReadinessTests : IAsyncLifetime
{
    private NotificationHost _host = null!;

    public async Task InitializeAsync() =>
        _host = await NotificationHost.StartAsync("127.0.0.1:1,connectTimeout=200", ready: false);

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Ready_once_both_kafka_topics_were_read_and_regardless_of_redis()
    {
        using var http = new HttpClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync(_host.Address + "/health/ready")).StatusCode);

        _host.Permissions.MarkReady();
        _host.Permissions.MarkCaughtUp(DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync(_host.Address + "/health/ready")).StatusCode);

        _host.Catalog.MarkReady();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(_host.Address + "/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(_host.Address + "/health")).StatusCode);
    }
}
