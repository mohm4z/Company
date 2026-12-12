using Workflow.Domain.Data;

namespace Workflow.Domain.Definitions.Validation;

/// <summary>
/// The rule codes of docs/plans/WORKFLOW-PLAN.md §3.5, each with a one-line title. A code is stable: it is what a finding
/// carries and what a client system may test. WF004 and WF021 are warnings; every other rule is an error.
/// </summary>
public static class ValidationCodes
{
    public const string WF001 = "WF001";
    public const string WF002 = "WF002";
    public const string WF003 = "WF003";
    public const string WF004 = "WF004";
    public const string WF005 = "WF005";
    public const string WF006 = "WF006";
    public const string WF007 = "WF007";
    public const string WF008 = "WF008";
    public const string WF009 = "WF009";
    public const string WF010 = "WF010";
    public const string WF011 = "WF011";
    public const string WF012 = "WF012";
    public const string WF013 = "WF013";
    public const string WF014 = "WF014";
    public const string WF015 = "WF015";
    public const string WF016 = "WF016";
    public const string WF017 = "WF017";
    public const string WF018 = "WF018";
    public const string WF019 = "WF019";
    public const string WF020 = "WF020";
    public const string WF021 = "WF021";

    /// <summary>Every rule in the order of §3.5.</summary>
    public static ValueList<ValidationRule> Rules { get; } =
    [
        new(WF001, ValidationSeverity.Error, "The document is well-formed: schema version, key and owner, codes, keys and names, no duplicate code."),
        new(WF002, ValidationSeverity.Error, "Exactly one start step."),
        new(WF003, ValidationSeverity.Error, "An end step in the main flow and in every branch region."),
        new(WF004, ValidationSeverity.Warning, "A step is not reachable from the start or from its branch start."),
        new(WF005, ValidationSeverity.Error, "An end is reachable from every step."),
        new(WF006, ValidationSeverity.Error, "No endless or over-long chain of automatic moves."),
        new(WF007, ValidationSeverity.Error, "Every reference is known; permission codes and user ids are well-formed."),
        new(WF008, ValidationSeverity.Error, "Each transition fits its trigger and the kind of its step."),
        new(WF009, ValidationSeverity.Error, "Each timer transition has one source; durations are within their bounds."),
        new(WF010, ValidationSeverity.Error, "Each form and each title placeholder is valid."),
        new(WF011, ValidationSeverity.Error, "Each condition, value and duration parses in the context of its place."),
        new(WF012, ValidationSeverity.Error, "No step strands a case."),
        new(WF013, ValidationSeverity.Error, "Effects are known and well-typed."),
        new(WF014, ValidationSeverity.Error, "Fork and call steps are well-formed."),
        new(WF015, ValidationSeverity.Error, "Multi-person steps are well-formed."),
        new(WF016, ValidationSeverity.Error, "Assignment and queue distribution agree."),
        new(WF017, ValidationSeverity.Error, "Decision tables are well-formed."),
        new(WF018, ValidationSeverity.Error, "Job steps have their outcome transitions."),
        new(WF019, ValidationSeverity.Error, "Messages are declared and well-formed."),
        new(WF020, ValidationSeverity.Error, "Escalation chains are well-formed."),
        new(WF021, ValidationSeverity.Warning, "The definition is valid but looks unintended: a long chain, a dead end, an empty group."),
    ];

    /// <summary>Every code in the order of §3.5.</summary>
    public static ValueList<string> All { get; } = Rules.Select(rule => rule.Code).ToValueList();

    /// <summary>The rule of <paramref name="code"/>, or null for a text that is not a rule code.</summary>
    public static ValidationRule? Find(string? code) => Rules.FirstOrDefault(rule => rule.Code == code);

    /// <summary>The title of <paramref name="code"/>; an <see cref="ArgumentException"/> for a text that is not a rule code.</summary>
    public static string TitleOf(string code) => Find(code)?.Title ?? throw new ArgumentException($"'{code}' is not a rule code.", nameof(code));

    /// <summary>The severity §3.5 gives <paramref name="code"/>; an <see cref="ArgumentException"/> for a text that is not a rule code.</summary>
    public static ValidationSeverity SeverityOf(string code) =>
        Find(code)?.Severity ?? throw new ArgumentException($"'{code}' is not a rule code.", nameof(code));
}

/// <summary>One rule of §3.5: its code, the severity of its findings and its one-line title.</summary>
public sealed record ValidationRule(string Code, ValidationSeverity Severity, string Title);
