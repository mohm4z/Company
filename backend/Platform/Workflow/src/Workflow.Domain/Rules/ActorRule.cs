using System.Diagnostics.CodeAnalysis;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;

namespace Workflow.Domain.Rules;

/// <summary>
/// An actor rule of §3.3 as it is written: the union of its parts. Used by <c>access</c>, a queue's <c>audience</c>, a
/// task's <c>actors</c> and <c>fallback</c>, <c>rights.allow</c>, an escalation's <c>to</c> and <c>notify</c>.
/// Every part is null when the document did not write it. Syntax only: resolving people is the directory's work.
/// </summary>
public sealed record ActorRule
{
    /// <summary>Explicit people, in document order: a user id, or a field that holds one id or an array of ids.</summary>
    public ValueList<ActorUser>? Users { get; init; }

    /// <summary>Directory groups, in document order.</summary>
    public ValueList<GroupRef>? Groups { get; init; }

    /// <summary>True: a group membership counts at the case's scope or at <c>*</c> only (§3.0).</summary>
    public bool? Scoped { get; init; }

    /// <summary>A platform permission code the caller must hold. It tests a caller; it lists nobody.</summary>
    public string? Permission { get; init; }

    public ManagerOf? ManagerOf { get; init; }

    /// <summary>True: the person who started the root case.</summary>
    public bool? Starter { get; init; }

    /// <summary>True: the holder of the entry's task — only in an escalation entry and in a <c>notify</c> effect of a task action (WF013).</summary>
    public bool? Holder { get; init; }

    /// <summary><see cref="Scoped"/>, false when not written: any membership matches.</summary>
    public bool EffectiveScoped => Scoped ?? false;

    /// <summary>True when <c>"starter": true</c> is written.</summary>
    public bool HasStarter => Starter == true;

    /// <summary>The stored group identities accepted by this rule at the given case scope.</summary>
    public IEnumerable<string> GroupKeys(string owner, string scope)
    {
        foreach (var group in Groups.OrEmpty())
        {
            var name = group.Qualified(owner);
            if (!EffectiveScoped)
            {
                yield return name;
                continue;
            }

            yield return name + "@*";
            if (scope != "*")
            {
                yield return name + "@" + scope;
            }
        }
    }

    /// <summary>True when <c>"holder": true</c> is written.</summary>
    public bool HasHolder => Holder == true;

    /// <summary>
    /// True when the rule can list people (§3.3): it has at least one of <c>users</c> (not empty), <c>groups</c> (not
    /// empty), <c>managerOf</c> or <c>starter</c>. A rule made of <c>permission</c> alone is not enumerable.
    /// </summary>
    public bool IsEnumerable => Users is { Count: > 0 } || Groups is { Count: > 0 } || ManagerOf is not null || HasStarter;

    /// <summary><see cref="IsEnumerable"/>, or <c>holder</c>: the test for an escalation <c>to</c> and for a <c>notify</c> effect of a task action.</summary>
    public bool IsEnumerableWithHolder => IsEnumerable || HasHolder;
}

/// <summary>One entry of <c>users</c>: <see cref="LiteralUser"/> or <see cref="ReferenceUser"/>.</summary>
public abstract record ActorUser
{
    private protected ActorUser()
    {
    }
}

/// <summary>A person named in the document. The parser gives the id as the platform stores it: a GUID in lower-case <c>D</c> text (A10).</summary>
public sealed record LiteralUser(string Subject) : ActorUser;

/// <summary><c>{ "$": "vars.managerId" }</c>: a field that holds one id or an array of ids when the rule is resolved.</summary>
public sealed record ReferenceUser(FieldPath Path) : ActorUser;

/// <summary>
/// A directory group as an actor rule writes it: <c>FINANCE</c> (read in the source of the definition's owner) or
/// <c>hr:LINE_MANAGERS</c> (another source).
/// </summary>
public sealed record GroupRef
{
    public GroupRef(string? source, string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        Source = source;
        Code = code;
    }

    /// <summary>The source written before the colon; null for a bare code.</summary>
    public string? Source { get; }

    public string Code { get; }

    /// <summary>Reads <c>CODE</c> or <c>source:CODE</c>. Never throws: false when the source is not a client code or the code not a code.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out GroupRef? group)
    {
        group = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var colon = text.IndexOf(':', StringComparison.Ordinal);
        var source = colon < 0 ? null : text[..colon];
        var code = colon < 0 ? text : text[(colon + 1)..];
        if ((source is not null && !DefinitionFormats.IsClientCode(source)) || !DefinitionFormats.IsCode(code))
        {
            return false;
        }

        group = new GroupRef(source, code);
        return true;
    }

    /// <summary><see cref="Source"/>, or <paramref name="owner"/> for a bare code: the source the group is read in.</summary>
    public string EffectiveSource(string owner) => Source ?? owner;

    /// <summary>The group as a candidate row and <c>actor.groups</c> write it: <c>&lt;source&gt;:&lt;CODE&gt;</c>, the owner's source written out.</summary>
    public string Qualified(string owner) => EffectiveSource(owner) + ":" + Code;

    /// <summary>The group as the document writes it: <c>FINANCE</c> or <c>hr:LINE_MANAGERS</c>.</summary>
    public override string ToString() => Source is null ? Code : Source + ":" + Code;
}

/// <summary>
/// <c>"managerOf"</c>: the manager of a person. The document writes <c>"starter"</c>, <c>"holder"</c> or
/// <c>{ "of": …, "relation": "line", "source": "hr" }</c>; the short form is the long one with nothing but <c>of</c>.
/// </summary>
public sealed record ManagerOf
{
    /// <summary>The relation read when the document writes none.</summary>
    public const string DefaultRelation = "line";

    public required ManagerOfSubject Of { get; init; }

    public string? Relation { get; init; }

    public string? Source { get; init; }

    /// <summary><see cref="Relation"/>, <c>line</c> when not written.</summary>
    public string EffectiveRelation => Relation ?? DefaultRelation;

    /// <summary><see cref="Source"/>, or <paramref name="owner"/> when not written: the source <c>PERSON_MANAGERS</c> is read in.</summary>
    public string EffectiveSource(string owner) => Source ?? owner;
}

/// <summary>Whose manager: <see cref="StarterSubject"/>, <see cref="HolderSubject"/> or <see cref="ReferenceSubject"/>.</summary>
public abstract record ManagerOfSubject
{
    private protected ManagerOfSubject()
    {
    }

    /// <summary><c>"starter"</c>.</summary>
    public static ManagerOfSubject Starter => StarterSubject.Instance;

    /// <summary><c>"holder"</c>.</summary>
    public static ManagerOfSubject Holder => HolderSubject.Instance;
}

/// <summary>The person who started the root case.</summary>
public sealed record StarterSubject : ManagerOfSubject
{
    public static StarterSubject Instance { get; } = new();
}

/// <summary>The holder of the entry's task — only in an escalation entry and in a <c>notify</c> effect of a task action (WF013).</summary>
public sealed record HolderSubject : ManagerOfSubject
{
    public static HolderSubject Instance { get; } = new();
}

/// <summary><c>{ "$": "vars.x" }</c>: the person a field holds.</summary>
public sealed record ReferenceSubject(FieldPath Path) : ManagerOfSubject;
