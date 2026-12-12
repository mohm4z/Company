namespace Audit.Domain.AuditRecords.ValueObjects;

/// <summary>One property of a data change: its value before and after (null = no value, e.g. on create or delete).</summary>
public sealed record PropertyChange(string Property, string? OldValue, string? NewValue)
{
    public const int PropertyMaxLength = 200;

    /// <summary>Longer values are cut (docs/plans/AUDIT-PLAN.md §5): the record is kept, the tail of a huge value is not.</summary>
    public const int ValueMaxLength = 2000;

    public static PropertyChange Create(string property, string? oldValue, string? newValue) =>
        new(AuditText.Cut(property, PropertyMaxLength) ?? string.Empty, AuditText.Cut(oldValue, ValueMaxLength), AuditText.Cut(newValue, ValueMaxLength));
}
