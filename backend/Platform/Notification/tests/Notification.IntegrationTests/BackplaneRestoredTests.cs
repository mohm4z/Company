using System.Net;
using System.Net.Sockets;
using Notification.Contracts.Hub;
using Notification.IntegrationTests.Support;
using Testcontainers.Redis;

namespace Notification.IntegrationTests;

/// <summary>
/// Redis stops and comes back while clients stay connected to their pod (docs/plans/CACHING-REALTIME-PLAN.md §6, §9): the pod
/// sends <c>resync</c> to its connections once its backplane connection is restored, and changes flow again. Needs Docker.
/// </summary>
public sealed class BackplaneRestoredTests : IAsyncLifetime
{
    // A fixed host port: a stopped and restarted container keeps it, so the pod reconnects to the same address.
    private readonly RedisContainer _container = new RedisBuilder(RedisContainerFixture.Image).WithPortBinding(FreePort(), 6379).Build();
    private NotificationHost _host = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _host = await NotificationHost.StartAsync(_container.GetConnectionString());
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task Connected_clients_get_resync_when_the_backplane_is_back_and_changes_flow_again()
    {
        await using var client = await HubClient.ConnectAsync(_host.HubUrl, TestTokens.For(_host.User(NotificationHost.View)));
        Assert.Equal(SubscribeStatus.Ok, await client.SubscribeAsync(NotificationHost.WarehousesTopic));

        await _container.StopAsync();
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(0, client.Resyncs);
        await _container.StartAsync();

        Assert.True(await Eventually.TrueAsync(() => client.Resyncs == 1, TimeSpan.FromSeconds(30)), "No resync within 30 s of Redis returning.");
        Assert.False(client.Closed);

        await _host.Dispatcher.DispatchAsync(NotificationHost.Change("after"), CancellationToken.None);
        Assert.True(await Eventually.TrueAsync(() => client.Changed.Count == 1, TimeSpan.FromSeconds(5)), "The group subscription did not survive the outage.");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
