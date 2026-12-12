namespace Workflow.Domain.Cases;

public enum CaseStatus
{
    Running,
    Completed,
    Cancelled,

    /// <summary>Stopped for a while by an operator: nothing moves until it is resumed.</summary>
    Suspended,
    Faulted,
}

/// <summary>One run of a definition version. Only the engine changes it.</summary>
public sealed class WorkflowCase : BB.Domain.IVersioned
{
    internal WorkflowCase()
    {
    }

    public Guid Id { get; internal set; }

    public string? TraceParent { get; private set; }

    /// <summary>The definition version the case is pinned to for its whole life.</summary>
    public Guid DefinitionId { get; internal set; }

    public string DefinitionKey { get; internal set; } = string.Empty;

    public int DefinitionVersion { get; internal set; }

    public string Owner { get; internal set; } = string.Empty;

    public string? BusinessKey { get; internal set; }

    /// <summary>`key|scope|businessKey` while the case is open, else null: the unique key that allows one open case per business key.</summary>
    public string? OpenSlot { get; internal set; }

    public string Scope { get; internal set; } = "*";

    public CaseStatus Status { get; internal set; }

    public string Step { get; internal set; } = string.Empty;

    public string? PreviousStep { get; internal set; }

    /// <summary>Grows each time the case enters a step, so two visits of one step are told apart.</summary>
    public int StepVisit { get; internal set; }

    public DateTime StepEnteredAt { get; internal set; }

    public string? Outcome { get; internal set; }

    public int Priority { get; internal set; }

    /// <summary>The variables of the case, one JSON object.</summary>
    public string Data { get; internal set; } = "{}";

    /// <summary>Per step code, the people who took a manual action there (JSON); read by `notActorOf`.</summary>
    public string StepActors { get; internal set; } = "{}";

    public Guid? StartedBy { get; internal set; }

    public string? StartedByClient { get; internal set; }

    public DateTime StartedAt { get; internal set; }

    public DateTime? ClosedAt { get; internal set; }

    /// <summary>The sequence of the last history line.</summary>
    public long LastSeq { get; internal set; }

    /// <summary>The sequence of the last published event.</summary>
    public long EventSeq { get; internal set; }

    // The last global sequence observed by a writer that supports independent streams.
    public long StreamCheckpoint { get; internal set; }

    public long CaseEventSeq { get; internal set; }

    public long TaskEventSeq { get; internal set; }

    public long JobEventSeq { get; internal set; }

    /// <summary>The row's concurrency token: grows on every engine write.</summary>
    public long Version { get; internal set; }

    /// <summary>Not closed: running, or suspended for a while.</summary>
    public bool IsOpen => Status is CaseStatus.Running or CaseStatus.Suspended or CaseStatus.Faulted;

    /// <summary>The Kafka key of everything about this case: one partition, so one order.</summary>
    /// <summary>The first case of the tree; a root names itself.</summary>
    public Guid RootCaseId { get; internal set; }

    /// <summary>The case whose fork or call step opened this one.</summary>
    public Guid? ParentCaseId { get; internal set; }

    /// <summary>The branch of the fork that opened the case; none for a root and for a called case.</summary>
    public string? BranchCode { get; internal set; }

    public string? ParentStep { get; internal set; }

    /// <summary>The visit of the parent's step that opened the case: a child of a visit the parent left is not counted.</summary>
    public int ParentStepVisit { get; internal set; }

    /// <summary>A branch of a fork that waits for nobody: it never reports to its parent.</summary>
    public bool Detached { get; internal set; }

    public int Depth { get; internal set; }

    /// <summary>How many arrivals the fork or call step the case stands at waits for.</summary>
    public int JoinExpected { get; internal set; }

    public int JoinArrived { get; internal set; }

    /// <summary>`branches.*` and `calls.*`: what the children of the case reported, as JSON.</summary>
    public string Arrivals { get; internal set; } = "{}";

    /// <summary>The command key of the tree, kept on a child.</summary>
    public string? TreeKey { get; internal set; }

    /// <summary>The people who vote at the multi-person step the case stands at, and the votes so far, as JSON.</summary>
    public string Participants { get; internal set; } = "{}";

    public bool IsRoot => ParentCaseId is null;

    /// <summary>One key for the whole tree: commands and events of its cases keep their order.</summary>
    public string CommandKey => TreeKey ?? DefinitionKey + "|" + (BusinessKey ?? Id.ToString("D"));
}
