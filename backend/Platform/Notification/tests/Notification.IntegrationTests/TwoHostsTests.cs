using Notification.Contracts.Hub;
using Notification.IntegrationTests.Support;

namespace Notification.IntegrationTests;

/// <summary>
/// Two Notification pods on one Redis (docs/plans/CACHING-REALTIME-PLAN.md §6 "SignalR backplane", §9): the one consumer group
/// hands a message to <b>one</b> pod, and the backplane delivers it to clients connected to the other. <c>resync</c> goes
/// to the restoring pod's own connections only. Needs Docker (Testcontainers).
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class TwoHostsTests(RedisContainerFixture redis) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);

    private NotificationHost _a = null!;
    private NotificationHost _b = null!;
    private readonly List<HubClient> _clients = [];

    public async Task InitializeAsync()
    {
        _a = await NotificationHost.StartAsync(redis.ConnectionString);
        _b = await NotificationHost.StartAsync(redis.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        foreach (var client in _clients)
        {
            await client.DisposeAsync();
        }

        await _a.DisposeAsync();
        await _b.DisposeAsync();
    }

    [Fact]
    public async Task A_client_on_host_A_receives_a_change_consumed_by_host_B()
    {
        var onA = await Connect(_a, _a.User(NotificationHost.View));
        Assert.Equal(SubscribeStatus.Ok, await onA.SubscribeAsync(NotificationHost.WarehousesTopic));

        // Host B's consumer got the Kafka message (one consumer group: only B forwards it).
        await _b.Dispatcher.DispatchAsync(NotificationHost.Change("42"), CancellationToken.None);

        Assert.True(await Eventually.TrueAsync(() => onA.Changed.Count == 1, Wait), "The change forwarded by host B did not reach the client on host A.");
        Assert.Equal("42", onA.Changed[0].EntityId);
    }

    [Fact]
    public async Task A_change_for_a_user_reaches_their_connections_on_both_hosts()
    {
        var alice = Guid.NewGuid();
        _a.Grant(alice, NotificationHost.View);
        _b.Grant(alice, NotificationHost.View);
        var aliceOnA = await Connect(_a, alice);
        var aliceOnB = await Connect(_b, alice);

        await _b.Dispatcher.DispatchAsync(NotificationHost.Change(userId: alice), CancellationToken.None);

        Assert.True(await Eventually.TrueAsync(() => aliceOnA.Changed.Count == 1 && aliceOnB.Changed.Count == 1, Wait));
    }

    [Fact]
    public async Task Resync_goes_to_the_local_connections_of_the_restoring_host_only()
    {
        var onA = await Connect(_a, _a.User(NotificationHost.View));
        var alsoOnA = await Connect(_a, _a.User(NotificationHost.View));
        var onB = await Connect(_b, _b.User(NotificationHost.View));

        var sent = await _a.Resync.ResyncLocalConnectionsAsync();

        Assert.Equal(2, sent);
        Assert.True(await Eventually.TrueAsync(() => onA.Resyncs == 1 && alsoOnA.Resyncs == 1, Wait));
        await Task.Delay(Quiet);
        Assert.Equal(0, onB.Resyncs);
    }

    [Fact]
    public async Task Backplane_channels_carry_the_environment_prefix()
    {
        var client = await Connect(_a, _a.User(NotificationHost.View));
        await client.SubscribeAsync(NotificationHost.WarehousesTopic);

        var channels = await redis.ChannelsAsync("*NotificationHub*");

        Assert.NotEmpty(channels);
        Assert.All(channels, channel => Assert.StartsWith("dev:signalr:", channel, StringComparison.Ordinal));
        Assert.Contains(channels, channel => channel.EndsWith(":group:" + NotificationHost.WarehousesTopic, StringComparison.Ordinal));
    }

    private async Task<HubClient> Connect(NotificationHost host, Guid userId)
    {
        var client = await HubClient.ConnectAsync(host.HubUrl, TestTokens.For(userId));
        _clients.Add(client);
        return client;
    }
}
