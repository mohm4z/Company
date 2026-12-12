using Workflow.Domain.Data;

namespace Workflow.Domain.Definitions.Validation;

/// <summary>The findings of one reading or one validation of a definition document, in the order they were found.</summary>
public sealed record ValidationReport(ValueList<ValidationFinding> Findings)
{
    /// <summary>No finding at all.</summary>
    public static ValidationReport Empty { get; } = new(ValueList<ValidationFinding>.Empty);

    /// <summary>True when no finding is an error: the document may be published. Warnings do not count.</summary>
    public bool IsValid => !Findings.Any(finding => finding.IsError);

    public IEnumerable<ValidationFinding> Errors => Findings.Where(finding => finding.IsError);

    public IEnumerable<ValidationFinding> Warnings => Findings.Where(finding => !finding.IsError);

    public static ValidationReport Of(IEnumerable<ValidationFinding> findings) => new(findings.ToValueList());

    /// <summary>True when a finding carries <paramref name="code"/>.</summary>
    public bool Has(string code) => Findings.Any(finding => finding.Code == code);
}
