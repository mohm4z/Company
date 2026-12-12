using System.Text.RegularExpressions;
using AuthZ.Domain.PermissionCatalog.ValueObjects;
using BB.Domain;

namespace AuthZ.Domain.PermissionCatalog;

/// <summary>
/// Aggregate Root: the permissions one service declared (its <see cref="Entity{TId}.Id"/> is the service name, e.g.
/// <c>Sales</c>). Filled only from the service's manifests (docs/plans/AUTH-PLAN.md §7): admins read it, they never edit it.
/// </summary>
public sealed partial class PermissionCatalog : AggregateRoot<string>
{
    private readonly List<Permission> _permissions = [];

    private PermissionCatalog(string service)
        : base(service)
    {
    }

    public string Service => Id;

    public IReadOnlyCollection<Permission> Permissions => _permissions.AsReadOnly();

    /// <summary>Version of the last manifest applied.</summary>
    public string ManifestVersion { get; private set; } = string.Empty;

    /// <summary>When the service published the last manifest applied (older ones are ignored).</summary>
    public DateTime ManifestPublishedAtUtc { get; private set; }

    /// <summary>When Authorization last received a manifest of this service (also for an unchanged one).</summary>
    public DateTime LastManifestReceivedAtUtc { get; private set; }

    public static Result<PermissionCatalog> Create(string? service)
    {
        var name = service?.Trim() ?? string.Empty;
        return name.Length is > 0 and <= PermissionCatalogErrors.ServiceMaxLength && ServicePattern().IsMatch(name)
            ? new PermissionCatalog(name)
            : PermissionCatalogErrors.ServiceInvalid;
    }

    /// <summary>
    /// Applies a manifest: new permissions are added, listed ones get the declared names (and lose a deprecation),
    /// permissions the manifest no longer lists are deprecated. Nothing is applied when the manifest is invalid.
    /// </summary>
    public Result<ManifestOutcome> ApplyManifest(
        string? version, DateTime publishedAtUtc, IReadOnlyCollection<PermissionDeclaration> declarations, DateTime nowUtc)
    {
        if (publishedAtUtc < ManifestPublishedAtUtc)
        {
            return ManifestOutcome.Stale;
        }

        version = version?.Trim() ?? string.Empty;
        if (version.Length is 0 or > PermissionCatalogErrors.VersionMaxLength)
        {
            return Result.Failure<ManifestOutcome>(PermissionCatalogErrors.VersionInvalid);
        }

        var errors = Validate(declarations);
        if (errors.Count > 0)
        {
            return Result.Failure<ManifestOutcome>([.. errors]);
        }

        LastManifestReceivedAtUtc = nowUtc;
        var unchanged = version == ManifestVersion && _permissions.Count(p => !p.IsDeprecated) == declarations.Count;
        ManifestPublishedAtUtc = publishedAtUtc;
        if (unchanged)
        {
            return ManifestOutcome.Unchanged;
        }

        ManifestVersion = version;
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            var code = declaration.Code.Trim();
            listed.Add(code);
            var existing = _permissions.FirstOrDefault(p => p.Code == code);
            if (existing is null)
            {
                _permissions.Add(new Permission(code, declaration, version));
            }
            else
            {
                existing.Update(declaration, version);
            }
        }

        foreach (var permission in _permissions.Where(p => !listed.Contains(p.Code)))
        {
            permission.Deprecate(nowUtc);
        }

        return ManifestOutcome.Applied;
    }

    private List<Error> Validate(IReadOnlyCollection<PermissionDeclaration> declarations)
    {
        var errors = new List<Error>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            var code = PermissionCode.Create(declaration.Code);
            if (code.IsFailure)
            {
                errors.AddRange(code.Errors);
                continue;
            }

            var value = code.Value.Value;
            if (code.Value.Module != Service)
            {
                errors.Add(PermissionCatalogErrors.CodeOfOtherService(value, Service));
            }

            if (!seen.Add(value))
            {
                errors.Add(PermissionCatalogErrors.CodeDuplicated(value));
            }

            if (!IsName(declaration.DisplayNameEn) || !IsName(declaration.DisplayNameAr))
            {
                errors.Add(PermissionCatalogErrors.DisplayNamesInvalid(value));
            }

            if ((declaration.DescriptionEn?.Trim().Length ?? 0) > PermissionCatalogErrors.DescriptionMaxLength
                || (declaration.DescriptionAr?.Trim().Length ?? 0) > PermissionCatalogErrors.DescriptionMaxLength)
            {
                errors.Add(PermissionCatalogErrors.DescriptionTooLong(value));
            }
        }

        return errors;
    }

    private static bool IsName(string? name) =>
        name?.Trim().Length is > 0 and <= PermissionCatalogErrors.DisplayNameMaxLength;

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex ServicePattern();

#pragma warning disable CS8618 // Used by EF Core only.
    private PermissionCatalog()
        : base(default!)
    {
    }
#pragma warning restore CS8618
}

/// <summary>What <see cref="PermissionCatalog.ApplyManifest"/> did.</summary>
public enum ManifestOutcome
{
    /// <summary>The catalog changed (added, renamed or deprecated permissions).</summary>
    Applied,

    /// <summary>Same version as the last one: only the receive time moved.</summary>
    Unchanged,

    /// <summary>Older than the manifest already applied: ignored.</summary>
    Stale,
}
