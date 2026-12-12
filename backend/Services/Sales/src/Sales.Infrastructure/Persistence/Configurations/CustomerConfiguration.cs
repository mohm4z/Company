using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Platform.Audit.Client.Configuration;
using Sales.Domain.Customers;
using Sales.Domain.Shared.ValueObjects;
using Sales.Domain.Warehouses;

namespace Sales.Infrastructure.Persistence.Configurations;

/// <summary>Maps the Customer aggregate to SALES.CUSTOMERS (upper-case names: Oracle's unquoted convention). Audited.</summary>
internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("CUSTOMERS");
        builder.IsAuditable(label: c => c.Name);

        builder.HasKey(c => c.Id).HasName("PK_CUSTOMERS");
        builder.Property(c => c.Id)
            .HasColumnName("ID")
            .HasConversion(id => id.Value, value => new CustomerId(value))
            .ValueGeneratedNever();

        builder.Property(c => c.Name).HasColumnName("NAME").HasMaxLength(CustomerErrors.NameMaxLength).IsRequired();

        builder.ComplexProperty(c => c.Email, email =>
            email.Property(e => e.Value).HasColumnName("EMAIL").HasMaxLength(Email.MaxLength).IsRequired());

        builder.Property(c => c.Phone).HasColumnName("PHONE").HasMaxLength(CustomerErrors.PhoneMaxLength).IsRequired();

        builder.Property(c => c.DefaultWarehouseId).HasColumnName("DEFAULT_WAREHOUSE_ID")
            .HasConversion(new ValueConverter<WarehouseId, Guid>(id => id.Value, value => new WarehouseId(value)));
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(c => c.DefaultWarehouseId)
            .HasConstraintName("FK_CUSTOMERS_DEFAULT_WAREHOUSE").OnDelete(DeleteBehavior.Restrict);

        // Tax number and the registry's answer (docs/plans/INTEGRATION-PLAN.md §16 flow 1). Indexed: I5 revokes and I6 answers
        // partner queries by tax number.
        builder.Property(c => c.TaxNumber).HasColumnName("TAX_NUMBER").HasMaxLength(CustomerErrors.TaxNumberMaxLength);
        builder.Property(c => c.TaxNumberStatus).HasColumnName("TAX_NUMBER_STATUS").HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.VerifiedLegalName).HasColumnName("VERIFIED_LEGAL_NAME").HasMaxLength(CustomerErrors.LegalNameMaxLength);
        builder.Property(c => c.TaxNumberVerifiedAtUtc).HasColumnName("TAX_NUMBER_VERIFIED_AT_UTC")
            .HasConversion(v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
        builder.HasIndex(c => c.TaxNumber).HasDatabaseName("IX_CUSTOMERS_TAX_NUMBER");
        builder.Property(c => c.CrmCustomerId).HasColumnName("CRM_CUSTOMER_ID").HasMaxLength(CustomerErrors.CrmCustomerIdMaxLength);

        // Oracle TIMESTAMP has no time zone: values are stored as UTC and marked as UTC when read back.
        builder.Property(c => c.CreatedAtUtc).HasColumnName("CREATED_AT_UTC")
            .HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        builder.Property(c => c.UpdatedAtUtc).HasColumnName("UPDATED_AT_UTC")
            .HasConversion(v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v)
            .IsNotAudited(); // the audit record has its own time
        // Optimistic concurrency (round-2 B-01): the UPDATE only matches while the row has the version that was read.
        builder.Property(c => c.Version).HasColumnName("ROW_VERSION").IsConcurrencyToken().IsNotAudited();

        builder.Ignore(c => c.DomainEvents);
    }
}
