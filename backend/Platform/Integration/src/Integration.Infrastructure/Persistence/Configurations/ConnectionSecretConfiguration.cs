using Integration.Domain.Secrets;
using Integration.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Audit.Client.Configuration;

namespace Integration.Infrastructure.Persistence.Configurations;

/// <summary>
/// INT_SECRETS (docs/plans/INTEGRATION-PLAN.md D16, §10). Audited as "secret &lt;name&gt; created / updated": the cipher text
/// and nonce are never recorded; the key id is (it shows a rotation). No management read selects the value columns.
/// </summary>
internal sealed class ConnectionSecretConfiguration : IEntityTypeConfiguration<ConnectionSecret>
{
    public void Configure(EntityTypeBuilder<ConnectionSecret> builder)
    {
        builder.ToTable("INT_SECRETS");
        builder.IsAuditable(label: s => s.Name);

        builder.HasKey(s => new { s.ConnectionId, s.Name }).HasName("PK_INT_SECRETS");
        builder.Property(s => s.ConnectionId).HasColumnName("CONNECTION_ID").HasMaxLength(Ids.MaxLength);
        builder.Property(s => s.Name).HasColumnName("NAME").HasMaxLength(ConnectionSecret.NameMaxLength);
        builder.Property(s => s.CipherText).HasColumnName("CIPHER_TEXT").HasColumnType("BLOB").IsRequired().IsNotAudited();
        builder.Property(s => s.Nonce).HasColumnName("NONCE").HasColumnType("RAW(12)").IsRequired().IsNotAudited();
        builder.Property(s => s.KeyId).HasColumnName("KEY_ID").HasMaxLength(50).IsRequired();
        builder.Property(s => s.UpdatedAtUtc).HasColumnName("UPDATED_AT_UTC").AsUtc().IsNotAudited();
        builder.Property(s => s.UpdatedBy).HasColumnName("UPDATED_BY").HasMaxLength(100).IsRequired().IsNotAudited();
        builder.Ignore(s => s.Value);

        builder.HasOne<Domain.Connections.Connection>().WithMany().HasForeignKey(s => s.ConnectionId)
            .HasConstraintName("FK_INT_SECRETS_CONNECTION").OnDelete(DeleteBehavior.Cascade);
    }
}
