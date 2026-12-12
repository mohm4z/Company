namespace Sales.Application.Permissions;

/// <summary>
/// Permission codes of the Sales service (<c>Module.Resource.Action</c>), same strings as the frontend
/// (<c>frontend/src/modules/sales/permissions.ts</c>). Both hosts enforce them: <c>Sales.Api</c> on its endpoints and
/// <c>Sales.Worker</c> on the job management endpoints. Only <c>Sales.Api</c> publishes the manifest with their names
/// (<c>SalesPermissionManifest</c>, docs/plans/BACKGROUND-JOBS-PLAN.md D13).
/// </summary>
public static class SalesPermissions
{
    public const string Service = "Sales";

    public const string CustomersView = "Sales.Customers.View";
    public const string CustomersManage = "Sales.Customers.Manage";

    /// <summary>See Sales' background jobs, their runs and progress (docs/plans/BACKGROUND-JOBS-PLAN.md §11).</summary>
    public const string JobsView = "Sales.Jobs.View";

    /// <summary>Run, schedule, pause, resume, retry and cancel Sales' background jobs.</summary>
    public const string JobsManage = "Sales.Jobs.Manage";
}
