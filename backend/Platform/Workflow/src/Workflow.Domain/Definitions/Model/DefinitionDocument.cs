using Workflow.Domain.Data;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions.Model;

/// <summary>The life of a definition version (docs/plans/WORKFLOW-PLAN.md §4 <c>DEFINITIONS.STATUS</c>). Never written in the document.</summary>
public enum DefinitionStatus
{
    Draft,
    Published,
    Retired,
}

/// <summary>
/// One definition document (docs/plans/WORKFLOW-PLAN.md §3.1, <c>schemaVersion</c> 1) as it is written. The whole model is
/// immutable and compares by content. A property the document may omit is nullable, and null means "not written": the
/// parser never applies a default. Where the plan gives a default, a member named <c>Effective…</c> beside the raw
/// value returns the value in force. Lists and maps keep the order of the document.
/// </summary>
public sealed record DefinitionDocument
{
    /// <summary>The schema version this code writes.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The calendar of a definition that names none (§3.0).</summary>
    public const string DefaultCalendar = "default";

    /// <summary>The schema versions the parser reads.</summary>
    public static ValueList<int> SupportedSchemaVersions { get; } = [CurrentSchemaVersion];

    public required int SchemaVersion { get; init; }

    /// <summary><c>&lt;owner&gt;.&lt;name&gt;</c>. That it starts with <see cref="Owner"/> is checked at import and by WF001, not by the parser.</summary>
    public required string Key { get; init; }

    /// <summary>The client system that owns the process.</summary>
    public required string Owner { get; init; }

    public required BilingualText Name { get; init; }

    /// <summary>The readable label of a case; each language may hold placeholders (<see cref="TitleTemplate"/>).</summary>
    public BilingualText? CaseTitle { get; init; }

    public string? Calendar { get; init; }

    public DefinitionAccess? Access { get; init; }

    /// <summary>The declared data of a case, by variable key.</summary>
    public OrderedMap<VariableDeclaration>? Variables { get; init; }

    public ValueList<QueueDeclaration>? Queues { get; init; }

    /// <summary>The reason lists, by list code.</summary>
    public OrderedMap<ValueList<Reason>>? ReasonLists { get; init; }

    public ValueList<DecisionTable>? Decisions { get; init; }

    public ValueList<MessageDeclaration>? Messages { get; init; }

    public required ValueList<Step> Steps { get; init; }

    public required ValueList<Transition> Transitions { get; init; }

    /// <summary>Designer coordinates: free-form, never semantic, left out of the hash.</summary>
    public DataValue? Layout { get; init; }

    /// <summary><see cref="Calendar"/>, <c>default</c> when not written.</summary>
    public string EffectiveCalendar => Calendar ?? DefaultCalendar;
}

/// <summary>A name or a title in the two languages of the platform; both are always written.</summary>
public sealed record BilingualText(string En, string Ar);

/// <summary>
/// <c>"access"</c>: who may start, read and administer the cases of the definition, and which other client systems may
/// send commands for it. Each part is optional; what its absence means is in §3.1.
/// </summary>
public sealed record DefinitionAccess
{
    /// <summary>Who may start a case; not written = every caller who passes the endpoint.</summary>
    public ActorRule? Start { get; init; }

    /// <summary>Who may read every case of the definition; not written = nobody beyond §6.1.</summary>
    public ActorRule? Read { get; init; }

    /// <summary>Narrows <c>Workflow.Tasks.Administer</c>; not written = every holder of that permission.</summary>
    public ActorRule? Administer { get; init; }

    /// <summary>Other client systems allowed to send commands for this definition.</summary>
    public ValueList<string>? Clients { get; init; }
}
