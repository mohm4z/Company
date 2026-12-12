namespace AuthZ.Contracts.Events;

/// <summary>
/// Integration event: the permissions a service declares (docs/plans/AUTH-PLAN.md §7). Published at every start of the service.
/// Authorization adds new permissions to its catalog, updates the names of known ones, and marks the ones that are no
/// longer listed as deprecated (never deletes them).
/// </summary>
/// <param name="Service">Module name, e.g. <c>Sales</c>. Every code in <paramref name="Permissions"/> starts with it.</param>
/// <param name="Version">Content hash of the list: the same declarations give the same version.</param>
/// <param name="Permissions">The complete list. A permission left out is deprecated.</param>
/// <param name="PublishedAtUtc">Older manifests than the last one applied for the service are ignored.</param>
public sealed record PermissionsManifest(
    string Service, string Version, IReadOnlyList<PermissionDefinition> Permissions, DateTime PublishedAtUtc);
