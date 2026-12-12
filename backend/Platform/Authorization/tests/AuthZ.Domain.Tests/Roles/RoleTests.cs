using AuthZ.Domain.Roles;
using AuthZ.Domain.Roles.Events;
using AuthZ.Domain.Roles.Rules;
using BB.Domain;

namespace AuthZ.Domain.Tests.Roles;

public class RoleTests
{
    private static readonly DateTime T0 = new(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_role_holds_permission_codes_without_duplicates_in_order()
    {
        var role = Role.Create(" Sales viewer ", "Reads customers",
            ["Sales.Customers.View", "Inventory.Warehouses.View", "Sales.Customers.View"], T0).Value;

        Assert.Equal("Sales viewer", role.Name);
        Assert.Equal("SALES VIEWER", role.NormalizedName);
        Assert.Equal(["Inventory.Warehouses.View", "Sales.Customers.View"], role.Permissions);
        Assert.False(role.IsSystem);
        Assert.Contains(role.DomainEvents, e => e is RoleCreated);
        Assert.Equal(2, role.DomainEvents.OfType<PermissionGrantedToRole>().Count());
    }

    [Fact]
    public void A_role_needs_a_name_and_well_formed_codes()
    {
        var result = Role.Create(" ", null, ["Sales.Customers", "Sales.*.View"], T0);

        Assert.True(result.IsFailure);
        Assert.Contains(RoleErrors.NameRequired, result.Errors);
        Assert.True(result.Errors.Count >= 3);
    }

    [Fact]
    public void Names_and_descriptions_have_a_maximum_length()
    {
        Assert.Contains(RoleErrors.NameTooLong, Role.Create(new string('a', 101), null, [], T0).Errors);
        Assert.Contains(RoleErrors.DescriptionTooLong, Role.Create("Role", new string('a', 501), [], T0).Errors);
    }

    [Fact]
    public void A_role_without_permissions_is_allowed() =>
        Assert.Empty(Role.Create("Empty", null, [], T0).Value.Permissions);

    [Fact]
    public void Update_reports_whether_the_permissions_changed()
    {
        var role = Role.Create("Viewer", null, ["Sales.Customers.View"], T0).Value;
        role.ClearDomainEvents();

        var renamed = role.Update("Customer viewer", "Reads", ["Sales.Customers.View"], T0.AddHours(1));
        var changed = role.Update("Customer viewer", "Reads", ["Sales.Customers.Manage"], T0.AddHours(2));

        Assert.False(renamed.Value);
        Assert.True(changed.Value);
        Assert.Equal(["Sales.Customers.Manage"], role.Permissions);
        Assert.Equal(T0.AddHours(2), role.UpdatedAtUtc);
        Assert.Contains(role.DomainEvents, e => e is PermissionRevokedFromRole { PermissionCode: "Sales.Customers.View" });
        Assert.Contains(role.DomainEvents, e => e is PermissionGrantedToRole { PermissionCode: "Sales.Customers.Manage" });
    }

    [Fact]
    public void A_system_role_cannot_be_changed_or_deleted_by_admins()
    {
        var role = Role.CreateSystem(RoleId.New(), "Platform Administrator", null, ["Identity.Users.View"], T0).Value;

        Assert.True(role.IsSystem);
        Assert.Contains(RoleErrors.SystemRoleReadOnly, role.Update("Hacked", null, [], T0).Errors);
        Assert.Contains(RoleErrors.SystemRoleReadOnly, role.EnsureCanBeDeleted().Errors);
        Assert.Equal(["Identity.Users.View"], role.Permissions);
    }

    [Fact]
    public void A_system_role_follows_its_definition_in_code()
    {
        var role = Role.CreateSystem(RoleId.New(), "Platform Administrator", null, ["Identity.Users.View"], T0).Value;

        var changed = role.SyncSystemDefinition("Platform Administrator", "All admin screens",
            ["Identity.Users.View", "Identity.Users.Manage"], T0.AddDays(1));

        Assert.True(changed.Value);
        Assert.Equal(["Identity.Users.Manage", "Identity.Users.View"], role.Permissions);
    }

    [Fact]
    public void A_normal_role_can_be_deleted() =>
        Assert.True(Role.Create("Temp", null, [], T0).Value.EnsureCanBeDeleted().IsSuccess);

    [Fact]
    public void Role_names_are_unique() =>
        Assert.Equal([RoleErrors.NameAlreadyUsed], RoleNameMustBeUnique.Check(nameAlreadyUsed: true).Errors);

    [Fact]
    public void Role_name_errors_point_at_the_name_field() =>
        Assert.All(new[] { RoleErrors.NameRequired, RoleErrors.NameTooLong, RoleErrors.NameAlreadyUsed }, e => Assert.Equal("Name", e.Field));

    [Fact]
    public void A_read_only_system_role_is_a_conflict() =>
        Assert.Equal(ErrorType.Conflict, RoleErrors.SystemRoleReadOnly.Type);
}
