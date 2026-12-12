using Platform.Authorization.Client.Manifest;
using Sales.Application.Permissions;

namespace Sales.Api.Permissions;

/// <summary>
/// The permissions manifest of the Sales service: the codes of <see cref="SalesPermissions"/> with their English and
/// Arabic names. Published by <c>Sales.Api</c> only (docs/plans/BACKGROUND-JOBS-PLAN.md D13): the manifest is keyed by service
/// name, so a second publisher (the worker) would overwrite this list. The job permissions are declared here and
/// enforced by <c>Sales.Worker</c>.
/// </summary>
public static class SalesPermissionManifest
{
    public static void Declare(PermissionsRegistry registry) => registry
        .ForService(SalesPermissions.Service)
        .Add(SalesPermissions.CustomersView, "View customers", "عرض العملاء",
            "List and open customers.", "عرض قائمة العملاء وفتح بياناتهم.")
        .Add(SalesPermissions.CustomersManage, "Manage customers", "إدارة العملاء",
            "Create, change and delete customers.", "إنشاء العملاء وتعديلهم وحذفهم.")
        .Add(SalesPermissions.JobsView, "View background jobs", "عرض المهام الخلفية",
            "See Sales' background jobs, their runs and progress.", "عرض المهام الخلفية للمبيعات وتشغيلاتها وتقدّمها.")
        .Add(SalesPermissions.JobsManage, "Manage background jobs", "إدارة المهام الخلفية",
            "Run, schedule, pause, resume, retry and cancel Sales' background jobs.",
            "تشغيل المهام الخلفية للمبيعات وجدولتها وإيقافها مؤقتًا واستئنافها وإعادة محاولتها وإلغاؤها.");
}
