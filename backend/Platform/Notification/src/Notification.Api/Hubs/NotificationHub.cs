using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Notification.Contracts.Hub;

namespace Notification.Api.Hubs;

/// <summary>
/// The realtime hub at <c>/hubs/notification</c> (docs/plans/CACHING-REALTIME-PLAN.md §6 "Hub"). Signed-in users only (access
/// token from the header or, under <c>/hubs/</c> only, the <c>access_token</c> query parameter); the connection closes
/// when the token expires. Every connection is in its user's group (<c>sub</c>) automatically.
/// <para>
/// Clients may only subscribe and unsubscribe: business commands stay HTTP APIs. Events: <c>changed</c>
/// (<see cref="ChangedEvent"/>) and <c>resync</c>.
/// </para>
/// </summary>
[Authorize]
public sealed class NotificationHub(TopicSubscriptionPolicy policy, LocalConnectionRegistry connections, ILogger<NotificationHub> logger) : Hub
{
    public override Task OnConnectedAsync()
    {
        connections.Add(Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>Joins the topic's group when the topic exists and the user has one of its permissions.</summary>
    public async Task<SubscribeResult> Subscribe(string topic)
    {
        var result = policy.Check(Context.User, topic);
        if (result.Status == SubscribeStatus.Ok)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, topic, Context.ConnectionAborted);
        }

        logger.LogDebug("Subscribe {RealtimeTopic} by user {UserId}: {SubscribeStatus}", topic, Context.UserIdentifier, result.Status);
        return result;
    }

    public async Task<SubscribeResult> Unsubscribe(string topic)
    {
        if (!policy.IsKnown(topic))
        {
            return SubscribeResult.Unknown;
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, topic, Context.ConnectionAborted);
        return SubscribeResult.Ok;
    }
}
