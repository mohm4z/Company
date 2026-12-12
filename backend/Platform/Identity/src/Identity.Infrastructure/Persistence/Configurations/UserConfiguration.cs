using Identity.Domain.Users;
using Identity.Domain.Users.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Audit.Client.Configuration;

namespace Identity.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps the User aggregate (upper-case names: Oracle's unquoted convention):
/// IDENTITY.USERS, its optional password in LOCAL_CREDENTIALS (one row per local user), and EXTERNAL_LOGINS (SSO).
/// Audited (docs/plans/AUDIT-PLAN.md §4): profile, status and external logins. Never the credential (password hash, failed
/// attempts, lockout: those are security events) nor the last sign-in time (also a security event).
/// </summary>
internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    private const int EnumMaxLength = 20;

    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("USERS");
        builder.IsAuditable(label: u => u.UserName);

        builder.HasKey(u => u.Id).HasName("PK_USERS");
        builder.Property(u => u.Id)
            .HasColumnName("ID")
            .HasConversion(id => id.Value, value => new UserId(value))
            .ValueGeneratedNever();

        builder.Property(u => u.UserName).HasColumnName("USER_NAME").HasMaxLength(UserErrors.UserNameMaxLength).IsRequired();
        builder.HasIndex(u => u.UserName).IsUnique().HasDatabaseName("UX_USERS_USER_NAME");

        builder.Property(u => u.Email).HasColumnName("EMAIL").HasMaxLength(UserErrors.EmailMaxLength).IsRequired();
        builder.HasIndex(u => u.Email).IsUnique().HasDatabaseName("UX_USERS_EMAIL");

        builder.Property(u => u.DisplayName).HasColumnName("DISPLAY_NAME").HasMaxLength(UserErrors.DisplayNameMaxLength).IsRequired();
        builder.Property(u => u.Status).HasColumnName("STATUS").HasConversion<string>().HasMaxLength(EnumMaxLength).IsRequired();
        builder.Property(u => u.Source).HasColumnName("SOURCE").HasConversion<string>().HasMaxLength(EnumMaxLength).IsRequired();

        // Oracle TIMESTAMP has no time zone: values are stored as UTC and marked as UTC when read back.
        builder.Property(u => u.CreatedAtUtc).HasColumnName("CREATED_AT_UTC").HasConversion(v => v, v => AsUtc(v));
        // Not audited: the audit record has its own time, and a sign-in is a security event.
        builder.Property(u => u.UpdatedAtUtc).HasColumnName("UPDATED_AT_UTC").HasConversion(v => v, v => AsUtc(v)).IsNotAudited();
        // Optimistic concurrency (round-2 B-01): the UPDATE only matches while the row has the version that was read.
        builder.Property(u => u.Version).HasColumnName("ROW_VERSION").IsConcurrencyToken().IsNotAudited();
        builder.Property(u => u.LastSignInAtUtc).HasColumnName("LAST_SIGN_IN_AT_UTC").HasConversion(v => v, v => AsUtc(v)).IsNotAudited();

        builder.Ignore(u => u.IsActive);

        builder.OwnsOne(u => u.Credential, credential =>
        {
            credential.ToTable("LOCAL_CREDENTIALS");
            credential.IsNotAudited();
            credential.Property<UserId>("UserId").HasColumnName("USER_ID").HasConversion(id => id.Value, value => new UserId(value));
            credential.WithOwner().HasForeignKey("UserId").HasConstraintName("FK_LOCAL_CREDENTIALS_USER");
            credential.HasKey("UserId").HasName("PK_LOCAL_CREDENTIALS");

            credential.Property(c => c.PasswordHash).HasColumnName("PASSWORD_HASH").HasMaxLength(500).IsRequired();
            credential.Property(c => c.MustChangePassword).HasColumnName("MUST_CHANGE_PASSWORD");
            credential.Property(c => c.FailedAttempts).HasColumnName("FAILED_ATTEMPTS");
            credential.Property(c => c.LockoutEndUtc).HasColumnName("LOCKOUT_END_UTC").HasConversion(v => v, v => AsUtc(v));
            credential.Property(c => c.PasswordChangedAtUtc).HasColumnName("PASSWORD_CHANGED_AT_UTC").HasConversion(v => v, v => AsUtc(v));
        });

        builder.OwnsMany(u => u.ExternalLogins, login =>
        {
            login.ToTable("EXTERNAL_LOGINS");
            login.Property<UserId>("UserId").HasColumnName("USER_ID").HasConversion(id => id.Value, value => new UserId(value));
            login.WithOwner().HasForeignKey("UserId").HasConstraintName("FK_EXTERNAL_LOGINS_USER");

            // (provider, subject) identifies one external account across all users.
            login.HasKey(l => new { l.Provider, l.Subject }).HasName("PK_EXTERNAL_LOGINS");
            login.Property(l => l.Provider).HasColumnName("PROVIDER").HasMaxLength(UserErrors.ProviderMaxLength);
            login.Property(l => l.Subject).HasColumnName("SUBJECT").HasMaxLength(UserErrors.SubjectMaxLength);
            login.Property(l => l.LinkedAtUtc).HasColumnName("LINKED_AT_UTC").HasConversion(v => v, v => AsUtc(v));
            login.HasIndex("UserId").HasDatabaseName("IX_EXTERNAL_LOGINS_USER_ID");
        });
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? AsUtc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : value;
}
