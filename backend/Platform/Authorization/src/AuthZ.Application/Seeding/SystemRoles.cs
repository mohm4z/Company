using AuthZ.Domain.Roles;

namespace AuthZ.Application.Seeding;

/// <summary>
/// Roles defined in code (docs/plans/AUTH-PLAN.md §7, bootstrapping). They are created and kept in step at every start and
/// cannot be changed or deleted by an admin.
/// </summary>
public static class SystemRoles
{
    /// <summary>
    /// The platform's own administration: users, sessions, catalog, roles, role assignments, and the audit trail (data
    /// changes and security events, docs/plans/AUDIT-PLAN.md §9). No business permission.
    /// </summary>
    public static readonly SystemRoleDefinition PlatformAdministrator = new(
        new RoleId(Guid.Parse("8f6b2f0e-0d1c-4c5e-9a43-5a3c2b7e0001")),
        "Platform Administrator",
        "Manages users, sessions, roles and role assignments, and reads the audit trail. Grants no business permission (Sales, Inventory, ...).",
        [
            "Identity.Users.View",
            "Identity.Users.Manage",
            "Identity.Sessions.Manage",
            "Authorization.Catalog.View",
            "Authorization.Roles.View",
            "Authorization.Roles.Manage",
            "Authorization.UserRoles.Manage",
            "Audit.Records.View",
            "Audit.SecurityEvents.View",
        ]);

    /// <summary>
    /// The root user's role: every permission of every service. Its list is the permission catalog (every permission that
    /// is not deprecated) plus <see cref="PlatformAdministrator"/>'s, kept in step at every start and whenever a service
    /// publishes a manifest, so a permission added by a new service or a new screen reaches it without anyone editing a
    /// role. The seeded administrator (<c>AuthZ:Seed:AdministratorUserName</c>) gets it at registration and again at every
    /// start of Authorization if it was taken away.
    /// </summary>
    public static readonly SystemRoleDefinition SuperAdministrator = new(
        new RoleId(Guid.Parse("8f6b2f0e-0d1c-4c5e-9a43-5a3c2b7e0002")),
        "Super Administrator",
        "Every permission of every service (the root user). New permissions are added automatically as services declare them.",
        PlatformAdministrator.Permissions,
        IncludesWholeCatalog: true);

    public static IReadOnlyList<SystemRoleDefinition> All { get; } = [PlatformAdministrator, SuperAdministrator];

    /// <summary>The system roles the seeded administrator holds.</summary>
    public static IReadOnlyList<SystemRoleDefinition> Bootstrap { get; } = [PlatformAdministrator, SuperAdministrator];
}

/// <summary>A role defined in code.</summary>
/// <param name="IncludesWholeCatalog">The role also holds every active permission of the catalog.</param>
public sealed record SystemRoleDefinition(
    RoleId Id, string Name, string Description, IReadOnlyList<string> Permissions, bool IncludesWholeCatalog = false)
{
    /// <summary>The permissions the role must hold, given the catalog's active codes.</summary>
    public IReadOnlyList<string> PermissionsWith(IEnumerable<string> activeCatalogCodes) =>
        IncludesWholeCatalog
            ? [.. Permissions.Concat(activeCatalogCodes).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
            : Permissions;
}
