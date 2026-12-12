using BB.Domain;
using Identity.Domain.Errors;

namespace Identity.Domain.Users;

/// <summary>Domain errors of the Users aggregate, built from the Identity catalog (<see cref="IdentityErrorCodes"/>).</summary>
public static class UserErrors
{
    public const int UserNameMinLength = 3;
    public const int UserNameMaxLength = 64;
    public const int EmailMaxLength = 254;
    public const int DisplayNameMaxLength = 200;
    public const int ProviderMaxLength = 100;
    public const int SubjectMaxLength = 400;

    public static readonly Error UserNameRequired = IdentityErrorCodes.User.UserName.Required.ToError();

    public static readonly Error UserNameInvalid = IdentityErrorCodes.User.UserName.Invalid.ToError(
        ("min", UserNameMinLength), ("max", UserNameMaxLength));

    public static readonly Error EmailRequired = IdentityErrorCodes.User.Email.Required.ToError();

    public static readonly Error EmailInvalid = IdentityErrorCodes.User.Email.Invalid.ToError();

    public static readonly Error DisplayNameRequired = IdentityErrorCodes.User.DisplayName.Required.ToError();

    public static readonly Error DisplayNameTooLong = IdentityErrorCodes.User.DisplayName.TooLong.ToError(("max", DisplayNameMaxLength));

    public static readonly Error UserNameTaken = IdentityErrorCodes.User.UserName.Taken.ToError();

    public static readonly Error EmailTaken = IdentityErrorCodes.User.Email.Taken.ToError();

    public static readonly Error NoLocalPassword = IdentityErrorCodes.User.Password.NotLocal.ToError();

    public static readonly Error ExternalLoginInvalid = IdentityErrorCodes.User.ExternalLogin.Invalid.ToError(
        ("providerMax", ProviderMaxLength), ("subjectMax", SubjectMaxLength));

    public static readonly Error ExternalLoginAlreadyLinked = IdentityErrorCodes.User.ExternalLogin.AlreadyLinked.ToError();

    public static Error PasswordTooShort(int min, string field) => IdentityErrorCodes.User.Password.TooShort.ToError(field, ("min", min));

    public static Error PasswordTooLong(int max, string field) => IdentityErrorCodes.User.Password.TooLong.ToError(field, ("max", max));

    public static Error PasswordNeedsUppercase(string field) => IdentityErrorCodes.User.Password.NeedsUppercase.ToError(field);

    public static Error PasswordNeedsLowercase(string field) => IdentityErrorCodes.User.Password.NeedsLowercase.ToError(field);

    public static Error PasswordNeedsDigit(string field) => IdentityErrorCodes.User.Password.NeedsDigit.ToError(field);

    public static Error PasswordNeedsSymbol(string field) => IdentityErrorCodes.User.Password.NeedsSymbol.ToError(field);

    /// <summary>The user does not exist (the id is not in the message: Constitution 5.4).</summary>
    public static Error NotFound(UserId id) => IdentityErrorCodes.User.NotFound.ToError();
}
