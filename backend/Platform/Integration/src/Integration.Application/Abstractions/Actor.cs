using BB.Application.Security;

namespace Integration.Application.Abstractions;

/// <summary>Who to record as <c>CHANGED_BY</c>: the signed-in user's id, or the service itself.</summary>
public static class Actor
{
    public const string System = "system:integration";

    public static string Of(ICurrentUser user) => user.UserId?.ToString() ?? System;
}
