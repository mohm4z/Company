using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Integration.Infrastructure.Persistence.Configurations;

/// <summary>Oracle TIMESTAMP has no time zone: values are stored as UTC and marked as UTC when read back.</summary>
internal static class Utc
{
    public static PropertyBuilder<DateTime> AsUtc(this PropertyBuilder<DateTime> property) =>
        property.HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    public static PropertyBuilder<DateTime?> AsUtc(this PropertyBuilder<DateTime?> property) =>
        property.HasConversion(v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
