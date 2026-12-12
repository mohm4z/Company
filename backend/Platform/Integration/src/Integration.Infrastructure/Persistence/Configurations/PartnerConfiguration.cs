using System.Text.Json;
using Integration.Domain.Partners;
using Integration.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Audit.Client.Configuration;

namespace Integration.Infrastructure.Persistence.Configurations;

/// <summary>INT_PARTNERS and INT_PARTNER_KEYS (docs/plans/INTEGRATION-PLAN.md §9, §10). Both audited; a key's secret never.</summary>
internal sealed class PartnerConfiguration : IEntityTypeConfiguration<Partner>
{
    public void Configure(EntityTypeBuilder<Partner> builder)
    {
        builder.ToTable("INT_PARTNERS");
        builder.IsAuditable(label: p => p.Name);

        builder.HasKey(p => p.Id).HasName("PK_INT_PARTNERS");
        builder.Property(p => p.Id).HasColumnName("PARTNER_ID").HasMaxLength(Ids.MaxLength).ValueGeneratedNever();
        builder.Property(p => p.Name).HasColumnName("NAME").HasMaxLength(200).IsRequired();
        builder.Property(p => p.ConnectorId).HasColumnName("CONNECTOR_ID").HasMaxLength(Ids.MaxLength).IsRequired();
        builder.Property(p => p.Enabled).HasColumnName("ENABLED").IsRequired();
        JsonList(builder.Property(p => p.AllowedEvents)).HasColumnName("ALLOWED_EVENTS");
        JsonList(builder.Property(p => p.AllowedQueries)).HasColumnName("ALLOWED_QUERIES");
        JsonList(builder.Property(p => p.IpAllowList)).HasColumnName("IP_ALLOW_LIST");
        builder.Property(p => p.RateLimitPerMinute).HasColumnName("RATE_LIMIT_PER_MINUTE");
        builder.Property(p => p.CreatedAtUtc).HasColumnName("CREATED_AT_UTC").AsUtc().IsNotAudited();
        builder.Property(p => p.ChangedAtUtc).HasColumnName("CHANGED_AT_UTC").AsUtc().IsNotAudited();
        builder.Property(p => p.ChangedBy).HasColumnName("CHANGED_BY").HasMaxLength(100).IsRequired().IsNotAudited();
        builder.Property(p => p.Version).HasColumnName("ROW_VERSION").IsConcurrencyToken().IsNotAudited();
        builder.Ignore(p => p.DomainEvents);
    }

    /// <summary>A short list of ids as a JSON array in one column (portable; no provider-specific primitive collections).</summary>
    private static PropertyBuilder<List<string>> JsonList(PropertyBuilder<List<string>> property) =>
        property
            .HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>(),
                new ValueComparer<List<string>>((a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s)), v => v.ToList()))
            .HasMaxLength(4000)
            .IsRequired();
}

internal sealed class PartnerKeyConfiguration : IEntityTypeConfiguration<PartnerKey>
{
    public void Configure(EntityTypeBuilder<PartnerKey> builder)
    {
        builder.ToTable("INT_PARTNER_KEYS");
        // Audited as "key <id> created / revoked": the cipher text, nonce and master key id are never recorded.
        builder.IsAuditable(label: k => k.KeyId);
        builder.HasKey(k => k.KeyId).HasName("PK_INT_PARTNER_KEYS");
        builder.Property(k => k.KeyId).HasColumnName("KEY_ID").HasMaxLength(64).ValueGeneratedNever();
        builder.Property(k => k.PartnerId).HasColumnName("PARTNER_ID").HasMaxLength(Ids.MaxLength).IsRequired();
        builder.Property(k => k.CipherText).HasColumnName("CIPHER_TEXT").HasColumnType("BLOB").IsRequired().IsNotAudited();
        builder.Property(k => k.Nonce).HasColumnName("NONCE").HasColumnType("RAW(12)").IsRequired().IsNotAudited();
        builder.Property(k => k.SecretKeyId).HasColumnName("SECRET_KEY_ID").HasMaxLength(50).IsRequired().IsNotAudited();
        builder.Property(k => k.CreatedAtUtc).HasColumnName("CREATED_AT_UTC").AsUtc().IsNotAudited();
        builder.Property(k => k.ExpiresAtUtc).HasColumnName("EXPIRES_AT_UTC").AsUtc();
        builder.Property(k => k.RevokedAtUtc).HasColumnName("REVOKED_AT_UTC").AsUtc();
        builder.Ignore(k => k.Secret);

        builder.HasOne<Partner>().WithMany().HasForeignKey(k => k.PartnerId)
            .HasConstraintName("FK_INT_PARTNER_KEYS_PARTNER").OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(k => k.PartnerId).HasDatabaseName("IX_INT_PARTNER_KEYS_PARTNER");
    }
}
