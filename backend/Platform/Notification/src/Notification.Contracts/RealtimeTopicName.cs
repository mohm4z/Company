using System.Text.RegularExpressions;

namespace Notification.Contracts;

/// <summary>
/// Shape of a realtime topic and of a service name (docs/plans/CACHING-REALTIME-PLAN.md §6): <c>{service}.{entities}</c>, lower
/// case letters, digits and hyphens, e.g. <c>inventory.warehouses</c>. The topic is also the hub group name.
/// </summary>
public static partial class RealtimeTopicName
{
    public const int MaxLength = 100;

    public static bool IsValidService(string? service) => service is not null && ServicePattern().IsMatch(service);

    public static bool IsValid(string? topic) => topic is { Length: <= MaxLength } && TopicPattern().IsMatch(topic);

    /// <summary>True when <paramref name="topic"/> is valid and belongs to <paramref name="service"/>.</summary>
    public static bool BelongsTo(string topic, string service) =>
        IsValid(topic) && topic.StartsWith(service + ".", StringComparison.Ordinal);

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ServicePattern();

    [GeneratedRegex("^[a-z][a-z0-9-]*\\.[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex TopicPattern();
}
