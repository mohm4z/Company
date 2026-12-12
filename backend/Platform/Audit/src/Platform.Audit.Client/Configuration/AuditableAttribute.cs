namespace Platform.Audit.Client.Configuration;

/// <summary>
/// Marks an entity (an aggregate root) as audited (docs/plans/AUDIT-PLAN.md, decision A3): every create, update and delete of it
/// is recorded, with the changes of its owned types and child entities. Opt-in: an entity without it is never recorded.
/// The same can be declared in the EF Core configuration with <c>builder.IsAuditable(c =&gt; c.Name)</c>
/// (<see cref="AuditModelBuilderExtensions"/>), which keeps domain projects free of this package.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AuditableAttribute : Attribute
{
    /// <summary>Property whose value names the record in the audit log (<c>nameof(Name)</c>). Optional.</summary>
    public string? Label { get; set; }
}
