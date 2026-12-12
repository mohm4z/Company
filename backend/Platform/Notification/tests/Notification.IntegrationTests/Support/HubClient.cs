using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using Notification.Contracts.Hub;

namespace Notification.IntegrationTests.Support;

/// <summary>
/// A client of the hub as the browser will connect (docs/plans/CACHING-REALTIME-PLAN.md §7): WebSockets only, no negotiation.
/// Keeps every <c>changed</c> and <c>resync</c> it receives.
/// </summary>
internal sealed class HubClient : IAsyncDisposable
{
    private readonly ConcurrentQueue<ChangedEvent> _changed = new();
    private int _resyncs;
    private int _closed;

    private HubClient(HubConnection connection)
    {
        Connection = connection;
        connection.On<ChangedEvent>(NotificationHubContract.Changed, changed => _changed.Enqueue(changed));
        connection.On(NotificationHubContract.Resync, () => Interlocked.Increment(ref _resyncs));
        connection.Closed += _ =>
        {
            Interlocked.Exchange(ref _closed, 1);
            return Task.CompletedTask;
        };
    }

    public HubConnection Connection { get; }

    public IReadOnlyList<ChangedEvent> Changed => [.. _changed];

    public int Resyncs => Volatile.Read(ref _resyncs);

    public bool Closed => Volatile.Read(ref _closed) == 1;

    /// <summary>Connects with the token as a header (what the .NET client does).</summary>
    public static Task<HubClient> ConnectAsync(string hubUrl, string token) =>
        StartAsync(hubUrl, options => options.AccessTokenProvider = () => Task.FromResult<string?>(token));

    /// <summary>Connects with the token in the <c>access_token</c> query parameter (what a browser WebSocket does).</summary>
    public static Task<HubClient> ConnectWithQueryTokenAsync(string hubUrl, string token) =>
        StartAsync($"{hubUrl}?access_token={Uri.EscapeDataString(token)}", _ => { });

    public async Task<string> SubscribeAsync(string topic) =>
        (await Connection.InvokeAsync<SubscribeResult>(NotificationHubContract.Subscribe, topic)).Status;

    public async Task<string> UnsubscribeAsync(string topic) =>
        (await Connection.InvokeAsync<SubscribeResult>(NotificationHubContract.Unsubscribe, topic)).Status;

    private static async Task<HubClient> StartAsync(string url, Action<HttpConnectionOptions> configure)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                options.Transports = HttpTransportType.WebSockets;
                options.SkipNegotiation = true;
                configure(options);
            })
            .Build();
        var client = new HubClient(connection);
        await connection.StartAsync();
        // One round trip: the server has finished OnConnected (user channel, local registry) before it answers.
        await client.UnsubscribeAsync("ping.ping");
        return client;
    }

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}
