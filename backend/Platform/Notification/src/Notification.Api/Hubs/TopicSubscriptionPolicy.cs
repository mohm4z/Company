using System.Security.Claims;
using Notification.Api.Topics;
using Notification.Contracts;
using Notification.Contracts.Hub;
using Platform.Authorization.Client.Enforcement;

namespace Notification.Api.Hubs;

/// <summary>
/// Who may join a topic's group (docs/plans/CACHING-REALTIME-PLAN.md §6, decision D12), fail closed:
/// <list type="bullet">
/// <item>no service declares the topic (or the manifests are still loading) → <c>unknown</c>;</item>
/// <item>the user has none of the topic's permissions (or the permission cache is still loading) → <c>forbidden</c>;</item>
/// <item>otherwise <c>ok</c>. Several permissions on a topic mean any one of them.</item>
/// </list>
/// </summary>
public sealed class TopicSubscriptionPolicy(RealtimeTopicCatalog catalog, IPermissionChecker permissions)
{
    public SubscribeResult Check(ClaimsPrincipal? user, string? topic)
    {
        if (!RealtimeTopicName.IsValid(topic) || catalog.PermissionsOf(topic!) is not { } required)
        {
            return SubscribeResult.Unknown;
        }

        return user is not null && permissions.HasAny(user, required) ? SubscribeResult.Ok : SubscribeResult.Forbidden;
    }

    /// <summary>True when some service declares <paramref name="topic"/>.</summary>
    public bool IsKnown(string? topic) => RealtimeTopicName.IsValid(topic) && catalog.PermissionsOf(topic!) is not null;
}
