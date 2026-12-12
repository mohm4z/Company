using AuthZ.Domain.Roles;
using AuthZ.Domain.UserAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platform.Audit.Client.Configuration;
using UserAccessAggregate = AuthZ.Domain.UserAccess.UserAccess;

namespace AuthZ.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps UserAccess to USERS (the copy of Identity's users, plus the snapshot version) and its role assignments to
/// USER_ROLES. PERMISSIONS_VERSION is a concurrency token: two changes to one user's access at the same time cannot both
/// publish the same snapshot version.
/// Audited for its roles only (docs/plans/AUDIT-PLAN.md §4): the profile is a copy of Identity's user (audited there) and the
/// snapshot version is technical, so neither is recorded.
/// </summary>
internal sealed class UserAccessConfiguration : IEntityTypeConfiguration<UserAccessAggregate>
{
    public void Configure(EntityTypeBuilder<UserAccessAggregate> builder)
    {
        builder.ToTable("USERS");
        builder.IsAuditable(label: u => u.UserName);

        builder.HasKey(u => u.Id).HasName("PK_USERS");
        builder.Property(u => u.Id).HasColumnName("ID").HasConversion(id => id.Value, value => new UserId(value)).ValueGeneratedNever();

        builder.Property(u => u.UserName).HasColumnName("USER_NAME").HasMaxLength(UserAccessErrors.UserNameMaxLength).IsRequired().IsNotAudited();
        builder.HasIndex(u => u.UserName).HasDatabaseName("IX_USERS_USER_NAME");
        builder.Property(u => u.Email).HasColumnName("EMAIL").HasMaxLength(UserAccessErrors.EmailMaxLength).IsRequired().IsNotAudited();
        builder.Property(u => u.DisplayName).HasColumnName("DISPLAY_NAME").HasMaxLength(UserAccessErrors.DisplayNameMaxLength).IsRequired()
            .IsNotAudited();
        builder.Property(u => u.IsExternal).HasColumnName("IS_EXTERNAL").IsNotAudited();
        builder.Property(u => u.IsActive).HasColumnName("IS_ACTIVE").IsNotAudited();
        builder.Property(u => u.RegisteredAtUtc).HasColumnName("REGISTERED_AT_UTC").HasConversion(v => v, v => Utc.As(v)).IsNotAudited();
        builder.Property(u => u.LastEventAtUtc).HasColumnName("LAST_EVENT_AT_UTC").HasConversion(v => v, v => Utc.As(v)).IsNotAudited();
        builder.Property(u => u.PermissionsVersion).HasColumnName("PERMISSIONS_VERSION").IsConcurrencyToken().IsNotAudited();
        builder.Ignore(u => u.RoleIds);

        builder.OwnsMany(u => u.Roles, role =>
        {
            role.ToTable("USER_ROLES");
            role.Property<UserId>("UserId").HasColumnName("USER_ID").HasConversion(id => id.Value, value => new UserId(value));
            role.WithOwner().HasForeignKey("UserId").HasConstraintName("FK_USER_ROLES_USER");
            role.Property(r => r.RoleId).HasColumnName("ROLE_ID").HasConversion(id => id.Value, value => new RoleId(value));
            role.HasKey("UserId", nameof(RoleAssignment.RoleId)).HasName("PK_USER_ROLES");
            role.Property(r => r.AssignedBy).HasColumnName("ASSIGNED_BY");
            role.Property(r => r.AssignedAtUtc).HasColumnName("ASSIGNED_AT_UTC").HasConversion(v => v, v => Utc.As(v));

            // Roles are another aggregate: a plain foreign key, no navigation. Deleting a role first removes its assignments.
            role.HasOne<Role>().WithMany().HasForeignKey(r => r.RoleId).HasConstraintName("FK_USER_ROLES_ROLE").OnDelete(DeleteBehavior.Restrict);
            role.HasIndex(r => r.RoleId).HasDatabaseName("IX_USER_ROLES_ROLE_ID");
        });
    }
}
