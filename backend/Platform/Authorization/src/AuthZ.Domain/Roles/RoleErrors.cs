using AuthZ.Domain.Errors;
using AuthZ.Domain.Roles.ValueObjects;
using BB.Domain;

namespace AuthZ.Domain.Roles;

/// <summary>Domain errors of the Roles aggregate, built from the Authorization catalog (<see cref="AuthorizationErrorCodes"/>).</summary>
public static class RoleErrors
{
    public const int DescriptionMaxLength = 500;

    public static readonly Error NameRequired = AuthorizationErrorCodes.Role.Name.Required.ToError();

    public static readonly Error NameTooLong = AuthorizationErrorCodes.Role.Name.TooLong.ToError(("max", RoleName.MaxLength));

    public static readonly Error NameAlreadyUsed = AuthorizationErrorCodes.Role.Name.Taken.ToError();

    public static readonly Error DescriptionTooLong = AuthorizationErrorCodes.Role.Description.TooLong.ToError(("max", DescriptionMaxLength));

    public static readonly Error SystemRoleReadOnly = AuthorizationErrorCodes.Role.SystemReadOnly.ToError();

    /// <summary>The role does not exist (the id is not in the message: Constitution 5.4).</summary>
    public static Error NotFound(RoleId id) => AuthorizationErrorCodes.Role.NotFound.ToError();

    public static Error PermissionUnknown(string code) => AuthorizationErrorCodes.Role.Permission.Unknown.ToError(("code", code));
}
