using AuthZ.Application.Abstractions;
using AuthZ.Application.DomainEventHandlers;
using AuthZ.Application.Seeding;
using AuthZ.Domain.Roles;
using AuthZ.Domain.Roles.ValueObjects;
using AuthZ.Domain.UserAccess;
using Identity.Contracts.IntegrationEvents;
using UserAccessAggregate = AuthZ.Domain.UserAccess.UserAccess;

namespace AuthZ.Application.IntegrationEventHandlers.Identity;

/// <summary>
/// Keeps the user copy in step with the Identity service (<c>identity.users.v1</c>) and reacts to status changes: a
/// disabled user gets an <b>empty</b> snapshot, an enabled one gets their roles' permissions back. Also bootstraps the
/// first administrator (<see cref="AuthorizationSeed.AdministratorUserName"/>). Does not save: the consumer saves once,
/// with its inbox row.
/// </summary>
public sealed class UserEventsHandler(
    IUserAccessRepository users,
    IRoleRepository roles,
    PublishEffectivePermissionsSnapshot snapshots,
    AuthorizationSeed seed,
    IClock clock)
{
    public const string ExternalSource = "External";

    public async Task HandleAsync(UserRegistered e, CancellationToken cancellationToken)
    {
        var id = new UserId(e.UserId);
        var user = await users.GetByIdAsync(id, cancellationToken);
        if (user is not null)
        {
            user.UpdateProfile(e.UserName, e.Email, e.DisplayName, e.OccurredAtUtc);
            return;
        }

        user = UserAccessAggregate.Register(id, e.UserName, e.Email, e.DisplayName, e.Source == ExternalSource, e.OccurredAtUtc);
        users.Add(user);

        if (IsBootstrapAdministrator(user))
        {
            await GrantBootstrapRolesAsync(user, cancellationToken);
        }
    }

    public async Task HandleAsync(UserUpdated e, CancellationToken cancellationToken)
    {
        var id = new UserId(e.UserId);
        var user = await users.GetByIdAsync(id, cancellationToken);
        if (user is null)
        {
            users.Add(UserAccessAggregate.Register(id, e.UserName, e.Email, e.DisplayName, isExternal: false, e.OccurredAtUtc));
            return;
        }

        user.UpdateProfile(e.UserName, e.Email, e.DisplayName, e.OccurredAtUtc);
    }

    /// <returns>False when the user is unknown (nothing to do: an unknown user has no permissions anywhere).</returns>
    public async Task<bool> HandleAsync(UserDeactivated e, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(new UserId(e.UserId), cancellationToken);
        if (user is null)
        {
            return false;
        }

        if (user.Deactivate(e.OccurredAtUtc))
        {
            await snapshots.ForUserAsync(user, cancellationToken);
        }

        return true;
    }

    /// <returns>False when the user is unknown.</returns>
    public async Task<bool> HandleAsync(UserReactivated e, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(new UserId(e.UserId), cancellationToken);
        if (user is null)
        {
            return false;
        }

        if (user.Reactivate(e.OccurredAtUtc))
        {
            await snapshots.ForUserAsync(user, cancellationToken);
        }

        return true;
    }

    private bool IsBootstrapAdministrator(UserAccessAggregate user) =>
        !user.IsExternal
        && seed.AdministratorUserName.Length > 0
        && string.Equals(user.UserName, seed.AdministratorUserName.Trim(), StringComparison.OrdinalIgnoreCase);

    private async Task GrantBootstrapRolesAsync(UserAccessAggregate user, CancellationToken cancellationToken)
    {
        var granted = new List<Role>();
        foreach (var definition in SystemRoles.Bootstrap)
        {
            if (await roles.GetByIdAsync(definition.Id, cancellationToken) is { } systemRole)
            {
                granted.Add(systemRole);
            }
        }

        foreach (var seedRole in seed.Roles)
        {
            var role = await roles.GetByNameAsync(RoleName.Normalize(seedRole.Name), cancellationToken);
            if (role is not null)
            {
                granted.Add(role);
            }
        }

        var now = clock.UtcNow;
        foreach (var role in granted)
        {
            user.AssignRole(role.Id, assignedBy: null, now);
        }

        if (granted.Count > 0)
        {
            await snapshots.ForUserAsync(user, cancellationToken, granted);
        }
    }
}
