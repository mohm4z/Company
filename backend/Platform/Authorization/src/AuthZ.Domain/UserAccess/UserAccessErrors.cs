using AuthZ.Domain.Errors;
using BB.Domain;

namespace AuthZ.Domain.UserAccess;

/// <summary>Domain errors of the UserAccess aggregate, built from the Authorization catalog (<see cref="AuthorizationErrorCodes"/>).</summary>
public static class UserAccessErrors
{
    public const int UserNameMaxLength = 100;
    public const int EmailMaxLength = 254;
    public const int DisplayNameMaxLength = 200;

    /// <summary>The user has not arrived from Identity yet (the id is not in the message: Constitution 5.4).</summary>
    public static Error NotFound(UserId id) => AuthorizationErrorCodes.User.NotFound.ToError();

    public static readonly Error LastAdministrator = AuthorizationErrorCodes.User.LastAdministrator.ToError();
}
