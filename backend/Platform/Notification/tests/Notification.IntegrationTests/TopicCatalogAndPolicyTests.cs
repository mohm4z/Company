using System.Security.Claims;
using BB.Security;
using Notification.Api.Hubs;
using Notification.Api.Topics;
using Notification.Contracts.Events;
using Notification.Contracts.Hub;
using Platform.Authorization.Client.Enforcement;

namespace Notification.IntegrationTests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §6, decision D12: the topics come from the services' manifests, and a subscription is
/// ok / forbidden / unknown, failing closed while either source is still loading.
/// </summary>
public sealed class TopicCatalogAndPolicyTests
{
    private const string Topic = "inventory.warehouses";
    private const string View = "Inventory.Warehouses.View";
    private const string Manage = "Inventory.Warehouses.Manage";

    private readonly RealtimeTopicCatalog _catalog = new();
    private readonly FakePermissions _permissions = new();

    [Fact]
    public void A_topic_is_known_with_its_permissions_once_the_catalog_is_ready()
    {
        _catalog.Apply(Manifest("inventory", (Topic, [View, Manage])));
        Assert.Null(_catalog.PermissionsOf(Topic));

        _catalog.MarkReady();

        Assert.Equal([View, Manage], _catalog.PermissionsOf(Topic));
        Assert.Null(_catalog.PermissionsOf("inventory.items"));
    }

    [Fact]
    public void A_newer_manifest_replaces_the_service_topics_and_a_tombstone_removes_them()
    {
        _catalog.MarkReady();
        _catalog.Apply(Manifest("inventory", (Topic, [View]), ("inventory.items", [View])));
        _catalog.Apply(Manifest("sales", ("sales.warehouses", ["Sales.Customers.View"])));

        _catalog.Apply(Manifest("inventory", (Topic, [Manage])));

        Assert.Equal([Manage], _catalog.PermissionsOf(Topic));
        Assert.Null(_catalog.PermissionsOf("inventory.items"));
        Assert.Equal(2, _catalog.TopicCount);

        _catalog.Remove("inventory");

        Assert.Null(_catalog.PermissionsOf(Topic));
        Assert.NotNull(_catalog.PermissionsOf("sales.warehouses"));
    }

    [Fact]
    public void A_service_cannot_declare_another_services_topic_or_one_without_permission()
    {
        _catalog.MarkReady();

        var rejected = _catalog.Apply(Manifest("sales", (Topic, [View]), ("sales.items", []), ("sales.warehouses", ["Sales.Customers.View"])));

        Assert.Equal([Topic, "sales.items"], rejected);
        Assert.Null(_catalog.PermissionsOf(Topic));
        Assert.Null(_catalog.PermissionsOf("sales.items"));
        Assert.NotNull(_catalog.PermissionsOf("sales.warehouses"));
    }

    [Fact]
    public void Subscribe_is_ok_with_any_one_of_the_topics_permissions()
    {
        var policy = ReadyPolicy();

        Assert.Equal(SubscribeStatus.Ok, policy.Check(User(View), Topic).Status);
        Assert.Equal(SubscribeStatus.Ok, policy.Check(User(Manage), Topic).Status);
    }

    [Fact]
    public void Subscribe_is_forbidden_without_one_of_them()
    {
        var policy = ReadyPolicy();

        Assert.Equal(SubscribeStatus.Forbidden, policy.Check(User("Sales.Customers.View"), Topic).Status);
        Assert.Equal(SubscribeStatus.Forbidden, policy.Check(User(), Topic).Status);
        Assert.Equal(SubscribeStatus.Forbidden, policy.Check(null, Topic).Status);
    }

    [Theory]
    [InlineData("inventory.items")]
    [InlineData("INVENTORY.WAREHOUSES")]
    [InlineData("inventory.warehouses.x")]
    [InlineData("")]
    [InlineData(null)]
    public void Subscribe_to_a_topic_no_service_declares_is_unknown(string? topic) =>
        Assert.Equal(SubscribeStatus.Unknown, ReadyPolicy().Check(User(View), topic).Status);

    [Fact]
    public void While_the_manifests_load_every_topic_is_unknown()
    {
        _catalog.Apply(Manifest("inventory", (Topic, [View])));
        var policy = new TopicSubscriptionPolicy(_catalog, _permissions);

        Assert.Equal(SubscribeStatus.Unknown, policy.Check(User(View), Topic).Status);
        Assert.False(policy.IsKnown(Topic));
    }

    private TopicSubscriptionPolicy ReadyPolicy()
    {
        _catalog.Apply(Manifest("inventory", (Topic, [View, Manage])));
        _catalog.MarkReady();
        return new TopicSubscriptionPolicy(_catalog, _permissions);
    }

    private ClaimsPrincipal User(params string[] permissions)
    {
        var id = Guid.NewGuid();
        _permissions.Grant(id, permissions);
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(TokenClaimTypes.Subject, id.ToString())], "Bearer"));
    }

    private static RealtimeTopicManifest Manifest(string service, params (string Topic, string[] Permissions)[] topics) =>
        new(service, "v", [.. topics.Select(t => new RealtimeTopicDefinition(t.Topic, t.Permissions))], DateTime.UtcNow);

    /// <summary>The permission cache's behaviour: any one of the permissions; nothing for an unknown user.</summary>
    private sealed class FakePermissions : IPermissionChecker
    {
        private readonly Dictionary<Guid, HashSet<string>> _granted = [];

        public bool IsReady => true;

        public void Grant(Guid userId, string[] permissions) => _granted[userId] = [.. permissions];

        public bool HasAny(ClaimsPrincipal user, IEnumerable<string> permissions) => permissions.Any(GetPermissions(user).Contains);

        public IReadOnlySet<string> GetPermissions(ClaimsPrincipal user) =>
            Guid.TryParse(user.FindFirst(TokenClaimTypes.Subject)?.Value, out var id) && _granted.TryGetValue(id, out var set) ? set : new HashSet<string>();
    }
}
