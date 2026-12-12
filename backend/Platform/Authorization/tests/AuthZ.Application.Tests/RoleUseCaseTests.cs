using AuthZ.Application.Features.PermissionCatalog.Queries.GetCatalog;
using AuthZ.Application.Features.Roles.Commands.CreateRole;
using AuthZ.Application.Features.Roles.Commands.DeleteRole;
using AuthZ.Application.Features.Roles.Commands.EnsureSystemRoles;
using AuthZ.Application.Features.Roles.Commands.UpdateRole;
using AuthZ.Application.Seeding;
using AuthZ.Domain.Errors;
using AuthZ.Domain.Roles;
using BB.Domain;

namespace AuthZ.Application.Tests;

public class RoleUseCaseTests
{
    private readonly Fakes _f = new Fakes().WithBusinessCatalog();

    private CreateRoleCommandHandler Create() => new(_f.Roles, _f.Catalogs, _f.UnitOfWork, _f.Clock);

    private UpdateRoleCommandHandler Update() => new(_f.Roles, _f.Catalogs, _f.Users, _f.Snapshots, _f.UnitOfWork, _f.Clock);

    private DeleteRoleCommandHandler Delete() => new(_f.Roles, _f.Users, _f.Snapshots, _f.UnitOfWork);

    private EnsureSystemRolesCommandHandler EnsureSystemRoles() =>
        new(_f.Roles, _f.Users, _f.Snapshots, _f.Catalogs, _f.Seed, _f.UnitOfWork, _f.Clock);

    [Fact]
    public async Task A_role_is_created_from_catalog_permissions()
    {
        var result = await Create().Handle(
            new CreateRoleCommand("Sales viewer", "Reads customers", ["Sales.Customers.View", "Inventory.Warehouses.View"]), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(["Inventory.Warehouses.View", "Sales.Customers.View"], result.Value.Permissions);
        Assert.Single(_f.Roles.All);
        Assert.Equal(1, _f.UnitOfWork.Saves);
    }

    [Theory]
    [InlineData("Sales.Orders.Delete")]
    [InlineData("Sales.Customers.Export")]
    public async Task Unknown_and_deprecated_permissions_are_refused(string code)
    {
        var result = await Create().Handle(new CreateRoleCommand("Bad", null, [code]), default);

        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorType.Validation, error.Type);
        Assert.Equal(AuthorizationErrorCodes.Role.Permission.Unknown.Code, error.Code);
        Assert.Equal("Permissions", error.Field);
        Assert.Empty(_f.Roles.All);
    }

    [Fact]
    public async Task Role_names_are_unique_ignoring_case()
    {
        _f.AddRole("Sales viewer");

        var result = await Create().Handle(new CreateRoleCommand(" SALES VIEWER ", null, []), default);

        Assert.Equal([RoleErrors.NameAlreadyUsed], result.Errors);
    }

    [Fact]
    public async Task Changing_a_roles_permissions_publishes_new_snapshots_for_its_users()
    {
        var role = _f.AddRole("Viewer", "Sales.Customers.View");
        var ahmed = _f.AddUser("ahmed", role);
        var sara = _f.AddUser("sara", role);
        var other = _f.AddUser("other");

        var result = await Update().Handle(
            new UpdateRoleCommand(role.Id.Value, "Viewer", null, ["Sales.Customers.View", "Inventory.Warehouses.View"], Version: 1), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.UserCount);
        Assert.Equal(["Inventory.Warehouses.View", "Sales.Customers.View"], _f.SnapshotsOf(ahmed.Id.Value).Single().Permissions);
        Assert.Single(_f.SnapshotsOf(sara.Id.Value));
        Assert.Empty(_f.SnapshotsOf(other.Id.Value));
    }

    [Fact]
    public async Task Renaming_a_role_publishes_nothing()
    {
        var role = _f.AddRole("Viewer", "Sales.Customers.View");
        _f.AddUser("ahmed", role);

        await Update().Handle(new UpdateRoleCommand(role.Id.Value, "Customer viewer", null, ["Sales.Customers.View"], Version: 1), default);

        Assert.Empty(_f.Outbox.Messages);
    }

    [Fact]
    public async Task A_deprecated_permission_the_role_already_holds_may_stay()
    {
        var role = Role.Create("Old", null, ["Sales.Customers.Export"], Fakes.T0).Value;
        _f.Roles.Add(role);

        var result = await Update().Handle(
            new UpdateRoleCommand(role.Id.Value, "Old", null, ["Sales.Customers.Export", "Sales.Customers.View"], Version: 1), default);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task System_roles_cannot_be_changed_or_deleted()
    {
        await EnsureSystemRoles().Handle(new EnsureSystemRolesCommand(), default);
        var id = SystemRoles.PlatformAdministrator.Id.Value;

        var updated = await Update().Handle(new UpdateRoleCommand(id, "Mine", null, [], Version: 1), default);
        var deleted = await Delete().Handle(new DeleteRoleCommand(id), default);

        Assert.Equal([RoleErrors.SystemRoleReadOnly], updated.Errors);
        Assert.Equal([RoleErrors.SystemRoleReadOnly], deleted.Errors);
        Assert.Contains(_f.Roles.All, r => r.Id == SystemRoles.PlatformAdministrator.Id);
    }

    [Fact]
    public async Task Deleting_a_role_takes_it_from_its_users_and_publishes_their_new_permissions()
    {
        var viewer = _f.AddRole("Viewer", "Sales.Customers.View");
        var manager = _f.AddRole("Manager", "Inventory.Warehouses.Manage");
        var ahmed = _f.AddUser("ahmed", viewer, manager);

        var result = await Delete().Handle(new DeleteRoleCommand(manager.Id.Value), default);

        Assert.True(result.IsSuccess);
        Assert.DoesNotContain(manager, _f.Roles.All);
        Assert.False(ahmed.HasRole(manager.Id));
        Assert.Equal(["Sales.Customers.View"], _f.SnapshotsOf(ahmed.Id.Value).Single().Permissions);
    }

    [Fact]
    public async Task Unknown_roles_are_not_found()
    {
        var result = await Delete().Handle(new DeleteRoleCommand(Guid.NewGuid()), default);

        Assert.Equal(ErrorType.NotFound, Assert.Single(result.Errors).Type);
    }

    [Fact]
    public async Task The_system_role_and_the_seed_roles_are_created_once()
    {
        _f.Seed.Roles.Add(new AuthorizationSeed.SeedRole { Name = "Demo", Permissions = ["Sales.Customers.View"] });

        var first = await EnsureSystemRoles().Handle(new EnsureSystemRolesCommand(), default);
        var second = await EnsureSystemRoles().Handle(new EnsureSystemRolesCommand(), default);

        Assert.Equal(["Platform Administrator", "Super Administrator", "Demo"], first.Value);
        Assert.Empty(second.Value);
        var admin = _f.Roles.All.Single(r => r.Id == SystemRoles.PlatformAdministrator.Id);
        Assert.Equal(SystemRoles.PlatformAdministrator.Permissions.Order(StringComparer.Ordinal), admin.Permissions);
        Assert.DoesNotContain(admin.Permissions, p => p.StartsWith("Sales.", StringComparison.Ordinal) || p.Contains('*'));
        var root = _f.Roles.All.Single(r => r.Id == SystemRoles.SuperAdministrator.Id);
        Assert.True(root.IsSystem);
        Assert.Equal(
            SystemRoles.PlatformAdministrator.Permissions
                .Concat(_f.Catalogs.All.SelectMany(c => c.Permissions).Where(p => !p.IsDeprecated).Select(p => p.Code))
                .Distinct().Order(StringComparer.Ordinal),
            root.Permissions);
    }

    [Fact]
    public async Task The_catalog_can_hide_deprecated_permissions()
    {
        var all = await new GetCatalogQueryHandler(_f.Catalogs).Handle(new GetCatalogQuery(IncludeDeprecated: true), default);
        var active = await new GetCatalogQueryHandler(_f.Catalogs).Handle(new GetCatalogQuery(IncludeDeprecated: false), default);

        Assert.Equal(["Inventory", "Sales"], all.Select(s => s.Service));
        Assert.Contains(all.Single(s => s.Service == "Sales").Permissions, p => p.Code == "Sales.Customers.Export" && p.IsDeprecated);
        Assert.DoesNotContain(active.Single(s => s.Service == "Sales").Permissions, p => p.Code == "Sales.Customers.Export");
    }
}
