using AuthZ.Application.Abstractions;
using AuthZ.Application.DomainEventHandlers;
using AuthZ.Application.Seeding;
using AuthZ.Domain.PermissionCatalog;
using AuthZ.Domain.Roles;
using AuthZ.Domain.Roles.ValueObjects;
using AuthZ.Domain.UserAccess;
using BB.Domain;

namespace AuthZ.Application.Features.Roles.Commands.EnsureSystemRoles;

/// <summary>
/// Handles <see cref="EnsureSystemRolesCommand"/>. System roles are kept exactly as defined in <see cref="SystemRoles"/>
/// (their holders get a new snapshot when that changes). Seed roles are only created: once they exist they belong to the
/// admins. Seeded permissions are not checked against the catalog, because services may not have sent their manifests yet.
/// A system role that includes the whole catalog (<see cref="SystemRoles.SuperAdministrator"/>) gets every active catalog
/// permission known now; later manifests keep it in step (<c>PermissionsManifestReceivedHandler</c>). The seeded
/// administrator gets <see cref="SystemRoles.Bootstrap"/> back if a role was taken away, so the root user always sees
/// everything. Returns the names of the roles created or changed, and of the roles given back.
/// </summary>
public sealed class EnsureSystemRolesCommandHandler(
    IRoleRepository roles,
    IUserAccessRepository users,
    PublishEffectivePermissionsSnapshot snapshots,
    IPermissionCatalogRepository catalogs,
    AuthorizationSeed seed,
    IUnitOfWork unitOfWork,
    IClock clock)
{
    public async Task<Result<IReadOnlyList<string>>> Handle(EnsureSystemRolesCommand command, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var touched = new List<string>();
        var errors = new List<Error>();
        var catalogCodes = await catalogs.GetActiveCodesAsync(cancellationToken);
        var systemRoles = new List<Role>();

        foreach (var definition in SystemRoles.All)
        {
            var permissions = definition.PermissionsWith(catalogCodes);
            var role = await roles.GetByIdAsync(definition.Id, cancellationToken);
            if (role is null)
            {
                var created = Role.CreateSystem(definition.Id, definition.Name, definition.Description, permissions, now);
                errors.AddRange(created.Errors);
                if (created.IsSuccess)
                {
                    roles.Add(created.Value);
                    systemRoles.Add(created.Value);
                    touched.Add(definition.Name);
                }

                continue;
            }

            systemRoles.Add(role);
            var synced = role.SyncSystemDefinition(definition.Name, definition.Description, permissions, now);
            errors.AddRange(synced.Errors);
            if (synced.IsSuccess && synced.Value)
            {
                touched.Add(definition.Name);
                await snapshots.ForUsersAsync(await users.ListByRoleAsync(role.Id, cancellationToken), cancellationToken, [role]);
            }
        }

        foreach (var seedRole in seed.Roles)
        {
            if (await roles.GetByNameAsync(RoleName.Normalize(seedRole.Name), cancellationToken) is not null)
            {
                continue;
            }

            var created = Role.Create(seedRole.Name, seedRole.Description, seedRole.Permissions, now);
            errors.AddRange(created.Errors);
            if (created.IsSuccess)
            {
                roles.Add(created.Value);
                touched.Add(created.Value.Name);
            }
        }

        if (errors.Count > 0)
        {
            return Result.Failure<IReadOnlyList<string>>([.. errors]);
        }

        await GiveBootstrapRolesBackAsync(systemRoles, touched, now, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return touched;
    }

    /// <summary>
    /// The seeded administrator (a local user with <c>AuthZ:Seed:AdministratorUserName</c>, once Identity registered them)
    /// holds every role of <see cref="SystemRoles.Bootstrap"/>: a role missing (taken away, or added in a later version) is
    /// given again, with a new snapshot.
    /// </summary>
    private async Task GiveBootstrapRolesBackAsync(
        IReadOnlyCollection<Role> systemRoles, List<string> touched, DateTime now, CancellationToken cancellationToken)
    {
        var userName = seed.AdministratorUserName.Trim();
        if (userName.Length == 0)
        {
            return;
        }

        var bootstrap = systemRoles.Where(r => SystemRoles.Bootstrap.Any(d => d.Id == r.Id)).ToList();
        foreach (var user in await users.ListByUserNameAsync(userName, cancellationToken))
        {
            if (user.IsExternal || !string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var given = bootstrap.Where(role => user.AssignRole(role.Id, assignedBy: null, now)).ToList();
            if (given.Count > 0)
            {
                touched.AddRange(given.Select(role => $"{role.Name} (given back to {user.UserName})"));
                await snapshots.ForUserAsync(user, cancellationToken, systemRoles);
            }
        }
    }
}
