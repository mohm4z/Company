using System.Security.Cryptography;
using System.Text;
using Notification.Contracts;
using Notification.Contracts.Events;

namespace Platform.Notification.Client.Topics;

/// <summary>
/// Where a service declares its realtime topics and the permissions a subscriber needs (docs/plans/CACHING-REALTIME-PLAN.md
/// §6, decision D12). <see cref="Manifest.RealtimeTopicManifestPublisher"/> sends them to Notification at startup:
/// <code>
/// services.AddPlatformRealtime(configuration, serviceName: "inventory", topics => topics
///     .Topic("inventory.warehouses", InventoryPermissions.WarehousesView, InventoryPermissions.WarehousesManage));
/// </code>
/// Several permissions on a topic mean "any of them". Mistakes (a topic of another service, a duplicate, no permission)
/// throw at startup.
/// </summary>
public sealed class RealtimeTopicsRegistry
{
    private readonly List<RealtimeTopicDefinition> _topics = [];

    public RealtimeTopicsRegistry(string service)
    {
        if (!RealtimeTopicName.IsValidService(service))
        {
            throw new ArgumentException($"'{service}' is not a service name: lower case letters, digits and hyphens, e.g. inventory.", nameof(service));
        }

        Service = service;
    }

    /// <summary>Lower-case service name, e.g. <c>inventory</c>; every topic starts with it.</summary>
    public string Service { get; }

    public IReadOnlyList<RealtimeTopicDefinition> Topics => _topics;

    /// <summary>Declares <paramref name="topic"/>; a subscriber needs any one of <paramref name="permissions"/>.</summary>
    public RealtimeTopicsRegistry Topic(string topic, params string[] permissions)
    {
        if (!RealtimeTopicName.BelongsTo(topic, Service))
        {
            throw new ArgumentException($"'{topic}' must be {Service}.<entities> in lower case, e.g. {Service}.warehouses.", nameof(topic));
        }

        if (IsDeclared(topic))
        {
            throw new ArgumentException($"'{topic}' is declared twice.", nameof(topic));
        }

        if (permissions.Length == 0 || permissions.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"'{topic}' needs at least one permission, and no blank one.", nameof(permissions));
        }

        _topics.Add(new RealtimeTopicDefinition(topic, [.. permissions.Distinct(StringComparer.Ordinal)]));
        return this;
    }

    public bool IsDeclared(string topic) => _topics.Any(t => t.Topic == topic);

    /// <summary>The manifest to publish. Its version is a hash of the content, so an unchanged service sends the same version.</summary>
    public RealtimeTopicManifest BuildManifest(DateTime publishedAtUtc)
    {
        var ordered = _topics
            .OrderBy(t => t.Topic, StringComparer.Ordinal)
            .Select(t => t with { Permissions = [.. t.Permissions.Order(StringComparer.Ordinal)] })
            .ToList();
        var content = new StringBuilder(Service);
        foreach (var topic in ordered)
        {
            content.Append('\n').Append(topic.Topic).Append('|').AppendJoin(',', topic.Permissions);
        }

        var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToString())))[..16];
        return new RealtimeTopicManifest(Service, version, ordered, publishedAtUtc);
    }
}
