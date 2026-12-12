using AuthZ.Application.Abstractions;
using AuthZ.Application.DomainEventHandlers;
using AuthZ.Application.Seeding;
using AuthZ.Contracts.Events;
using AuthZ.Domain.PermissionCatalog;
using AuthZ.Domain.Roles;
using AuthZ.Domain.UserAccess;
using BB.Domain;
using Catalog = AuthZ.Domain.PermissionCatalog.PermissionCatalog;

namespace AuthZ.Application.IntegrationEventHandlers;

/// <summary>
/// Handles a <see cref="PermissionsManifest"/> published by a service: upserts that service's catalog (docs/plans/AUTH-PLAN.md
/// §7). Snapshots of ordinary roles do not change: they hold the permissions of roles, whatever the catalog says. A system
/// role that includes the whole catalog (<see cref="SystemRoles.SuperAdministrator"/>) is brought in step with the new
/// catalog, and its holders get a new snapshot, so a new permission reaches the root user at once. Does not save: the
/// consumer saves once, with its inbox row.
/// </summary>
public sealed class PermissionsManifestReceivedHandler(
    IPermissionCatalogRepository catalogs,
    IRoleRepository roles,
    IUserAccessRepository users,
    PublishEffectivePermissionsSnapshot snapshots,
    IClock clock)
{
    public async Task<Result<ManifestOutcome>> HandleAsync(PermissionsManifest manifest, CancellationToken cancellationToken)
    {
        var catalog = await catalogs.GetAsync(manifest.Service, cancellationToken);
        var isNew = catalog is null;
        if (catalog is null)
        {
            var created = Catalog.Create(manifest.Service);
            if (created.IsFailure)
            {
                return Result.Failure<ManifestOutcome>([.. created.Errors]);
            }

            catalog = created.Value;
        }

        var declarations = (manifest.Permissions ?? [])
            .Select(p => new PermissionDeclaration(p.Code, p.DisplayNameEn, p.DisplayNameAr, p.DescriptionEn, p.DescriptionAr))
            .ToList();
        var outcome = catalog.ApplyManifest(manifest.Version, manifest.PublishedAtUtc, declarations, clock.UtcNow);
        if (outcome.IsSuccess && isNew)
        {
            catalogs.Add(catalog);
        }

        if (outcome.IsSuccess && outcome.Value == ManifestOutcome.Applied)
        {
            var synced = await SyncWholeCatalogRolesAsync(catalog, cancellationToken);
            if (synced.Count > 0)
            {
                return Result.Failure<ManifestOutcome>([.. synced]);
            }
        }

        return outcome;
    }

    private async Task<IReadOnlyList<Error>> SyncWholeCatalogRolesAsync(Catalog changed, CancellationToken cancellationToken)
    {
        // The changed catalog may not be saved yet (a new service): take it from memory, the others from the store.
        var others = await catalogs.ListAsync(cancellationToken);
        var codes = others
            .Where(c => c.Service != changed.Service)
            .Append(changed)
            .SelectMany(c => c.Permissions)
            .Where(p => !p.IsDeprecated)
            .Select(p => p.Code)
            .ToList();

        var errors = new List<Error>();
        foreach (var definition in SystemRoles.All.Where(d => d.IncludesWholeCatalog))
        {
            // Created by the seeder at start; nothing to keep in step before that.
            var role = await roles.GetByIdAsync(definition.Id, cancellationToken);
            if (role is null)
            {
                continue;
            }

            var synced = role.SyncSystemDefinition(definition.Name, definition.Description, definition.PermissionsWith(codes), clock.UtcNow);
            errors.AddRange(synced.Errors);
            if (synced.IsSuccess && synced.Value)
            {
                await snapshots.ForUsersAsync(await users.ListByRoleAsync(role.Id, cancellationToken), cancellationToken, [role]);
            }
        }

        return errors;
    }
}
