namespace Notification.Contracts.Events;

/// <summary>
/// The realtime topics of one service and who may subscribe to them (docs/plans/CACHING-REALTIME-PLAN.md §6, decision D12), on
/// <see cref="RealtimeTopics.Manifests"/> with key = <see cref="Service"/>. Published by <c>Platform.Notification.Client</c>
/// at every start; the latest one replaces the previous one.
/// </summary>
/// <param name="Service">Lower-case service name, e.g. <c>inventory</c>.</param>
/// <param name="Version">Hash of the content: an unchanged service publishes the same version.</param>
/// <param name="Topics">Every topic of the service.</param>
/// <param name="PublishedAtUtc">When it was published.</param>
public sealed record RealtimeTopicManifest(
    string Service,
    string Version,
    IReadOnlyList<RealtimeTopicDefinition> Topics,
    DateTime PublishedAtUtc);

/// <param name="Topic"><c>{service}.{entities}</c>, e.g. <c>inventory.warehouses</c>.</param>
/// <param name="Permissions">A subscriber needs <b>any one</b> of these (same rule as <c>RequirePermission</c>). Never empty.</param>
public sealed record RealtimeTopicDefinition(string Topic, IReadOnlyList<string> Permissions);
