using AuthZ.Application.Features.Roles.Commands.EnsureSystemRoles;
using AuthZ.Application.IntegrationEventHandlers;
using AuthZ.Application.IntegrationEventHandlers.Identity;
using AuthZ.Application.Seeding;
using AuthZ.Contracts.Events;
using AuthZ.Domain.PermissionCatalog;
using AuthZ.Domain.UserAccess;
using Identity.Contracts.IntegrationEvents;

namespace AuthZ.Application.Tests;

public class IntegrationEventTests
{
    private readonly Fakes _f = new Fakes().WithBusinessCatalog();

    private UserEventsHandler Users() => new(_f.Users, _f.Roles, _f.Snapshots, _f.Seed, _f.Clock);

    private PermissionsManifestReceivedHandler Manifests() => new(_f.Catalogs, _f.Roles, _f.Users, _f.Snapshots, _f.Clock);

    private EnsureSystemRolesCommandHandler SystemRolesSeeder() =>
        new(_f.Roles, _f.Users, _f.Snapshots, _f.Catalogs, _f.Seed, _f.UnitOfWork, _f.Clock);

    private static UserRegistered Registered(string userName, string source = "Local") =>
        new(Guid.NewGuid(), userName, userName + "@company.local", userName, source, Fakes.T0);

    [Fact]
    public async Task A_registered_user_is_copied_without_roles_or_permissions()
    {
        var e = Registered("ahmed");

        await Users().HandleAsync(e, default);

        var user = Assert.Single(_f.Users.All);
        Assert.Equal(e.UserId, user.Id.Value);
        Assert.Empty(user.Roles);
        Assert.Empty(_f.Outbox.Messages);
    }

    [Fact]
    public async Task The_seeded_administrator_gets_the_administrator_role_and_the_seed_roles()
    {
        _f.Seed.Roles.Add(new AuthorizationSeed.SeedRole { Name = "Demo", Permissions = ["Sales.Customers.View"] });
        await new EnsureSystemRolesCommandHandler(_f.Roles, _f.Users, _f.Snapshots, _f.Catalogs, _f.Seed, _f.UnitOfWork, _f.Clock)
            .Handle(new EnsureSystemRolesCommand(), default);
        var e = Registered("Admin");

        await Users().HandleAsync(e, default);

        var admin = Assert.Single(_f.Users.All);
        Assert.True(admin.HasRole(SystemRoles.PlatformAdministrator.Id));
        Assert.True(admin.HasRole(SystemRoles.SuperAdministrator.Id));
        Assert.Equal(3, admin.Roles.Count);
        var snapshot = Assert.Single(_f.SnapshotsOf(e.UserId));
        Assert.Contains("Authorization.UserRoles.Manage", snapshot.Permissions);
        Assert.Contains("Sales.Customers.View", snapshot.Permissions);
    }

    [Fact]
    public async Task An_external_user_with_the_administrators_name_gets_nothing()
    {
        await new EnsureSystemRolesCommandHandler(_f.Roles, _f.Users, _f.Snapshots, _f.Catalogs, _f.Seed, _f.UnitOfWork, _f.Clock)
            .Handle(new EnsureSystemRolesCommand(), default);

        await Users().HandleAsync(Registered("admin", UserEventsHandler.ExternalSource), default);

        Assert.Empty(Assert.Single(_f.Users.All).Roles);
        Assert.Empty(_f.Outbox.Messages);
    }

    [Fact]
    public async Task A_deactivated_user_gets_an_empty_snapshot_and_a_reactivated_one_gets_the_roles_back()
    {
        var ahmed = _f.AddUser("ahmed", _f.AddRole("Viewer", "Sales.Customers.View"));

        Assert.True(await Users().HandleAsync(new UserDeactivated(ahmed.Id.Value, Fakes.T0.AddMinutes(1)), default));
        Assert.True(await Users().HandleAsync(new UserReactivated(ahmed.Id.Value, Fakes.T0.AddMinutes(2)), default));

        var snapshots = _f.SnapshotsOf(ahmed.Id.Value);
        Assert.Empty(snapshots[0].Permissions);
        Assert.Equal(["Sales.Customers.View"], snapshots[1].Permissions);
        Assert.Single(ahmed.Roles);
    }

    [Fact]
    public async Task A_redelivered_deactivation_publishes_nothing_more()
    {
        var ahmed = _f.AddUser("ahmed", _f.AddRole("Viewer", "Sales.Customers.View"));
        var e = new UserDeactivated(ahmed.Id.Value, Fakes.T0.AddMinutes(1));

        await Users().HandleAsync(e, default);
        await Users().HandleAsync(e, default);

        Assert.Single(_f.SnapshotsOf(ahmed.Id.Value));
    }

    [Fact]
    public async Task Events_of_unknown_users_are_skipped() =>
        Assert.False(await Users().HandleAsync(new UserDeactivated(Guid.NewGuid(), Fakes.T0), default));

    [Fact]
    public async Task A_profile_update_is_copied()
    {
        var ahmed = _f.AddUser("ahmed");

        await Users().HandleAsync(new UserUpdated(ahmed.Id.Value, "ahmed", "new@company.local", "Ahmed A.", Fakes.T0.AddMinutes(1)), default);

        Assert.Equal("new@company.local", ahmed.Email);
        Assert.Equal("Ahmed A.", ahmed.DisplayName);
    }

    [Fact]
    public async Task The_first_manifest_of_a_service_creates_its_catalog()
    {
        var manifest = new PermissionsManifest("Payments", "p1",
            [new PermissionDefinition("Payments.Invoices.View", "View invoices", "عرض الفواتير")], Fakes.T0);

        var outcome = await Manifests().HandleAsync(manifest, default);

        Assert.Equal(ManifestOutcome.Applied, outcome.Value);
        Assert.Contains("Payments.Invoices.View", await _f.Catalogs.GetActiveCodesAsync(default));
    }

    [Fact]
    public async Task An_invalid_manifest_creates_nothing()
    {
        var manifest = new PermissionsManifest("Payments", "p1",
            [new PermissionDefinition("Sales.Customers.View", "Steal", "سرقة")], Fakes.T0);

        var outcome = await Manifests().HandleAsync(manifest, default);

        Assert.True(outcome.IsFailure);
        Assert.DoesNotContain(_f.Catalogs.All, c => c.Service == "Payments");
    }

    [Fact]
    public async Task The_seeded_administrator_gets_every_permission_of_the_catalog()
    {
        await SystemRolesSeeder().Handle(new EnsureSystemRolesCommand(), default);
        var e = Registered("admin");

        await Users().HandleAsync(e, default);

        var snapshot = Assert.Single(_f.SnapshotsOf(e.UserId));
        Assert.Contains("Authorization.UserRoles.Manage", snapshot.Permissions);
        Assert.Contains("Sales.Customers.View", snapshot.Permissions);
        Assert.Contains("Sales.Customers.Manage", snapshot.Permissions);
        Assert.Contains("Inventory.Warehouses.Manage", snapshot.Permissions);
        Assert.DoesNotContain("Sales.Customers.Export", snapshot.Permissions); // deprecated by the second Sales manifest
    }

    [Fact]
    public async Task A_new_permission_of_any_service_reaches_the_root_user_at_once()
    {
        await SystemRolesSeeder().Handle(new EnsureSystemRolesCommand(), default);
        var e = Registered("admin");
        await Users().HandleAsync(e, default);
        var viewer = _f.AddUser("ahmed", _f.AddRole("Viewer", "Sales.Customers.View"));
        var manifest = new PermissionsManifest("Payments", "p1",
            [new PermissionDefinition("Payments.Invoices.View", "View invoices", "عرض الفواتير")], Fakes.T0);

        var outcome = await Manifests().HandleAsync(manifest, default);

        Assert.Equal(ManifestOutcome.Applied, outcome.Value);
        var root = _f.Roles.All.Single(r => r.Id == SystemRoles.SuperAdministrator.Id);
        Assert.Contains("Payments.Invoices.View", root.Permissions);
        Assert.Contains("Payments.Invoices.View", _f.SnapshotsOf(e.UserId)[^1].Permissions);
        Assert.Empty(_f.SnapshotsOf(viewer.Id.Value)); // ordinary roles do not change
    }

    [Fact]
    public async Task The_same_manifest_again_publishes_nothing_more()
    {
        await SystemRolesSeeder().Handle(new EnsureSystemRolesCommand(), default);
        var e = Registered("admin");
        await Users().HandleAsync(e, default);
        var manifest = new PermissionsManifest("Payments", "p1",
            [new PermissionDefinition("Payments.Invoices.View", "View invoices", "عرض الفواتير")], Fakes.T0);
        await Manifests().HandleAsync(manifest, default);
        var count = _f.SnapshotsOf(e.UserId).Count;

        await Manifests().HandleAsync(manifest, default);

        Assert.Equal(count, _f.SnapshotsOf(e.UserId).Count);
    }

    [Fact]
    public async Task An_administrator_registered_before_this_version_gets_the_super_administrator_role_at_start()
    {
        await SystemRolesSeeder().Handle(new EnsureSystemRolesCommand(), default);
        var admin = _f.AddUser("admin");
        admin.AssignRole(SystemRoles.PlatformAdministrator.Id, null, Fakes.T0);
        var other = _f.AddUser("other");

        var result = await SystemRolesSeeder().Handle(new EnsureSystemRolesCommand(), default);

        Assert.True(admin.HasRole(SystemRoles.SuperAdministrator.Id));
        Assert.Contains("Super Administrator (given back to admin)", result.Value);
        Assert.Contains("Inventory.Warehouses.View", Assert.Single(_f.SnapshotsOf(admin.Id.Value)).Permissions);
        Assert.Empty(other.Roles);
    }

    [Fact]
    public async Task An_external_user_named_like_the_administrator_is_not_given_the_root_role_at_start()
    {
        await SystemRolesSeeder().Handle(new EnsureSystemRolesCommand(), default);
        await Users().HandleAsync(Registered("admin", UserEventsHandler.ExternalSource), default);

        await SystemRolesSeeder().Handle(new EnsureSystemRolesCommand(), default);

        Assert.Empty(Assert.Single(_f.Users.All).Roles);
    }

    [Fact]
    public void Unknown_user_ids_have_a_not_found_error() =>
        Assert.Equal(BB.Domain.ErrorType.NotFound, UserAccessErrors.NotFound(new UserId(Guid.NewGuid())).Type);
}
