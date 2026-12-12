using BB.Domain;
using Inventory.Domain.Errors;

namespace Inventory.Domain.Warehouses;

/// <summary>Domain errors of the Warehouses aggregate, built from the Inventory catalog (<see cref="InventoryErrorCodes"/>).</summary>
public static class WarehouseErrors
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 200;
    public const int LocationMaxLength = 200;

    public static readonly Error CodeRequired = InventoryErrorCodes.Warehouse.Code.Required.ToError();

    public static readonly Error CodeInvalid = InventoryErrorCodes.Warehouse.Code.Invalid.ToError(("max", CodeMaxLength));

    public static readonly Error NameRequired = InventoryErrorCodes.Warehouse.Name.Required.ToError();

    public static readonly Error NameTooLong = InventoryErrorCodes.Warehouse.Name.TooLong.ToError(("max", NameMaxLength));

    public static readonly Error LocationRequired = InventoryErrorCodes.Warehouse.Location.Required.ToError();

    public static readonly Error LocationTooLong = InventoryErrorCodes.Warehouse.Location.TooLong.ToError(("max", LocationMaxLength));

    public static readonly Error CodeTaken = InventoryErrorCodes.Warehouse.Code.Taken.ToError();

    /// <summary>The warehouse does not exist (the id is not in the message: Constitution 5.4).</summary>
    public static Error NotFound(WarehouseId id) => InventoryErrorCodes.Warehouse.NotFound.ToError();
}
