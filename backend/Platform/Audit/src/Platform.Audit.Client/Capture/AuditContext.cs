using System.Diagnostics;
using Audit.Contracts.Events;
using BB.Application.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Platform.Audit.Client.Capture;

/// <summary>Who and which request an audit entry belongs to; shared by the interceptor and <c>AuditRecorder</c>.</summary>
internal static class AuditContext
{
    /// <summary>The signed-in user (name copied), or the service itself as a system actor.</summary>
    public static AuditActor CurrentActor(IServiceProvider services, string service)
    {
        var user = services.GetService<ICurrentUser>();
        return user is { IsAuthenticated: true, UserId: { } userId }
            ? AuditActor.ForUser(userId, ChangeExtractor.Cut(user.Name ?? user.UserName, AuditSaveChangesInterceptor.MaxActorNameLength))
            : AuditActor.ForSystem(service);
    }

    /// <summary>The trace id of the current activity (the HTTP request); null without one.</summary>
    public static string? CurrentCorrelationId() => Activity.Current switch
    {
        null => null,
        { IdFormat: ActivityIdFormat.W3C } activity => activity.TraceId.ToHexString(),
        var activity => activity.RootId,
    };
}
