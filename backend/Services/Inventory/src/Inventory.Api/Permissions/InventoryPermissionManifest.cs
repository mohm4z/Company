using Inventory.Application.Permissions;
using Platform.Authorization.Client.Manifest;

namespace Inventory.Api.Permissions;

/// <summary>
/// The permissions manifest of the Inventory service: the codes of <see cref="InventoryPermissions"/> with their
/// English and Arabic names. Published by <c>Inventory.Api</c> only (docs/plans/BACKGROUND-JOBS-PLAN.md D13): the manifest is
/// keyed by service name, so a second publisher (the worker) would overwrite this list. The job permissions are declared
/// here and enforced by <c>Inventory.Worker</c>.
/// </summary>
public static class InventoryPermissionManifest
{
    public static void Declare(PermissionsRegistry registry) => registry
        .ForService(InventoryPermissions.Service)
        .Add(InventoryPermissions.WarehousesView, "View warehouses", "عرض المستودعات",
            "List and open warehouses.", "عرض قائمة المستودعات وفتح بياناتها.")
        .Add(InventoryPermissions.WarehousesManage, "Manage warehouses", "إدارة المستودعات",
            "Create, change and delete warehouses, and republish their events.",
            "إنشاء المستودعات وتعديلها وحذفها، وإعادة نشر أحداثها.")
        .Add(InventoryPermissions.JobsView, "View background jobs", "عرض المهام الخلفية",
            "See Inventory's background jobs, their runs and progress.", "عرض المهام الخلفية للمخزون وتشغيلاتها وتقدّمها.")
        .Add(InventoryPermissions.JobsManage, "Manage background jobs", "إدارة المهام الخلفية",
            "Run, schedule, pause, resume, retry and cancel Inventory's background jobs.",
            "تشغيل المهام الخلفية للمخزون وجدولتها وإيقافها مؤقتًا واستئنافها وإعادة محاولتها وإلغاؤها.");
}
