namespace Workflow.Domain.Definitions.Validation;

/// <summary>An error refuses the publish; a warning is reported and allowed (docs/plans/WORKFLOW-PLAN.md §3.5).</summary>
public enum ValidationSeverity
{
    Error,
    Warning,
}

/// <summary>
/// One thing the parser or the validator found in a definition document: the rule code (<see cref="ValidationCodes"/>),
/// the severity, the JSON path of the place (<see cref="DefinitionPath"/>) and a short English message.
/// </summary>
public sealed record ValidationFinding(string Code, ValidationSeverity Severity, string Path, string Message)
{
    public bool IsError => Severity == ValidationSeverity.Error;

    /// <summary>A finding with the severity §3.5 gives its code: a warning for WF004 and WF021, an error for every other code.</summary>
    public static ValidationFinding For(string code, DefinitionPath path, string message) =>
        new(code, ValidationCodes.SeverityOf(code), path.ToString(), message);

    public static ValidationFinding Error(string code, DefinitionPath path, string message) =>
        new(code, ValidationSeverity.Error, path.ToString(), message);

    public static ValidationFinding Warning(string code, DefinitionPath path, string message) =>
        new(code, ValidationSeverity.Warning, path.ToString(), message);

    /// <summary><c>WF001 Error $.key: …</c></summary>
    public override string ToString() => $"{Code} {Severity} {Path}: {Message}";
}
