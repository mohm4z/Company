using System.Security.Claims;
using Integration.Application.Features.Access;
using Integration.Application.Features.Connections;
using Integration.Application.Permissions;
using Platform.Authorization.Client.Enforcement;
using Platform.Authorization.Client.Manifest;

namespace Integration.Api.Permissions;

/// <summary>
/// Permission codes of the Integration service (docs/plans/INTEGRATION-PLAN.md §14), same strings as the frontend. Declared
/// here only: Integration.Worker and Integration.Gateway never publish a manifest. Codes follow the platform's
/// <c>Module.Resource.Action</c> form: the plan's View, ViewPayloads, Manage, ManageSecrets and Replay are the five
/// below.
/// </summary>
public static class IntegrationPermissions
{
    public const string Service = "Integration";

    /// <summary>Plan: <c>Integration.View</c>.</summary>
    public const string View = "Integration.Connections.View";

    /// <summary>Plan: <c>Integration.ViewPayloads</c>.</summary>
    public const string ViewPayloads = "Integration.Payloads.View";

    /// <summary>Plan: <c>Integration.Manage</c>.</summary>
    public const string Manage = "Integration.Connections.Manage";

    /// <summary>Plan: <c>Integration.ManageSecrets</c>.</summary>
    public const string ManageSecrets = "Integration.Secrets.Manage";

    /// <summary>Plan: <c>Integration.Replay</c>.</summary>
    public const string Replay = "Integration.Messages.Replay";

    /// <summary>The manifest of this service: codes with their English and Arabic names.</summary>
    public static void Declare(PermissionsRegistry registry) => registry
        .ForService(Service)
        .Add(View, "View integrations", "عرض التكاملات",
            "See connections, bindings, the calls log (without bodies), async requests, inbound messages and partners.",
            "عرض الاتصالات والربط وسجل الاستدعاءات (بدون المحتوى) والطلبات غير المتزامنة والرسائل الواردة والشركاء.")
        .Add(ViewPayloads, "View integration payloads", "عرض محتوى رسائل التكامل",
            "See the masked request and response bodies in the calls log.",
            "عرض محتوى الطلبات والردود بعد إخفاء البيانات الحساسة في سجل الاستدعاءات.")
        .Add(Manage, "Manage integrations", "إدارة التكاملات",
            "Change settings and policies, enable or disable and test connections, bind capabilities, manage partners.",
            "تعديل الإعدادات والسياسات، وتفعيل الاتصالات أو تعطيلها واختبارها، وربط القدرات، وإدارة الشركاء.")
        .Add(ManageSecrets, "Manage integration secrets", "إدارة أسرار التكامل",
            "Set or replace connection secrets, re-encrypt secrets, create and revoke partner keys. Secrets can never be read back.",
            "تعيين أسرار الاتصالات أو استبدالها وإعادة تشفيرها، وإنشاء مفاتيح الشركاء وإلغاؤها. لا يمكن قراءة الأسرار بعد حفظها.")
        .Add(Replay, "Replay integration messages", "إعادة تشغيل رسائل التكامل",
            "Replay or cancel async requests and replay inbound messages.",
            "إعادة تشغيل الطلبات غير المتزامنة أو إلغاؤها، وإعادة معالجة الرسائل الواردة.")
        // Integration.Worker's background jobs (phase I9; the worker enforces them, only this API declares them).
        .Add(IntegrationJobPermissions.JobsView, "View integration jobs", "عرض مهام التكامل",
            "See Integration's background jobs (the purges of the calls log and history), their runs and details.",
            "عرض المهام الخلفية للتكامل (حذف سجل الاستدعاءات والسجل القديم) وتشغيلاتها وتفاصيلها.")
        .Add(IntegrationJobPermissions.JobsManage, "Manage integration jobs", "إدارة مهام التكامل",
            "Run Integration's background jobs now or later, pause and resume them, retry and cancel runs.",
            "تشغيل المهام الخلفية للتكامل الآن أو لاحقًا، وإيقافها مؤقتًا واستئنافها، وإعادة محاولة التشغيلات وإلغاؤها.");

    /// <summary>What <paramref name="user"/> may do anywhere in the management API, for the DTOs' <c>actions</c>.</summary>
    public static IntegrationAccess IntegrationAccessOf(IPermissionChecker checker, ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(checker);
        var granted = checker.GetPermissions(user);
        return new IntegrationAccess(granted.Contains(Manage), granted.Contains(ManageSecrets), granted.Contains(Replay), granted.Contains(ViewPayloads));
    }

    /// <summary>What <paramref name="user"/> may do on a connection, for the DTO's <c>actions</c>.</summary>
    public static ConnectionAccess AccessOf(IPermissionChecker checker, ClaimsPrincipal user)
    {
        var granted = checker.GetPermissions(user);
        return new ConnectionAccess(granted.Contains(Manage), granted.Contains(ManageSecrets));
    }
}
