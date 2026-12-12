using AuthZ.Domain.Roles;

namespace AuthZ.Domain.Services;

/// <summary>
/// Domain service: a user's effective permissions = the union of the permissions of all their roles (decision D7).
/// A disabled user has none, whatever their roles (docs/plans/AUTH-PLAN.md §6.4).
/// </summary>
public static class EffectivePermissionsCalculator
{
    /// <summary>The codes, ordered and without duplicates.</summary>
    /// <param name="roles">At least the user's roles; other roles are ignored.</param>
    public static IReadOnlyList<string> Calculate(UserAccess.UserAccess user, IEnumerable<Role> roles) =>
        [.. CalculateWithSources(user, roles).Keys];

    /// <summary>Every effective permission with the roles it comes from (for the read-only "user permissions" view).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Role>> CalculateWithSources(UserAccess.UserAccess user, IEnumerable<Role> roles)
    {
        var result = new SortedDictionary<string, IReadOnlyList<Role>>(StringComparer.Ordinal);
        if (!user.IsActive)
        {
            return result;
        }

        var held = user.RoleIds.ToHashSet();
        foreach (var group in roles
            .Where(r => held.Contains(r.Id))
            .DistinctBy(r => r.Id)
            .SelectMany(r => r.Permissions.Select(code => (Code: code, Role: r)))
            .GroupBy(x => x.Code, StringComparer.Ordinal))
        {
            result[group.Key] = [.. group.Select(x => x.Role).OrderBy(r => r.Name, StringComparer.Ordinal)];
        }

        return result;
    }
}
