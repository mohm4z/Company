using Workflow.Domain.Data;
using Workflow.Domain.Definitions.Model;

namespace Workflow.Domain.Definitions.Validation;

/// <summary>
/// Everything the rules of docs/WORKFLOW-PLAN.md §3.5 need from outside the document. The caller of
/// <c>DefinitionValidator.Validate(document, catalog)</c> loads it; the validator itself reads nothing else, so it
/// stays pure. A plain value: a test fills it by hand, starting from <see cref="Empty"/>.
/// <code>
/// var catalog = ValidationCatalog.Empty with
/// {
///     Groups = [new("buying", "FINANCE", 1)],
///     PublishedDefinitionKeys = ["people.balance-check"],
/// };
/// </code>
/// </summary>
public sealed record ValidationCatalog
{
    /// <summary>The owner that stands for every client system in a calendar and in a setting.</summary>
    public const string AnyOwner = "*";

    /// <summary>Nothing outside the document exists, and the three limits have the defaults of §6.7.</summary>
    public static ValidationCatalog Empty { get; } = new();

    /// <summary>The calendars that exist (WF007: <c>calendar</c>). Read through <see cref="HasCalendar"/>.</summary>
    public ValueList<CatalogCalendar> Calendars { get; init; } = [];

    /// <summary>
    /// The setting rows of the definition's owner and of <c>*</c>, at every scope (WF007: a setting is known; WF009: a
    /// setting-based duration resolves at <c>*</c> and at every scope that overrides it; WF011: the type of
    /// <c>settings.&lt;key&gt;</c>). Read through <see cref="FindSetting"/> and <see cref="ScopesOfSetting"/>.
    /// </summary>
    public ValueList<CatalogSetting> Settings { get; init; } = [];

    /// <summary>The definition keys that have a published version at any scope (WF007, WF014: the definition a <c>call</c> names).</summary>
    public ValueList<string> PublishedDefinitionKeys { get; init; } = [];

    /// <summary>
    /// The versions a <c>call</c> may name by number (WF014): of each called key, the numbers that are published or
    /// retired at some scope. A draft is no version a case can enter. Read through <see cref="HasDefinitionVersion"/>.
    /// </summary>
    public ValueList<CatalogVersion> DefinitionVersions { get; init; } = [];

    /// <summary>The directory groups with the number of their members at publish time (WF021: a group with no member). Read through <see cref="MembersOf"/>.</summary>
    public ValueList<CatalogGroup> Groups { get; init; } = [];

    /// <summary><c>Workflow:Engine:MaxAutomaticSteps</c> (WF006: an unconditional automatic chain longer than this).</summary>
    public int MaxAutomaticSteps { get; init; } = 64;

    /// <summary><c>Workflow:Definitions:ChainWarningSteps</c> (WF021: an automatic chain longer than this).</summary>
    public int ChainWarningSteps { get; init; } = 8;

    /// <summary><c>Workflow:Definitions:ChainAnalysisBudget</c> (WF021: the chain analysis stops after this many paths).</summary>
    public int ChainAnalysisBudget { get; init; } = 20000;

    /// <summary>
    /// True when the calendar <paramref name="code"/> exists for a definition of <paramref name="owner"/> (§3.0): a
    /// calendar of the owner, else one of <c>*</c>; the calendar <c>default</c> always exists, because it falls back to
    /// the configured one.
    /// </summary>
    public bool HasCalendar(string owner, string code) =>
        code == DefinitionDocument.DefaultCalendar
        || Calendars.Any(calendar => calendar.Code == code && (calendar.Owner == owner || calendar.Owner == AnyOwner));

    /// <summary>
    /// The value of the setting <paramref name="key"/> for a definition of <paramref name="owner"/> and a case of
    /// <paramref name="scope"/>, by the lookup of §3.0: (owner, key, scope) → (owner, key, <c>*</c>) →
    /// (<c>*</c>, key, scope) → (<c>*</c>, key, <c>*</c>). Null when no row answers.
    /// </summary>
    public DataValue? FindSetting(string owner, string key, string scope) =>
        Row(owner, key, scope)
        ?? Row(owner, key, DefinitionFormats.DefaultScope)
        ?? Row(AnyOwner, key, scope)
        ?? Row(AnyOwner, key, DefinitionFormats.DefaultScope);

    /// <summary>
    /// The scopes at which the setting <paramref name="key"/> has a row of its own for a definition of
    /// <paramref name="owner"/> (a row of the owner or of <c>*</c>), <c>*</c> first when it is one of them. These are
    /// the scopes WF009 resolves a setting-based duration at.
    /// </summary>
    public ValueList<string> ScopesOfSetting(string owner, string key) =>
        Settings
            .Where(setting => setting.Key == key && (setting.Owner == owner || setting.Owner == AnyOwner))
            .Select(setting => setting.Scope)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(scope => scope == DefinitionFormats.DefaultScope ? 0 : 1)
            .ThenBy(scope => scope, StringComparer.Ordinal)
            .ToValueList();

    /// <summary>True when <paramref name="key"/> has a published version at any scope.</summary>
    public bool HasPublishedDefinition(string key) => PublishedDefinitionKeys.Contains(key, StringComparer.Ordinal);

    /// <summary>True when version <paramref name="version"/> of <paramref name="key"/> is published or retired at some scope.</summary>
    public bool HasDefinitionVersion(string key, int version) => DefinitionVersions.Contains(new CatalogVersion(key, version));

    /// <summary>
    /// The variables the definitions this document calls declare <c>sensitive</c> (WF013): what a call hands over, and
    /// what it hands back, keeps its secrecy across the two definitions. Read through <see cref="IsSensitive"/>.
    /// </summary>
    public ValueList<CatalogSensitive> SensitiveVariables { get; init; } = [];

    /// <summary>True when the called definition <paramref name="definitionKey"/> declares <paramref name="variable"/> sensitive.</summary>
    public bool IsSensitive(string definitionKey, string variable) =>
        SensitiveVariables.Any(entry => entry.DefinitionKey == definitionKey && entry.Variable == variable);

    /// <summary>
    /// The number of members of the group <paramref name="code"/> of <paramref name="source"/>; 0 for a group the
    /// directory does not know.
    /// </summary>
    public int MembersOf(string source, string code) =>
        Groups.Where(group => group.Source == source && group.Code == code).Sum(group => group.MemberCount);

    private DataValue? Row(string owner, string key, string scope) =>
        Settings.FirstOrDefault(setting => setting.Owner == owner && setting.Key == key && setting.Scope == scope)?.Value;
}

/// <summary>A calendar that exists: its owner (a client code or <c>*</c>) and its code. A calendar has no scope.</summary>
public sealed record CatalogCalendar(string Owner, string Code);

/// <summary>One setting row: its owner (a client code or <c>*</c>), its key, its scope (<c>*</c> for the default scope) and its value.</summary>
public sealed record CatalogSetting(string Owner, string Key, string Scope, DataValue Value);

/// <summary>A variable that a called definition declares sensitive.</summary>
public sealed record CatalogSensitive(string DefinitionKey, string Variable);

/// <summary>One version of a definition a case can enter: published or retired.</summary>
public sealed record CatalogVersion(string DefinitionKey, int Version);

/// <summary>A directory group: the source that wrote it (a client code), its code and how many people are members, at any scope.</summary>
public sealed record CatalogGroup(string Source, string Code, int MemberCount);
