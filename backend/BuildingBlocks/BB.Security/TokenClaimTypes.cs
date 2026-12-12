namespace BB.Security;

/// <summary>
/// Claim names of our access token (docs/plans/AUTH-PLAN.md §5), kept as the JWT names (no mapping to the long
/// <c>http://schemas.xmlsoap.org/...</c> names).
/// </summary>
public static class TokenClaimTypes
{
    public const string Subject = "sub";
    public const string Name = "name";
    public const string Email = "email";
    public const string PreferredUserName = "preferred_username";
    public const string SessionId = "sid";
    public const string AuthenticationMethod = "amr";
    public const string IdentityProvider = "idp";
}
