using Notification.Api.Messaging;
using Notification.Contracts.Hub;
using Notification.IntegrationTests.Support;

namespace Notification.IntegrationTests;

/// <summary>
/// Kafka → hub (docs/plans/CACHING-REALTIME-PLAN.md §6): a change with a user goes to that user's connections only, one
/// without goes to the topic's group, and old or invalid changes are skipped. Needs Docker (Testcontainers).
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class DispatcherTests(RedisContainerFixture redis) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);

    private NotificationHost _host = null!;
    private readonly List<HubClient> _clients = [];

    public async Task InitializeAsync() => _host = await NotificationHost.StartAsync(redis.ConnectionString);

    public async Task DisposeAsync()
    {
        foreach (var client in _clients)
        {
            await client.DisposeAsync();
        }

        await _host.DisposeAsync();
    }

    [Fact]
    public async Task A_change_for_a_user_reaches_every_connection_of_that_user_and_nobody_else()
    {
        var alice = _host.User(NotificationHost.View);
        var aliceTab1 = await Connect(alice);
        var aliceTab2 = await Connect(alice);
        var bob = await Connect(_host.User(NotificationHost.View));
        await bob.SubscribeAsync(NotificationHost.WarehousesTopic);

        var outcome = await _host.Dispatcher.DispatchAsync(NotificationHost.Change(userId: alice), CancellationToken.None);

        Assert.Equal(DispatchOutcome.Sent, outcome);
        Assert.True(await Eventually.TrueAsync(() => aliceTab1.Changed.Count == 1 && aliceTab2.Changed.Count == 1, Wait));
        await Task.Delay(Quiet);
        Assert.Empty(bob.Changed);
    }

    [Fact]
    public async Task A_change_without_a_user_reaches_the_topic_group_only()
    {
        var subscribed = await Connect(_host.User(NotificationHost.View));
        var notSubscribed = await Connect(_host.User(NotificationHost.View));
        await subscribed.SubscribeAsync(NotificationHost.WarehousesTopic);

        await _host.Dispatcher.DispatchAsync(NotificationHost.Change(entityId: null), CancellationToken.None);

        Assert.True(await Eventually.TrueAsync(() => subscribed.Changed.Count == 1, Wait));
        Assert.Null(subscribed.Changed[0].EntityId);
        await Task.Delay(Quiet);
        Assert.Empty(notSubscribed.Changed);
    }

    [Fact]
    public async Task Changes_older_than_the_limit_are_skipped()
    {
        var client = await Connect(_host.User(NotificationHost.View));
        await client.SubscribeAsync(NotificationHost.WarehousesTopic);

        var old = await _host.Dispatcher.DispatchAsync(NotificationHost.Change("old", occurredAt: DateTimeOffset.UtcNow.AddMinutes(-3)), CancellationToken.None);
        var recent = await _host.Dispatcher.DispatchAsync(NotificationHost.Change("recent", occurredAt: DateTimeOffset.UtcNow.AddMinutes(-1)), CancellationToken.None);

        Assert.Equal(DispatchOutcome.TooOld, old);
        Assert.Equal(DispatchOutcome.Sent, recent);
        Assert.True(await Eventually.TrueAsync(() => client.Changed.Count == 1, Wait));
        await Task.Delay(Quiet);
        Assert.Equal(["recent"], client.Changed.Select(c => c.EntityId));
    }

    [Fact]
    public async Task An_invalid_change_is_skipped()
    {
        var outcome = await _host.Dispatcher.DispatchAsync(NotificationHost.Change() with { Topic = "Not A Topic" }, CancellationToken.None);

        Assert.Equal(DispatchOutcome.Invalid, outcome);
    }

    [Fact]
    public async Task The_changed_event_carries_no_user()
    {
        var alice = _host.User(NotificationHost.View);
        var client = await Connect(alice);

        await _host.Dispatcher.DispatchAsync(NotificationHost.Change(userId: alice), CancellationToken.None);

        Assert.True(await Eventually.TrueAsync(() => client.Changed.Count == 1, Wait));
        Assert.DoesNotContain(typeof(ChangedEvent).GetProperties(), property => property.Name.Contains("User", StringComparison.Ordinal));
    }

    private async Task<HubClient> Connect(Guid userId)
    {
        var client = await HubClient.ConnectAsync(_host.HubUrl, TestTokens.For(userId));
        _clients.Add(client);
        return client;
    }
}
