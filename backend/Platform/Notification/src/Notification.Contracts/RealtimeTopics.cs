namespace Notification.Contracts;

/// <summary>
/// Kafka topics of the Notification service (docs/plans/CACHING-REALTIME-PLAN.md §6). Producers and consumers reference these
/// constants, never a string copy. Created by <c>docker-compose.kafka.yml</c> (kafka-init).
/// </summary>
public static class RealtimeTopics
{
    /// <summary>
    /// Thin "something changed" messages from every service (<see cref="Events.RealtimeChange"/>), written to each
    /// service's outbox by <c>Platform.Notification.Client</c>. Key = <c>{realtimeTopic}/{entityId}</c>
    /// (<see cref="Events.RealtimeChange.MessageKey"/>). Delete policy, short retention (1 h): a message is only useful
    /// for a moment. Consumer: Notification (one consumer group for all its pods).
    /// </summary>
    public const string Changes = "notification.realtime.v1";

    /// <summary>
    /// The realtime topics each service declares and the permissions they need (<see cref="Events.RealtimeTopicManifest"/>),
    /// published at every start. Key = service name; compacted, so every Notification pod rebuilds the full list by reading
    /// the topic from the beginning.
    /// </summary>
    public const string Manifests = "notification.realtime-topics.v1";
}
