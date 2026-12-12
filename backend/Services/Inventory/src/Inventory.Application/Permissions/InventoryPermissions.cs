namespace Inventory.Application.Permissions;

/// <summary>
/// Permission codes of the Inventory service (<c>Module.Resource.Action</c>), same strings as the frontend
/// (<c>frontend/src/modules/inventory/permissions.ts</c>). Both hosts enforce them: <c>Inventory.Api</c> on its
/// endpoints and <c>Inventory.Worker</c> on the job management endpoints. Only <c>Inventory.Api</c> publishes the
/// manifest with their names (<c>InventoryPermissionManifest</c>, docs/plans/BACKGROUND-JOBS-PLAN.md D13).
/// </summary>
public static class InventoryPermissions
{
    public const string Service = "Inventory";

    public const string WarehousesView = "Inventory.Warehouses.View";
    public const string WarehousesManage = "Inventory.Warehouses.Manage";

    /// <summary>See Inventory's background jobs, their runs and progress (docs/plans/BACKGROUND-JOBS-PLAN.md §11).</summary>
    public const string JobsView = "Inventory.Jobs.View";

    /// <summary>Run, schedule, pause, resume, retry and cancel Inventory's background jobs.</summary>
    public const string JobsManage = "Inventory.Jobs.Manage";
}
