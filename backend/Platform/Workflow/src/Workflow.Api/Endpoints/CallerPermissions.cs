using System.Collections.Frozen;
using Platform.Authorization.Client.Enforcement;
using Platform.Authorization.Client.Cache;
using Workflow.Application.Ports;

namespace Workflow.Api.Endpoints;

/// <summary>The permission codes of the person behind the current request; none outside a request.</summary>
internal sealed class CallerPermissions(IHttpContextAccessor accessor, IPermissionChecker checker, PermissionCache cache) : ICallerPermissions
{
    public IReadOnlySet<string> ForSubject(Guid subject) => cache.GetOrEmpty(subject);

    public IReadOnlySet<string> Current =>
        accessor.HttpContext?.User is { Identity.IsAuthenticated: true } user ? checker.GetPermissions(user) : FrozenSet<string>.Empty;
}
