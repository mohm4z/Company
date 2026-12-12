namespace BB.Application.Security;

/// <summary>
/// The signed-in user of the current request, read from our own access token (docs/plans/AUTH-PLAN.md §5). Use cases depend on
/// this port; the implementation lives in <c>BB.Security</c>. Ids are the internal user id (<c>sub</c>), never an SSO id.
/// </summary>
public interface ICurrentUser
{
    /// <summary>True when the request carries a valid access token.</summary>
    bool IsAuthenticated { get; }

    /// <summary>Internal user id (<c>sub</c>); null for an anonymous request.</summary>
    Guid? UserId { get; }

    /// <summary>Display name (<c>name</c>).</summary>
    string? Name { get; }

    /// <summary>E-mail (<c>email</c>).</summary>
    string? Email { get; }

    /// <summary>Sign-in name (<c>preferred_username</c>).</summary>
    string? UserName { get; }

    /// <summary>Session id (<c>sid</c>): one sign-in, shared by every token refreshed from it.</summary>
    string? SessionId { get; }

    /// <summary>The user id, for code that runs only behind authentication. Throws for an anonymous request.</summary>
    Guid RequiredUserId => UserId ?? throw new InvalidOperationException("The request has no authenticated user.");
}
