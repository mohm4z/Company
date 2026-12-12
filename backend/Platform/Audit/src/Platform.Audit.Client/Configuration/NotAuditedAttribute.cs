namespace Platform.Audit.Client.Configuration;

/// <summary>
/// Never record this property, owned type or child collection (docs/plans/AUDIT-PLAN.md §12): credentials, hashes, counters
/// that are reported as security events instead, and technical fields. On a class, the whole owned type is skipped.
/// The same can be declared in the EF Core configuration with <c>IsNotAudited()</c> (<see cref="AuditModelBuilderExtensions"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Class, Inherited = true)]
public sealed class NotAuditedAttribute : Attribute;
