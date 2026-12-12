namespace Notification.Contracts.Hub;

/// <summary>
/// What a client sees of the Notification hub (docs/plans/CACHING-REALTIME-PLAN.md §6 "Hub"): the path, the methods it may call
/// and the events it receives. Shared by the hub, its tests and .NET clients; the browser uses the same strings.
/// </summary>
public static class NotificationHubContract
{
    /// <summary>The hub's path. WebSockets only, no negotiation needed (<c>skipNegotiation</c>); token in <c>access_token</c>.</summary>
    public const string Path = "/hubs/notification";

    /// <summary>Client → server: <c>Subscribe(topic)</c> → <see cref="SubscribeResult"/>.</summary>
    public const string Subscribe = "Subscribe";

    /// <summary>Client → server: <c>Unsubscribe(topic)</c> → <see cref="SubscribeResult"/>.</summary>
    public const string Unsubscribe = "Unsubscribe";

    /// <summary>Server → client: <see cref="ChangedEvent"/>.</summary>
    public const string Changed = "changed";

    /// <summary>Server → client, no payload: refetch everything that is shown (messages may have been missed).</summary>
    public const string Resync = "resync";
}

/// <summary>The answer to <c>Subscribe</c> / <c>Unsubscribe</c>. <see cref="Status"/> is one of <see cref="SubscribeStatus"/>.</summary>
public sealed record SubscribeResult(string Status)
{
    public static readonly SubscribeResult Ok = new(SubscribeStatus.Ok);
    public static readonly SubscribeResult Forbidden = new(SubscribeStatus.Forbidden);
    public static readonly SubscribeResult Unknown = new(SubscribeStatus.Unknown);
}

public static class SubscribeStatus
{
    /// <summary>Subscribed (or unsubscribed).</summary>
    public const string Ok = "ok";

    /// <summary>The topic exists but the user has none of its permissions. Not subscribed.</summary>
    public const string Forbidden = "forbidden";

    /// <summary>No service declares this topic. Not subscribed.</summary>
    public const string Unknown = "unknown";
}

/// <summary>The <c>changed</c> event: a realtime change without its target user.</summary>
public sealed record ChangedEvent(string Topic, string EntityType, string? EntityId, string Kind, DateTimeOffset OccurredAt);
