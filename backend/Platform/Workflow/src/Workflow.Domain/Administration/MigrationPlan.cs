namespace Workflow.Domain.Administration;

public enum MigrationStatus
{
    /// <summary>Checked and counted; nothing moved yet.</summary>
    Planned,

    /// <summary>The migration round moves its cases, a batch at a time.</summary>
    Running,

    /// <summary>No open case is left on the version it moves from, apart from the ones it refused.</summary>
    Completed,

    /// <summary>Stopped by an operator; the cases already moved stay moved.</summary>
    Cancelled,
}

/// <summary>
/// A plan to move the running cases of one version of a definition to another version of it: which steps changed
/// their code, what the check found, and how far the move has come.
/// </summary>
public sealed class MigrationPlan(
    Guid id,
    string definitionKey,
    string scope,
    Guid fromDefinitionId,
    int fromVersion,
    Guid toDefinitionId,
    int toVersion,
    string stepMap,
    DateTime createdAt)
{
    public Guid Id { get; private set; } = id;

    public string DefinitionKey { get; private set; } = definitionKey;

    public string Scope { get; private set; } = scope;

    public Guid FromDefinitionId { get; private set; } = fromDefinitionId;

    public int FromVersion { get; private set; } = fromVersion;

    public Guid ToDefinitionId { get; private set; } = toDefinitionId;

    public int ToVersion { get; private set; } = toVersion;

    /// <summary>A JSON object: the code of a step in the version the cases leave, to its code in the version they go to.</summary>
    public string StepMap { get; private set; } = stepMap;

    public MigrationStatus Status { get; set; }

    /// <summary>The trees the check looked at, and how many of them could move, when the plan was made.</summary>
    public int Checked { get; set; }

    public int Movable { get; set; }

    /// <summary>The trees moved so far, and the ones refused.</summary>
    public int Moved { get; set; }

    public int Refused { get; set; }

    public DateTime CreatedAt { get; private set; } = createdAt;

    public Guid? CreatedBy { get; set; }

    public DateTime? StartedAt { get; set; }

    public Guid? StartedBy { get; set; }

    public DateTime? FinishedAt { get; set; }

    public long RowVersion { get; set; }
}

/// <summary>A tree a plan could not move, and why. It stays on its version; a later plan may move it.</summary>
public sealed class MigrationRefusal(Guid planId, Guid rootCaseId, string reason, DateTime at)
{
    public const int ReasonLength = 1000;

    public Guid PlanId { get; private set; } = planId;

    public Guid RootCaseId { get; private set; } = rootCaseId;

    public string Reason { get; private set; } = reason;

    public DateTime At { get; private set; } = at;
}
