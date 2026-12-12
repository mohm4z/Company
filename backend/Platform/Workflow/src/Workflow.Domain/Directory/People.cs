namespace Workflow.Domain.Directory;

/// <summary>A person the engine can give work to, as the client systems describe them.</summary>
public sealed class Person(Guid subject, string? displayName, DateTime updatedAt)
{
    public Guid Subject { get; private set; } = subject;

    public string? DisplayName { get; set; } = displayName;

    public bool Active { get; set; } = true;

    public DateTime? InactiveSince { get; set; }

    public DateTime? AwayFrom { get; set; }

    public DateTime? AwayUntil { get; set; }

    public Guid? Deputy { get; set; }

    public DateTime UpdatedAt { get; set; } = updatedAt;
}

/// <summary>A person is in a group, as the client system <see cref="Source"/> wrote it.</summary>
public sealed class GroupMembership(string source, Guid subject, string groupCode, string scope)
{
    public string Source { get; private set; } = source;

    public Guid Subject { get; private set; } = subject;

    public string GroupCode { get; private set; } = groupCode;

    public string Scope { get; private set; } = scope;

    /// <summary>The group as rules and task candidates name it.</summary>
    public string Qualified => Source + ":" + GroupCode;
}

/// <summary>The manager of a person for one relation (`line` by default), as a client system wrote it.</summary>
public sealed class ManagerRelation(string source, Guid subject, string relation, Guid manager)
{
    public string Source { get; private set; } = source;

    public Guid Subject { get; private set; } = subject;

    public string Relation { get; private set; } = relation;

    public Guid Manager { get; set; } = manager;
}
