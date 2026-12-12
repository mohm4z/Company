using BB.Domain;
using Sales.Domain.Errors;

namespace Sales.Domain.Customers;

/// <summary>Domain errors of the Customers aggregate, built from the Sales catalog (<see cref="SalesErrorCodes"/>).</summary>
public static class CustomerErrors
{
    public const int NameMaxLength = 200;
    public const int PhoneMaxLength = 30;
    public const int TaxNumberMaxLength = 30;
    public const int LegalNameMaxLength = 300;

    public const int CrmCustomerIdMaxLength = 100;

    public static readonly Error NameRequired = SalesErrorCodes.Customer.Name.Required.ToError();

    public static readonly Error NameTooLong = SalesErrorCodes.Customer.Name.TooLong.ToError(("max", NameMaxLength));

    public static readonly Error PhoneRequired = SalesErrorCodes.Customer.Phone.Required.ToError();

    public static readonly Error PhoneInvalid = SalesErrorCodes.Customer.Phone.Invalid.ToError();

    public static readonly Error DefaultWarehouseUnknown = SalesErrorCodes.Customer.DefaultWarehouse.Unknown.ToError();

    public static readonly Error EmailTaken = SalesErrorCodes.Customer.Email.Taken.ToError();

    public static readonly Error TaxNumberInvalid = SalesErrorCodes.Customer.TaxNumber.Invalid.ToError();

    /// <summary>The tax registry does not know the number (or refused it): 422, nothing saved.</summary>
    public static readonly Error TaxNumberRejected = SalesErrorCodes.Customer.TaxNumber.Rejected.ToError();

    /// <summary>The registry could not be asked (Integration, the connection or the registry down): 503, nothing saved.</summary>
    public static Error TaxNumberVerificationUnavailable(string? errorId) =>
        SalesErrorCodes.Customer.TaxNumber.VerificationUnavailable.ToError() with { ErrorId = errorId };

    /// <summary>The registry did not answer in time: 503, nothing saved.</summary>
    public static Error TaxNumberVerificationTimedOut(string? errorId) =>
        SalesErrorCodes.Customer.TaxNumber.VerificationTimedOut.ToError() with { ErrorId = errorId };

    /// <summary>The customer does not exist (the id is not in the message: Constitution 5.4).</summary>
    public static Error NotFound(CustomerId id) => SalesErrorCodes.Customer.NotFound.ToError();
}
