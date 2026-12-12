using AuthZ.Domain.Errors;
using BB.Domain;

namespace AuthZ.Domain.PermissionCatalog;

/// <summary>
/// Domain errors of the PermissionCatalog aggregate (a service's manifest that cannot be applied), built from the
/// Authorization catalog (<see cref="AuthorizationErrorCodes"/>).
/// </summary>
public static class PermissionCatalogErrors
{
    public const int ServiceMaxLength = 50;
    public const int DisplayNameMaxLength = 200;
    public const int DescriptionMaxLength = 1000;
    public const int VersionMaxLength = 100;

    public static readonly Error ServiceInvalid = AuthorizationErrorCodes.Catalog.Service.Invalid.ToError(("max", ServiceMaxLength));

    public static readonly Error VersionInvalid = AuthorizationErrorCodes.Catalog.Version.Invalid.ToError(("max", VersionMaxLength));

    public static Error CodeInvalid(string code) => AuthorizationErrorCodes.Permission.Code.Invalid.ToError(("code", code));

    public static Error CodeOfOtherService(string code, string service) =>
        AuthorizationErrorCodes.Permission.Code.OfOtherService.ToError(("code", code), ("service", service));

    public static Error CodeDuplicated(string code) => AuthorizationErrorCodes.Permission.Code.Duplicated.ToError(("code", code));

    public static Error DisplayNamesInvalid(string code) =>
        AuthorizationErrorCodes.Permission.DisplayNames.Invalid.ToError(("code", code), ("max", DisplayNameMaxLength));

    public static Error DescriptionTooLong(string code) =>
        AuthorizationErrorCodes.Permission.Description.TooLong.ToError(("code", code), ("max", DescriptionMaxLength));
}
