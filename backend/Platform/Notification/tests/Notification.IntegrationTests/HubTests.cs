using System.Net;
using System.Net.Http.Headers;
using Notification.Contracts.Hub;
using Notification.IntegrationTests.Support;

namespace Notification.IntegrationTests;

/// <summary>
/// The hub on a real host with the Redis backplane (docs/plans/CACHING-REALTIME-PLAN.md §6 "Hub", §10): who may connect and
/// subscribe, and where the access token may come from. Needs Docker (Testcontainers).
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class HubTests(RedisContainerFixture redis) : IAsyncLifetime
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
    public async Task A_user_with_a_permission_of_the_topic_subscribes_and_receives_its_changes()
    {
        var client = await Connect(_host.User(NotificationHost.View));

        Assert.Equal(SubscribeStatus.Ok, await client.SubscribeAsync(NotificationHost.WarehousesTopic));
        await _host.Dispatcher.DispatchAsync(NotificationHost.Change("42"), CancellationToken.None);

        Assert.True(await Eventually.TrueAsync(() => client.Changed.Count == 1, Wait));
        var changed = client.Changed[0];
        Assert.Equal((NotificationHost.WarehousesTopic, "Warehouse", "42", "Updated"), (changed.Topic, changed.EntityType, changed.EntityId, changed.Kind));
    }

    [Fact]
    public async Task A_user_without_the_permission_is_forbidden_and_receives_nothing()
    {
        var allowed = await Connect(_host.User(NotificationHost.Manage));
        var other = await Connect(_host.User("Sales.Customers.View"));

        Assert.Equal(SubscribeStatus.Ok, await allowed.SubscribeAsync(NotificationHost.WarehousesTopic));
        Assert.Equal(SubscribeStatus.Forbidden, await other.SubscribeAsync(NotificationHost.WarehousesTopic));
        await _host.Dispatcher.DispatchAsync(NotificationHost.Change(), CancellationToken.None);

        Assert.True(await Eventually.TrueAsync(() => allowed.Changed.Count == 1, Wait));
        await Task.Delay(Quiet);
        Assert.Empty(other.Changed);
    }

    [Fact]
    public async Task An_unknown_topic_is_refused()
    {
        var client = await Connect(_host.User(NotificationHost.View));

        Assert.Equal(SubscribeStatus.Unknown, await client.SubscribeAsync("inventory.items"));
        Assert.Equal(SubscribeStatus.Unknown, await client.SubscribeAsync("not a topic"));
        Assert.Equal(SubscribeStatus.Unknown, await client.UnsubscribeAsync("inventory.items"));
    }

    [Fact]
    public async Task After_unsubscribe_no_more_changes_arrive()
    {
        var client = await Connect(_host.User(NotificationHost.View));
        await client.SubscribeAsync(NotificationHost.WarehousesTopic);

        Assert.Equal(SubscribeStatus.Ok, await client.UnsubscribeAsync(NotificationHost.WarehousesTopic));
        await _host.Dispatcher.DispatchAsync(NotificationHost.Change(), CancellationToken.None);

        await Task.Delay(Quiet);
        Assert.Empty(client.Changed);
    }

    [Fact]
    public async Task A_connection_without_a_valid_token_is_refused()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => HubClient.ConnectAsync(_host.HubUrl, "not-a-token"));
        await Assert.ThrowsAnyAsync<Exception>(() => HubClient.ConnectWithQueryTokenAsync(_host.HubUrl, ""));
    }

    [Fact]
    public async Task The_token_may_come_from_the_query_string_on_the_hub()
    {
        var userId = _host.User(NotificationHost.View);

        var client = await HubClient.ConnectWithQueryTokenAsync(_host.HubUrl, TestTokens.For(userId));
        _clients.Add(client);

        Assert.Equal(SubscribeStatus.Ok, await client.SubscribeAsync(NotificationHost.WarehousesTopic));
        using var http = new HttpClient();
        var negotiate = await http.PostAsync($"{_host.HubUrl}/negotiate?negotiateVersion=1&access_token={TestTokens.For(userId)}", null);
        Assert.Equal(HttpStatusCode.OK, negotiate.StatusCode);
    }

    [Fact]
    public async Task Outside_hubs_a_query_string_token_is_ignored()
    {
        var token = TestTokens.For(Guid.NewGuid());
        using var http = new HttpClient();

        var withQuery = await http.GetAsync($"{_host.Address}/probe?access_token={token}");
        using var withHeader = new HttpRequestMessage(HttpMethod.Get, $"{_host.Address}/probe");
        withHeader.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var withHeaderResponse = await http.SendAsync(withHeader);

        Assert.Equal(HttpStatusCode.Unauthorized, withQuery.StatusCode);
        Assert.Equal(HttpStatusCode.OK, withHeaderResponse.StatusCode);
    }

    [Fact]
    public async Task The_connection_closes_when_the_access_token_expires()
    {
        var userId = _host.User(NotificationHost.View);

        var client = await HubClient.ConnectAsync(_host.HubUrl, TestTokens.For(userId, lifetime: TimeSpan.FromSeconds(8)));
        _clients.Add(client);

        Assert.False(client.Closed);
        Assert.True(await Eventually.TrueAsync(() => client.Closed, TimeSpan.FromSeconds(20)), "The connection outlived its access token.");
    }

    [Fact]
    public async Task Only_websockets_are_offered()
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_host.HubUrl}/negotiate?negotiateVersion=1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.For(Guid.NewGuid()));

        var body = await (await http.SendAsync(request)).Content.ReadAsStringAsync();

        Assert.Contains("\"WebSockets\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("ServerSentEvents", body, StringComparison.Ordinal);
        Assert.DoesNotContain("LongPolling", body, StringComparison.Ordinal);
    }

    private async Task<HubClient> Connect(Guid userId)
    {
        var client = await HubClient.ConnectAsync(_host.HubUrl, TestTokens.For(userId));
        _clients.Add(client);
        return client;
    }
}
