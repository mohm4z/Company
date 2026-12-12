using AuthZ.Application.Features.Roles.Commands.EnsureSystemRoles;
using AuthZ.Application.Features.UserAccess.Commands.AssignRole;
using AuthZ.Application.Features.UserAccess.Commands.ReconcileSnapshots;
using AuthZ.Application.Features.UserAccess.Commands.RemoveRole;
using AuthZ.Application.Features.UserAccess.Queries.GetUserAccess;
using AuthZ.Application.Seeding;
using AuthZ.Domain.UserAccess;
using BB.Domain;

namespace AuthZ.Application.Tests;

public class UserAccessUseCaseTests
{
    private readonly Fakes _f = new Fakes().WithBusinessCatalog();

    private AssignRoleCommandHandler Assign() => new(_f.Users, _f.Roles, _f.Snapshots, _f.CurrentUser, _f.UnitOfWork, _f.Clock);

    private RemoveRoleCommandHandler Remove() => new(_f.Users, _f.Roles, _f.Snapshots, _f.UnitOfWork);

    private ReconcileSnapshotsCommandHandler Reconcile() => new(_f.Users, _f.Roles, _f.Published, _f.Snapshots, _f.UnitOfWork);

    [Fact]
    public async Task Assigning_a_role_publishes_the_users_new_permissions()
    {
        var role = _f.AddRole("Viewer", "Sales.Customers.View");
        var ahmed = _f.AddUser("ahmed");

        var result = await Assign().Handle(new AssignRoleCommand(ahmed.Id.Value, role.Id.Value), default);

        Assert.True(result.IsSuccess);
        var snapshot = Assert.Single(_f.SnapshotsOf(ahmed.Id.Value));
        Assert.Equal(["Sales.Customers.View"], snapshot.Permissions);
        Assert.Equal(1, snapshot.Version);
        Assert.Equal(ahmed.Id.Value, snapshot.UserId);
        Assert.Equal(_f.CurrentUser.UserId, Assert.Single(result.Value.Roles).AssignedBy);
        Assert.Equal("Viewer", Assert.Single(Assert.Single(result.Value.EffectivePermissions).GrantedBy).Name);
        Assert.Equal(1, _f.UnitOfWork.Saves);
    }

    [Fact]
    public async Task Assigning_a_role_the_user_has_changes_nothing()
    {
        var role = _f.AddRole("Viewer", "Sales.Customers.View");
        var ahmed = _f.AddUser("ahmed", role);

        await Assign().Handle(new AssignRoleCommand(ahmed.Id.Value, role.Id.Value), default);

        Assert.Empty(_f.Outbox.Messages);
        Assert.Equal(0, _f.UnitOfWork.Saves);
    }

    [Fact]
    public async Task Every_change_gets_a_higher_snapshot_version()
    {
        var viewer = _f.AddRole("Viewer", "Sales.Customers.View");
        var manager = _f.AddRole("Manager", "Inventory.Warehouses.Manage");
        var ahmed = _f.AddUser("ahmed");

        await Assign().Handle(new AssignRoleCommand(ahmed.Id.Value, viewer.Id.Value), default);
        await Assign().Handle(new AssignRoleCommand(ahmed.Id.Value, manager.Id.Value), default);
        await Remove().Handle(new RemoveRoleCommand(ahmed.Id.Value, manager.Id.Value), default);

        var snapshots = _f.SnapshotsOf(ahmed.Id.Value);
        Assert.Equal([1L, 2L, 3L], snapshots.Select(s => s.Version));
        Assert.Equal(["Inventory.Warehouses.Manage", "Sales.Customers.View"], snapshots[1].Permissions);
        Assert.Equal(["Sales.Customers.View"], snapshots[2].Permissions);
    }

    [Fact]
    public async Task Unknown_users_and_roles_are_not_found()
    {
        var role = _f.AddRole("Viewer", "Sales.Customers.View");
        var ahmed = _f.AddUser("ahmed");

        var unknownUser = await Assign().Handle(new AssignRoleCommand(Guid.NewGuid(), role.Id.Value), default);
        var unknownRole = await Assign().Handle(new AssignRoleCommand(ahmed.Id.Value, Guid.NewGuid()), default);

        Assert.Equal(ErrorType.NotFound, Assert.Single(unknownUser.Errors).Type);
        Assert.Equal(ErrorType.NotFound, Assert.Single(unknownRole.Errors).Type);
    }

    [Fact]
    public async Task The_last_active_administrator_keeps_the_administrator_role()
    {
        await EnsureSystemRolesAsync();
        var admin = _f.AddUser("admin");
        admin.AssignRole(SystemRoles.PlatformAdministrator.Id, null, Fakes.T0);

        var result = await Remove().Handle(new RemoveRoleCommand(admin.Id.Value, SystemRoles.PlatformAdministrator.Id.Value), default);

        Assert.Equal([UserAccessErrors.LastAdministrator], result.Errors);
        Assert.True(admin.HasRole(SystemRoles.PlatformAdministrator.Id));
    }

    [Fact]
    public async Task An_administrator_can_lose_the_role_while_another_active_one_remains()
    {
        await EnsureSystemRolesAsync();
        var admin = _f.AddUser("admin");
        var second = _f.AddUser("second");
        admin.AssignRole(SystemRoles.PlatformAdministrator.Id, null, Fakes.T0);
        second.AssignRole(SystemRoles.PlatformAdministrator.Id, null, Fakes.T0);

        var result = await Remove().Handle(new RemoveRoleCommand(admin.Id.Value, SystemRoles.PlatformAdministrator.Id.Value), default);

        Assert.True(result.IsSuccess);
        Assert.Empty(Assert.Single(_f.SnapshotsOf(admin.Id.Value)).Permissions);
    }

    [Fact]
    public async Task Another_administrator_who_is_deactivated_does_not_count()
    {
        await EnsureSystemRolesAsync();
        var admin = _f.AddUser("admin");
        var gone = _f.AddUser("gone");
        admin.AssignRole(SystemRoles.PlatformAdministrator.Id, null, Fakes.T0);
        gone.AssignRole(SystemRoles.PlatformAdministrator.Id, null, Fakes.T0);
        gone.Deactivate(Fakes.T0.AddMinutes(1));

        var result = await Remove().Handle(new RemoveRoleCommand(admin.Id.Value, SystemRoles.PlatformAdministrator.Id.Value), default);

        Assert.Equal([UserAccessErrors.LastAdministrator], result.Errors);
    }

    [Fact]
    public async Task A_users_access_lists_each_permission_with_the_roles_granting_it()
    {
        var viewer = _f.AddRole("Viewer", "Sales.Customers.View");
        var both = _f.AddRole("Both", "Sales.Customers.View", "Inventory.Warehouses.View");
        var ahmed = _f.AddUser("ahmed", viewer, both);

        var access = await new GetUserAccessQueryHandler(_f.Users, _f.Roles).Handle(new GetUserAccessQuery(ahmed.Id.Value), default);

        Assert.Equal(["Inventory.Warehouses.View", "Sales.Customers.View"], access.Value.EffectivePermissions.Select(p => p.Code));
        Assert.Equal(["Both", "Viewer"], access.Value.EffectivePermissions[1].GrantedBy.Select(r => r.Name));
    }

    [Fact]
    public async Task Reconcile_republishes_snapshots_missing_or_different_in_kafka()
    {
        var viewer = _f.AddRole("Viewer", "Sales.Customers.View");
        var missing = _f.AddUser("missing", viewer);
        var stale = _f.AddUser("stale", viewer);
        var current = _f.AddUser("current", viewer);
        _f.AddUser("nobody");
        _f.Published.Sets[stale.Id.Value] = new HashSet<string> { "Inventory.Warehouses.Manage" };
        _f.Published.Sets[current.Id.Value] = new HashSet<string> { "Sales.Customers.View" };

        var count = await Reconcile().Handle(new ReconcileSnapshotsCommand(), default);

        Assert.Equal(2, count);
        Assert.Single(_f.SnapshotsOf(missing.Id.Value));
        Assert.Single(_f.SnapshotsOf(stale.Id.Value));
        Assert.Empty(_f.SnapshotsOf(current.Id.Value));
    }

    [Fact]
    public async Task Reconcile_waits_until_the_snapshot_topic_was_read()
    {
        _f.AddUser("missing", _f.AddRole("Viewer", "Sales.Customers.View"));
        _f.Published.IsReady = false;

        Assert.Equal(0, await Reconcile().Handle(new ReconcileSnapshotsCommand(), default));
        Assert.Empty(_f.Outbox.Messages);
    }

    private Task EnsureSystemRolesAsync() =>
        new EnsureSystemRolesCommandHandler(_f.Roles, _f.Users, _f.Snapshots, _f.Catalogs, _f.Seed, _f.UnitOfWork, _f.Clock)
            .Handle(new EnsureSystemRolesCommand(), default);
}
