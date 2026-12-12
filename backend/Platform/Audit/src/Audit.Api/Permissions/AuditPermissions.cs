using System.Security.Claims;
using Audit.Application.Features.AuditRecords;
using Platform.Authorization.Client.Enforcement;
using Platform.Authorization.Client.Manifest;

namespace Audit.Api.Permissions;

/// <summary>
/// Permission codes declared by the Audit service (docs/plans/AUDIT-PLAN.md §9), same strings as the frontend. Each endpoint
/// needs one of the two; what it returns is then limited to the categories the caller holds (<see cref="AccessOf"/>).
/// </summary>
public static class AuditPermissions
{
    public const string Service = "Audit";

    public const string RecordsView = "Audit.Records.View";
    public const string SecurityEventsView = "Audit.SecurityEvents.View";

    /// <summary>The manifest of this service: codes with their English and Arabic names.</summary>
    public static void Declare(PermissionsRegistry registry) => registry
        .ForService(Service)
        .Add(RecordsView, "View the audit log", "عرض سجل التدقيق",
            "See who created, changed or deleted records in every service, with old and new values.",
            "عرض من أنشأ السجلات أو عدّلها أو حذفها في كل الخدمات، مع القيم القديمة والجديدة.")
        .Add(SecurityEventsView, "View security events", "عرض الأحداث الأمنية",
            "See sign-ins, failed sign-ins, lockouts, password changes and ended sessions.",
            "عرض تسجيلات الدخول والمحاولات الفاشلة وقفل الحسابات وتغيير كلمات المرور وإنهاء الجلسات.");

    /// <summary>The categories <paramref name="user"/> may see, from their effective permissions.</summary>
    public static AuditAccess AccessOf(IPermissionChecker checker, ClaimsPrincipal user)
    {
        var granted = checker.GetPermissions(user);
        return new AuditAccess(granted.Contains(RecordsView), granted.Contains(SecurityEventsView));
    }
}
