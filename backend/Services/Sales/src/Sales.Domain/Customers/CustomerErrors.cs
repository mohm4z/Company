using BB.Domain;

namespace Sales.Domain.Customers;

/// <summary>Domain errors of the Customers aggregate.</summary>
public static class CustomerErrors
{
    public const int NameMaxLength = 200;
    public const int PhoneMaxLength = 30;
    public const int TaxNumberMaxLength = 30;
    public const int LegalNameMaxLength = 300;

    public const int CrmCustomerIdMaxLength = 100;

    public static readonly Error NameRequired = Error.Validation("Customer.Name.Required", "Name is required.", "Name");

    public static readonly Error NameTooLong = Error.Validation("Customer.Name.TooLong", $"Name must be at most {NameMaxLength} characters.", "Name");

    public static readonly Error PhoneRequired = Error.Validation("Customer.Phone.Required", "Phone is required.", "Phone");

    public static readonly Error PhoneInvalid = Error.Validation("Customer.Phone.Invalid", "Phone may contain only digits, spaces, '+', '-' and parentheses.", "Phone");

    public static readonly Error DefaultWarehouseUnknown = Error.Validation(
        "Customer.DefaultWarehouse.Unknown", "Pick a warehouse from the list (it may have been deleted in Inventory).", "DefaultWarehouseId");

    public static readonly Error EmailTaken = Error.Conflict("Customer.Email.Taken", "Another customer already uses this email.", "Email");

    public static readonly Error TaxNumberInvalid = Error.Validation(
        "Customer.TaxNumber.Invalid", "Tax number: 3-30 letters, digits or '-'.", "TaxNumber");

    /// <summary>The tax registry does not know the number (or refused it): 422, nothing saved.</summary>
    public static readonly Error TaxNumberRejected = Error.Unprocessable(
        "Customer.TaxNumber.Rejected", "The tax registry does not know this tax number. Check it and try again.", "TaxNumber");

    /// <summary>The registry could not be asked (Integration, the connection or the registry down): 503, nothing saved.</summary>
    public static Error TaxNumberVerificationUnavailable(string? errorId) => Error.Unavailable(
        "Customer.TaxNumber.VerificationUnavailable", "Tax number verification is unavailable. Nothing was saved; try again later.", errorId);

    /// <summary>The registry did not answer in time: 503, nothing saved.</summary>
    public static Error TaxNumberVerificationTimedOut(string? errorId) => Error.Unavailable(
        "Customer.TaxNumber.VerificationTimedOut", "The tax registry did not answer in time. Nothing was saved; try again later.", errorId);

    public static Error NotFound(CustomerId id) => Error.NotFound("Customer.NotFound", $"Customer '{id}' was not found.");
}
