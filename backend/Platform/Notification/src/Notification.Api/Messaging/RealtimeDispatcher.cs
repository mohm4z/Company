using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Notification.Api.Hubs;
using Notification.Contracts;
using Notification.Contracts.Events;
using Notification.Contracts.Hub;

namespace Notification.Api.Messaging;

/// <summary>
/// Forwards one <see cref="RealtimeChange"/> to the hub (docs/plans/CACHING-REALTIME-PLAN.md §6 "Kafka → hub"):
/// <see cref="RealtimeChange.UserId"/> set → that user's connections, otherwise the topic's group. Through the Redis
/// backplane it reaches the connections on every pod. Messages older than <see cref="NotificationOptions.MaxMessageAge"/>
/// are skipped. Never throws for a send failure (logged): the clients get <c>resync</c> when the backplane is back.
/// </summary>
public sealed partial class RealtimeDispatcher(
    IHubContext<NotificationHub> hub,
    IOptionsMonitor<NotificationOptions> options,
    TimeProvider timeProvider,
    ILogger<RealtimeDispatcher> logger)
{
    public async Task<DispatchOutcome> DispatchAsync(RealtimeChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!RealtimeTopicName.IsValid(change.Topic) || string.IsNullOrWhiteSpace(change.EntityType) || string.IsNullOrWhiteSpace(change.Kind))
        {
            Log.Invalid(logger, change.Topic);
            return DispatchOutcome.Invalid;
        }

        var age = timeProvider.GetUtcNow() - change.OccurredAt;
        if (age > options.CurrentValue.MaxMessageAge)
        {
            Log.TooOld(logger, change.Topic, change.EntityId, age);
            return DispatchOutcome.TooOld;
        }

        var changed = new ChangedEvent(change.Topic, change.EntityType, change.EntityId, change.Kind, change.OccurredAt);
        var clients = change.UserId is { } userId
            ? hub.Clients.User(SubjectUserIdProvider.Format(userId))
            : hub.Clients.Group(change.Topic);
        try
        {
            await clients.SendAsync(NotificationHubContract.Changed, changed, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.SendFailed(logger, exception, change.Topic, change.EntityId);
            return DispatchOutcome.Failed;
        }

        Log.Sent(logger, change.Topic, change.EntityId, change.Kind, change.UserId is null ? "group" : "user");
        return DispatchOutcome.Sent;
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Forwarded {RealtimeTopic} {EntityId} {ChangeKind} to the {RealtimeTarget}")]
        public static partial void Sent(ILogger logger, string realtimeTopic, string? entityId, string changeKind, string realtimeTarget);

        [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Skipped {RealtimeTopic} {EntityId}: {MessageAge} old")]
        public static partial void TooOld(ILogger logger, string realtimeTopic, string? entityId, TimeSpan messageAge);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Skipped an invalid realtime change (topic {RealtimeTopic})")]
        public static partial void Invalid(ILogger logger, string? realtimeTopic);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Could not forward {RealtimeTopic} {EntityId} to the hub; clients resync when the backplane is back")]
        public static partial void SendFailed(ILogger logger, Exception exception, string realtimeTopic, string? entityId);
    }
}

public enum DispatchOutcome
{
    Sent,
    TooOld,
    Invalid,
    Failed,
}
