using System.Text.RegularExpressions;
using BB.Domain;
using Sales.Domain.Shared.ValueObjects;
using Sales.Domain.Warehouses;

namespace Sales.Domain.Customers;

/// <summary>Aggregate Root of the Customers aggregate. Orders reference a customer by <see cref="CustomerId"/>.</summary>
public sealed partial class Customer : AggregateRoot<CustomerId>, IVersioned
{
    private Customer(CustomerId id, string name, Email email, string phone, WarehouseId? defaultWarehouseId, DateTime createdAtUtc)
        : base(id)
    {
        Name = name;
        Email = email;
        Phone = phone;
        DefaultWarehouseId = defaultWarehouseId;
        CreatedAtUtc = createdAtUtc;
    }

    public string Name { get; private set; }

    public Email Email { get; private set; }

    public string Phone { get; private set; }

    /// <summary>Warehouse this customer's orders ship from by default (optional). One of Sales' warehouse copies.</summary>
    public WarehouseId? DefaultWarehouseId { get; private set; }

    public DateTime CreatedAtUtc { get; private init; }

    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>Optional tax number, upper case (docs/plans/INTEGRATION-PLAN.md §16 flow 1). Set through <see cref="SetTaxNumber"/>.</summary>
    public string? TaxNumber { get; private set; }

    /// <summary>Null when there is no tax number.</summary>
    public TaxNumberStatus? TaxNumberStatus { get; private set; }

    /// <summary>The legal name the registry gave when it verified the tax number.</summary>
    public string? VerifiedLegalName { get; private set; }

    public DateTime? TaxNumberVerifiedAtUtc { get; private set; }

    /// <summary>The partner CRM's id of this customer, once Integration upserted it there (docs/plans/INTEGRATION-PLAN.md §16 flow 2).</summary>
    public string? CrmCustomerId { get; private set; }

    /// <summary>Optimistic-concurrency version (round-2 B-01): 1 when created, +1 with every change a user makes.</summary>
    public long Version { get; private set; } = 1;

    /// <param name="defaultWarehouseId">Must be an active warehouse; the use case checks that (it needs the repository).</param>
    public static Result<Customer> Create(string? name, string? email, string? phone, WarehouseId? defaultWarehouseId, DateTime nowUtc)
    {
        var validated = Validate(name, email, phone);
        if (validated.IsFailure)
        {
            return Result.Failure<Customer>([.. validated.Errors]);
        }

        var (validName, validEmail, validPhone) = validated.Value;
        return new Customer(CustomerId.New(), validName, validEmail, validPhone, defaultWarehouseId, nowUtc);
    }

    public Result Update(string? name, string? email, string? phone, WarehouseId? defaultWarehouseId, DateTime nowUtc)
    {
        var validated = Validate(name, email, phone);
        if (validated.IsFailure)
        {
            return Result.Failure([.. validated.Errors]);
        }

        (Name, Email, Phone) = validated.Value;
        DefaultWarehouseId = defaultWarehouseId;
        UpdatedAtUtc = nowUtc;
        Version++;
        return Result.Success();
    }

    /// <summary>
    /// The tax number as stored: trimmed, upper case, 3-30 letters, digits or '-'; null when none is given.
    /// </summary>
    public static Result<string?> NormalizeTaxNumber(string? taxNumber)
    {
        var trimmed = taxNumber?.Trim().ToUpperInvariant() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return Result.Success<string?>(null);
        }

        return TaxNumberPattern().IsMatch(trimmed) ? Result.Success<string?>(trimmed) : Result.Failure<string?>(CustomerErrors.TaxNumberInvalid);
    }

    /// <summary>True when <paramref name="normalizedTaxNumber"/> (from <see cref="NormalizeTaxNumber"/>) differs from the stored one.</summary>
    public bool TaxNumberChangesTo(string? normalizedTaxNumber) => !string.Equals(TaxNumber, normalizedTaxNumber, StringComparison.Ordinal);

    /// <summary>
    /// Sets, replaces or (with null) removes the tax number. <paramref name="verifiedLegalName"/> is the registry's answer
    /// when it verified the number; <paramref name="verified"/> false stores it <see cref="Customers.TaxNumberStatus.Unverified"/>
    /// (verification Off). The use case decides whether a check was needed; the version is bumped by <see cref="Update"/>.
    /// </summary>
    public void SetTaxNumber(string? normalizedTaxNumber, bool verified, string? verifiedLegalName, DateTime nowUtc)
    {
        TaxNumber = normalizedTaxNumber;
        if (normalizedTaxNumber is null)
        {
            TaxNumberStatus = null;
            VerifiedLegalName = null;
            TaxNumberVerifiedAtUtc = null;
            return;
        }

        TaxNumberStatus = verified ? Customers.TaxNumberStatus.Verified : Customers.TaxNumberStatus.Unverified;
        VerifiedLegalName = verified ? Truncate(verifiedLegalName, CustomerErrors.LegalNameMaxLength) : null;
        TaxNumberVerifiedAtUtc = verified ? nowUtc : null;
    }

    /// <summary>
    /// The registry revoked the customer's tax number (an inbound partner event, docs/plans/INTEGRATION-PLAN.md §16 flow 3): the
    /// status becomes <see cref="Customers.TaxNumberStatus.Revoked"/>; number and legal name stay for the record. Not a
    /// user change: <see cref="Version"/> stays. Changing the tax number later verifies the new one as usual.
    /// </summary>
    /// <returns>True when the status changed (false: no tax number, or already revoked).</returns>
    public bool RevokeTaxNumber()
    {
        if (TaxNumber is null || TaxNumberStatus == Customers.TaxNumberStatus.Revoked)
        {
            return false;
        }

        TaxNumberStatus = Customers.TaxNumberStatus.Revoked;
        return true;
    }

    /// <summary>
    /// Stores the CRM id from an async <c>crm.upsert-customer</c> result. Not a user change: <see cref="Version"/> stays, so a
    /// form opened before it can still be saved.
    /// </summary>
    /// <returns>True when the id changed.</returns>
    public bool LinkCrm(string crmCustomerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(crmCustomerId);
        var id = Truncate(crmCustomerId.Trim(), CustomerErrors.CrmCustomerIdMaxLength)!;
        if (string.Equals(CrmCustomerId, id, StringComparison.Ordinal))
        {
            return false;
        }

        CrmCustomerId = id;
        return true;
    }

    private static string? Truncate(string? value, int max) => value is { Length: > 0 } && value.Length > max ? value[..max] : value;

    private static Result<(string Name, Email Email, string Phone)> Validate(string? name, string? email, string? phone)
    {
        var errors = new List<Error>();

        var trimmedName = name?.Trim() ?? string.Empty;
        if (trimmedName.Length == 0)
        {
            errors.Add(CustomerErrors.NameRequired);
        }
        else if (trimmedName.Length > CustomerErrors.NameMaxLength)
        {
            errors.Add(CustomerErrors.NameTooLong);
        }

        var emailResult = Email.Create(email);
        errors.AddRange(emailResult.Errors);

        var trimmedPhone = phone?.Trim() ?? string.Empty;
        if (trimmedPhone.Length == 0)
        {
            errors.Add(CustomerErrors.PhoneRequired);
        }
        else if (trimmedPhone.Length > CustomerErrors.PhoneMaxLength || !PhonePattern().IsMatch(trimmedPhone))
        {
            errors.Add(CustomerErrors.PhoneInvalid);
        }

        return errors.Count > 0
            ? Result.Failure<(string, Email, string)>([.. errors])
            : Result.Success((trimmedName, emailResult.Value, trimmedPhone));
    }

    [GeneratedRegex(@"^\+?[0-9 ()\-]{5,}$")]
    private static partial Regex PhonePattern();

    [GeneratedRegex("^[A-Z0-9-]{3,30}$")]
    private static partial Regex TaxNumberPattern();

#pragma warning disable CS8618 // Used by EF Core only.
    private Customer()
        : base(default)
    {
    }
#pragma warning restore CS8618
}
