using System.Security.Cryptography;
using System.Text;
using AuthZ.Contracts.Events;

namespace Platform.Authorization.Client.Manifest;

/// <summary>
/// Where a service declares its permissions (docs/plans/AUTH-PLAN.md §7), with the English and Arabic names the admin console
/// shows. <see cref="ManifestPublisher"/> sends them to Authorization at startup. Declare every code the service checks:
/// <code>
/// services.AddPlatformAuthorization(configuration, permissions => permissions
///     .ForService("Sales")
///     .Add(SalesPermissions.CustomersView, "View customers", "عرض العملاء"));
/// </code>
/// Mistakes (a code of another module, a duplicate, a missing name) throw at startup.
/// </summary>
public sealed class PermissionsRegistry
{
    private readonly List<PermissionDefinition> _permissions = [];

    /// <summary>Module name, e.g. <c>Sales</c>; every code starts with it. Null: the app declares nothing (e.g. Web.Bff).</summary>
    public string? Service { get; private set; }

    public IReadOnlyList<PermissionDefinition> Permissions => _permissions;

    public PermissionsRegistry ForService(string service)
    {
        if (string.IsNullOrWhiteSpace(service) || service.Contains('.', StringComparison.Ordinal))
        {
            throw new ArgumentException("The service name is one word, e.g. Sales.", nameof(service));
        }

        Service = service.Trim();
        return this;
    }

    public PermissionsRegistry Add(string code, string displayNameEn, string displayNameAr, string? descriptionEn = null, string? descriptionAr = null)
    {
        if (Service is null)
        {
            throw new InvalidOperationException("Call ForService(...) before declaring permissions.");
        }

        if (!code.StartsWith(Service + ".", StringComparison.Ordinal) || code.Split('.').Length != 3)
        {
            throw new ArgumentException($"'{code}' must be {Service}.<Resource>.<Action>.", nameof(code));
        }

        if (_permissions.Any(p => p.Code == code))
        {
            throw new ArgumentException($"'{code}' is declared twice.", nameof(code));
        }

        if (string.IsNullOrWhiteSpace(displayNameEn) || string.IsNullOrWhiteSpace(displayNameAr))
        {
            throw new ArgumentException($"'{code}' needs an English and an Arabic display name.", nameof(code));
        }

        _permissions.Add(new PermissionDefinition(code, displayNameEn, displayNameAr, descriptionEn, descriptionAr));
        return this;
    }

    public bool IsDeclared(string code) => _permissions.Any(p => p.Code == code);

    /// <summary>The manifest to publish. Its version is a hash of the content, so an unchanged service sends the same version.</summary>
    public PermissionsManifest BuildManifest(DateTime publishedAtUtc)
    {
        if (Service is null)
        {
            throw new InvalidOperationException("No service declared.");
        }

        var ordered = _permissions.OrderBy(p => p.Code, StringComparer.Ordinal).ToList();
        var content = new StringBuilder(Service);
        foreach (var p in ordered)
        {
            content.Append('\n').Append(p.Code).Append('|').Append(p.DisplayNameEn).Append('|').Append(p.DisplayNameAr)
                .Append('|').Append(p.DescriptionEn).Append('|').Append(p.DescriptionAr);
        }

        var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToString())))[..16];
        return new PermissionsManifest(Service, version, ordered, publishedAtUtc);
    }
}
