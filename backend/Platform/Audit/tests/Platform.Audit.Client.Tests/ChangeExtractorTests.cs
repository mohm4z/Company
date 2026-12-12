using Audit.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Platform.Audit.Client.Capture;

namespace Platform.Audit.Client.Tests;

/// <summary><see cref="ChangeExtractor"/>: what is recorded for a create, an update and a delete (docs/plans/AUDIT-PLAN.md §5).</summary>
public sealed class ChangeExtractorTests : IDisposable
{
    private static readonly DateTime Created = new(2026, 12, 8, 9, 30, 0, DateTimeKind.Utc);

    private readonly ShopDatabase _database = new();
    private readonly ChangeExtractor _extractor = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public void Create_records_every_audited_value_with_ids_and_value_objects_as_stored()
    {
        using var context = _database.Open();
        var customer = NewCustomer();
        context.Customers.Add(customer);

        var change = Assert.Single(_extractor.Extract(context));

        Assert.Equal("Customer", change.EntityType);
        Assert.Equal(customer.Id.Value.ToString(), change.EntityId);
        Assert.Equal("Al Noor Trading", change.EntityLabel);
        Assert.Equal(AuditOperations.Created, change.Operation);
        Assert.Equal(
            [
                new AuditPropertyChange("CreatedAtUtc", null, "2026-12-08T09:30:00.0000000Z"),
                new AuditPropertyChange("Name", null, "Al Noor Trading"),
                new AuditPropertyChange("Phone", null, "+966 11 000 0000"),
                new AuditPropertyChange("Status", null, "Active"),
                new AuditPropertyChange("Email", null, "info@alnoor.example"),
                new AuditPropertyChange("Address.City", null, "Riyadh"),
                new AuditPropertyChange("Address.Street", null, "King Fahd Rd"),
            ],
            change.Changes);
    }

    [Fact]
    public void Update_records_only_the_properties_whose_value_changed()
    {
        var customer = Seed(NewCustomer());
        using var context = _database.Open();
        var loaded = context.Customers.Single(c => c.Id == customer.Id);

        loaded.Phone = "+966 50 123 4567";
        loaded.Name = "Al Noor Trading"; // same value: not a change

        var change = Assert.Single(_extractor.Extract(context));
        Assert.Equal(AuditOperations.Updated, change.Operation);
        Assert.Equal([new AuditPropertyChange("Phone", "+966 11 000 0000", "+966 50 123 4567")], change.Changes);
    }

    [Fact]
    public void Update_of_value_objects_enums_and_owned_types_is_flattened()
    {
        var customer = Seed(NewCustomer());
        using var context = _database.Open();
        var loaded = context.Customers.Single(c => c.Id == customer.Id);

        loaded.Email = new Email("sales@alnoor.example");
        loaded.Status = CustomerStatus.Blocked;
        loaded.Address.City = "Jeddah";

        var change = Assert.Single(_extractor.Extract(context));
        Assert.Equal(
            [
                new AuditPropertyChange("Status", "Active", "Blocked"),
                new AuditPropertyChange("Email", "info@alnoor.example", "sales@alnoor.example"),
                new AuditPropertyChange("Address.City", "Riyadh", "Jeddah"),
            ],
            change.Changes);
    }

    [Fact]
    public void Replacing_an_owned_instance_records_its_values_that_changed()
    {
        var customer = Seed(NewCustomer());
        using var context = _database.Open();
        var loaded = context.Customers.Single(c => c.Id == customer.Id);

        loaded.Address = new Address { City = "Dammam", Street = "King Fahd Rd" };

        var change = Assert.Single(_extractor.Extract(context));
        Assert.Equal([new AuditPropertyChange("Address.City", "Riyadh", "Dammam")], change.Changes);
    }

    [Fact]
    public void Delete_records_every_audited_value_as_old_value()
    {
        var customer = Seed(NewCustomer());
        using var context = _database.Open();
        context.Customers.Remove(context.Customers.Single(c => c.Id == customer.Id));

        var change = Assert.Single(_extractor.Extract(context));

        Assert.Equal(AuditOperations.Deleted, change.Operation);
        Assert.Equal("Al Noor Trading", change.EntityLabel);
        Assert.All(change.Changes, c => Assert.Null(c.NewValue));
        Assert.Contains(new AuditPropertyChange("Phone", "+966 11 000 0000", null), change.Changes);
        Assert.Contains(new AuditPropertyChange("Address.City", "Riyadh", null), change.Changes);
        Assert.Contains(new AuditPropertyChange("Email", "info@alnoor.example", null), change.Changes);
    }

    [Fact]
    public void Not_audited_property_is_never_recorded()
    {
        var customer = Seed(NewCustomer());
        using var context = _database.Open();
        var loaded = context.Customers.Single(c => c.Id == customer.Id);

        loaded.InternalNotes = "changed";

        Assert.Empty(_extractor.Extract(context));
    }

    [Fact]
    public void Not_audited_owned_type_is_never_recorded_and_its_change_alone_records_nothing()
    {
        using var context = _database.Open();
        var user = new User { UserName = "mona", DisplayName = "Mona", Credential = new Credential { PasswordHash = "AQAAAAEAACcQ..." } };
        context.Users.Add(user);

        var created = Assert.Single(_extractor.Extract(context));
        Assert.Equal([new AuditPropertyChange("DisplayName", null, "Mona"), new AuditPropertyChange("UserName", null, "mona")],
            created.Changes.OrderBy(c => c.Property, StringComparer.Ordinal));
        context.SaveChanges();

        user.Credential!.PasswordHash = "AQAAAAEAACcQ...new";
        user.Credential.FailedAttempts = 3;
        Assert.Empty(_extractor.Extract(context));
    }

    [Fact]
    public void Entity_that_is_not_auditable_is_never_recorded()
    {
        using var context = _database.Open();
        context.Notes.Add(new Note { Text = "hello" });

        Assert.Empty(_extractor.Extract(context));
    }

    [Fact]
    public void Child_items_are_folded_into_the_aggregate_entry()
    {
        using var context = _database.Open();
        var order = new Order { Number = "SO-1" };
        var line = new OrderLine { Product = "Paper", Quantity = 2, Price = 12.5m };
        order.Lines.Add(line);
        context.Orders.Add(order);

        var created = Assert.Single(_extractor.Extract(context));
        Assert.Equal("Order", created.EntityType);
        Assert.Equal(AuditOperations.Created, created.Operation);
        Assert.Equal(
            [
                new AuditPropertyChange("Number", null, "SO-1"),
                new AuditPropertyChange("Lines", null, line.Id.ToString()),
                new AuditPropertyChange($"Lines[{line.Id}].Price", null, "12.5"),
                new AuditPropertyChange($"Lines[{line.Id}].Product", null, "Paper"),
                new AuditPropertyChange($"Lines[{line.Id}].Quantity", null, "2"),
            ],
            created.Changes);
    }

    [Fact]
    public void A_change_of_only_a_child_records_the_aggregate_as_updated()
    {
        var order = new Order { Number = "SO-2" };
        var line = new OrderLine { Product = "Paper", Quantity = 2 };
        order.Lines.Add(line);
        using (var seed = _database.Open())
        {
            seed.Orders.Add(order);
            seed.SaveChanges();
        }

        using var context = _database.Open();
        var loaded = context.Orders.Include(o => o.Lines).Single(o => o.Id == order.Id);
        loaded.Lines.Single().Quantity = 5;
        var added = new OrderLine { Product = "Ink", Quantity = 1 };
        loaded.Lines.Add(added);

        var change = Assert.Single(_extractor.Extract(context));
        Assert.Equal(AuditOperations.Updated, change.Operation);
        Assert.Equal(order.Id.ToString(), change.EntityId);
        Assert.Equal("SO-2", change.EntityLabel);
        Assert.Contains(new AuditPropertyChange($"Lines[{line.Id}].Quantity", "2", "5"), change.Changes);
        Assert.Contains(new AuditPropertyChange("Lines", null, added.Id.ToString()), change.Changes);
        Assert.Contains(new AuditPropertyChange($"Lines[{added.Id}].Product", null, "Ink"), change.Changes);
        Assert.DoesNotContain(change.Changes, c => c.Property == "Number");
    }

    [Fact]
    public void Owned_collection_items_added_and_removed_are_recorded_under_the_audit_name()
    {
        var role = new Role { Name = "Sales Clerk" };
        role.PermissionEntries.Add(new RolePermission { Code = "Sales.Customers.View" });
        role.PermissionEntries.Add(new RolePermission { Code = "Sales.Customers.Manage" });
        using (var seed = _database.Open())
        {
            seed.Roles.Add(role);
            seed.SaveChanges();
        }

        using var context = _database.Open();
        var loaded = context.Roles.Single(r => r.Id == role.Id);
        loaded.PermissionEntries.RemoveAll(p => p.Code == "Sales.Customers.Manage");
        loaded.PermissionEntries.Add(new RolePermission { Code = "Inventory.Warehouses.View" });

        var change = Assert.Single(_extractor.Extract(context));
        Assert.Equal("Role", change.EntityType);
        Assert.Equal("Sales Clerk", change.EntityLabel);
        Assert.Equal(AuditOperations.Updated, change.Operation);
        Assert.Equal(
            [
                new AuditPropertyChange("Permissions", "Sales.Customers.Manage", null),
                new AuditPropertyChange("Permissions", null, "Inventory.Warehouses.View"),
            ],
            change.Changes);
    }

    [Fact]
    public void Long_values_are_cut()
    {
        using var context = _database.Open();
        var customer = NewCustomer();
        customer.Comment = new string('x', 5000);
        context.Customers.Add(customer);

        var comment = Assert.Single(Assert.Single(_extractor.Extract(context)).Changes, c => c.Property == "Comment");
        Assert.Equal(ChangeExtractor.MaxValueLength, comment.NewValue!.Length);
        Assert.EndsWith("…", comment.NewValue, StringComparison.Ordinal);
    }

    [Fact]
    public void Several_aggregates_in_one_save_give_one_entry_each()
    {
        using var context = _database.Open();
        context.Customers.Add(NewCustomer());
        context.Customers.Add(NewCustomer("Second"));
        context.Roles.Add(new Role { Name = "Viewer" });

        var changes = _extractor.Extract(context);
        Assert.Equal(3, changes.Count);
        Assert.Equal(2, changes.Count(c => c.EntityType == "Customer"));
    }

    [Fact]
    public void Recorded_paths_of_the_test_model_never_look_like_secrets()
    {
        using var context = _database.Open();
        var model = AuditModel.For(context.Model);

        var paths = model.Nodes.SelectMany(n => n.Values.Select(v => n.PathForDisplay + v.Path)).ToList();

        Assert.NotEmpty(paths);
        Assert.DoesNotContain(paths, p => AuditModel.SecretName().IsMatch(p));
        Assert.DoesNotContain(model.Nodes, n => n.EntityType.ClrType == typeof(Credential));
    }

    private Customer Seed(Customer customer)
    {
        using var context = _database.Open();
        context.Customers.Add(customer);
        context.SaveChanges();
        return customer;
    }

    private static Customer NewCustomer(string name = "Al Noor Trading") => new()
    {
        Name = name,
        Phone = "+966 11 000 0000",
        Email = new Email("info@alnoor.example"),
        Status = CustomerStatus.Active,
        Address = new Address { City = "Riyadh", Street = "King Fahd Rd" },
        InternalNotes = "secret-ish note",
        CreatedAtUtc = Created,
    };
}
