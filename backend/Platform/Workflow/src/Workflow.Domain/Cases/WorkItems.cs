namespace Workflow.Domain.Cases;

public enum WorkTaskStatus
{
    Ready,
    Reserved,
    Completed,
    Cancelled,

    /// <summary>Its case is suspended: nobody works it until the case is resumed.</summary>
    Suspended,
}

public enum CandidateKind
{
    User,
    Group,
    Permission,
}

/// <summary>A piece of human work created by a task step.</summary>
public sealed class WorkTask
{
    internal WorkTask()
    {
    }

    public Guid Id { get; internal set; }

    public Guid CaseId { get; internal set; }

    public string DefinitionKey { get; internal set; } = string.Empty;

    public string Step { get; internal set; } = string.Empty;

    public int StepVisit { get; internal set; }

    public string TitleEn { get; internal set; } = string.Empty;

    public string TitleAr { get; internal set; } = string.Empty;

    public string? QueueCode { get; internal set; }

    public WorkTaskStatus Status { get; internal set; }

    /// <summary>The person who holds the task, while it is Reserved.</summary>
    public Guid? Assignee { get; internal set; }

    public DateTime? AssignedAt { get; internal set; }

    /// <summary>True: a candidate must claim the task before acting on it.</summary>
    public bool HolderOnly { get; internal set; }

    /// <summary>True while a task of a push queue has nobody: the distribution round gives it to the next free person.</summary>
    public bool AwaitsAllocation { get; internal set; }

    /// <summary>The code of the transition the task was completed with.</summary>
    public string? Outcome { get; internal set; }

    public Guid? CompletedBy { get; internal set; }

    /// <summary>What the person entered with a vote, as JSON; a vote that does not decide changes no variable.</summary>
    public string? Inputs { get; internal set; }

    /// <summary>The holder who handed the task to the person who holds it now.</summary>
    public Guid? DelegatedBy { get; internal set; }

    public DateTime? CompletedAt { get; internal set; }

    public DateTime? DueAt { get; internal set; }

    public int Priority { get; internal set; }

    public DateTime CreatedAt { get; internal set; }

    public long Version { get; internal set; }

    public ICollection<TaskCandidate> Candidates { get; } = [];

    /// <summary>What the task was before its case was suspended.</summary>
    public WorkTaskStatus? ResumeStatus { get; internal set; }

    public bool IsOpen => Status is WorkTaskStatus.Ready or WorkTaskStatus.Reserved or WorkTaskStatus.Suspended;
}

/// <summary>Who may claim a task: a person, a group (`source:CODE`) or a permission code.</summary>
public sealed class TaskCandidate
{
    internal TaskCandidate()
    {
    }

    /// <summary>The scope of a candidate any membership of the group matches: outside the grammar of a scope.</summary>
    public const string AnyScope = "~";

    public CandidateKind Kind { get; internal set; }

    public string Value { get; internal set; } = string.Empty;

    /// <summary>
    /// For a group of a rule that is `scoped`: the scope of the case, and a membership matches at that scope or at
    /// `*` only. <see cref="AnyScope"/> otherwise: every membership matches.
    /// </summary>
    public string Scope { get; internal set; } = AnyScope;
}

public enum WorkJobStatus
{
    Ready,
    Completed,
    Failed,
    Cancelled,

    /// <summary>An attempt failed; the next one is offered when its wait is over.</summary>
    Waiting,

    /// <summary>A worker took the attempt for a while.</summary>
    Leased,

    /// <summary>No attempt is left and no transition takes the failure: a person has to look at it.</summary>
    Incident,
}

/// <summary>A piece of work a client system does for a job step; it answers with complete or fail.</summary>
public sealed class WorkJob
{
    internal WorkJob()
    {
    }

    public Guid Id { get; internal set; }

    public Guid CaseId { get; internal set; }

    public string Step { get; internal set; } = string.Empty;

    public int StepVisit { get; internal set; }

    public string JobType { get; internal set; } = string.Empty;

    public string Input { get; internal set; } = "{}";

    public WorkJobStatus Status { get; internal set; }

    public int Attempt { get; internal set; }

    public string? Result { get; internal set; }

    public string? ErrorCode { get; internal set; }

    public string? LastError { get; internal set; }

    public DateTime DeadlineAt { get; internal set; }

    public DateTime CreatedAt { get; internal set; }

    public DateTime? CompletedAt { get; internal set; }

    public long Version { get; internal set; }

    public const string ParkedCompleted = "Completed";
    public const string ParkedFailedRetry = "FailedRetry";
    public const string ParkedFailedFinal = "FailedFinal";

    /// <summary>How many more attempts a failure may ask for.</summary>
    public int RetriesLeft { get; internal set; }

    /// <summary>When the next attempt is offered, while the job waits between two attempts.</summary>
    public DateTime? NextAttemptAt { get; internal set; }

    /// <summary>The worker that took the attempt, the proof it holds and until when.</summary>
    public string? LeaseOwner { get; internal set; }

    public Guid? LeaseToken { get; internal set; }

    public DateTime? LeaseUntil { get; internal set; }

    /// <summary>An outcome reported while the case was suspended; it is applied when the case is resumed.</summary>
    public string? Parked { get; internal set; }

    public bool IsOpen => Status is WorkJobStatus.Ready or WorkJobStatus.Waiting or WorkJobStatus.Leased or WorkJobStatus.Incident;
}

public enum HistoryKind
{
    CaseOpened,
    StepChanged,
    VariablesChanged,
    TaskClaimed,
    TaskAllocated,
    TaskReleased,
    JobAttemptFailed,
    TaskOverdue,
    MessageApplied,
    MessageKept,
    TimerSkipped,
    ArrivalCounted,
    ArrivalDiscarded,
    VoteRecorded,
    TaskDelegated,
    TaskReassigned,
    TaskEscalated,
    CaseSuspended,
    CaseResumed,
    OperatorMoved,
    IncidentOpened,
    IncidentResolved,
    JobOutcomeDeferred,
    CaseCancelled,
    CaseClosed,
    VersionChanged,
}

/// <summary>One line of the case's record. Append-only; ordered by <see cref="Seq"/>, never by time.</summary>
public sealed class HistoryEntry
{
    internal HistoryEntry()
    {
    }

    public Guid Id { get; internal set; }

    public Guid CaseId { get; internal set; }

    public long Seq { get; internal set; }

    public HistoryKind Kind { get; internal set; }

    public string? Transition { get; internal set; }

    public string? FromStep { get; internal set; }

    public string? ToStep { get; internal set; }

    public string? TriggerKind { get; internal set; }

    public Guid? ActorId { get; internal set; }

    public string? Client { get; internal set; }

    public Guid? TaskId { get; internal set; }

    /// <summary>The other row the line is about (a job).</summary>
    public Guid? RefId { get; internal set; }

    /// <summary>The other person of the line: the new or the previous holder.</summary>
    public Guid? Subject { get; internal set; }

    public string? CommentText { get; internal set; }

    public string? ReasonCode { get; internal set; }

    /// <summary>The inputs of a manual action, JSON; sensitive values masked.</summary>
    public string? Inputs { get; internal set; }

    /// <summary>The kind's own values, one flat JSON object.</summary>
    public string? Details { get; internal set; }

    public DateTime At { get; internal set; }
}

public enum TimerKind
{
    /// <summary>Fires a timer transition of the step.</summary>
    Transition,

    /// <summary>Marks a task overdue at its due time.</summary>
    TaskDue,

    /// <summary>Fires one entry of a task's escalation chain; the reference is the index of the entry.</summary>
    Escalation,

    /// <summary>An attempt of a job ran out of time; the reference is the job and the attempt.</summary>
    JobTimeout,

    /// <summary>The wait before the next attempt of a job is over; the reference is the job and the attempt.</summary>
    JobRetry,

    /// <summary>
    /// The case goes on after its tree was resumed: what waited for it meanwhile is applied, in a command of its own.
    /// It belongs to the case, not to a visit of a step, and a case has at most one that is pending or held.
    /// </summary>
    Continue,
}

public enum TimerStatus
{
    Pending,
    Fired,
    Cancelled,
    Failed,

    /// <summary>Its case is suspended: the time left is kept and counts again after the resume.</summary>
    Held,
}

/// <summary>Something the engine does later, at <see cref="DueAt"/>. Any pod may fire it; the case's row version lets one win.</summary>
public sealed class WorkTimer
{
    internal WorkTimer()
    {
    }

    public Guid Id { get; internal set; }

    public Guid CaseId { get; internal set; }

    public Guid? TaskId { get; internal set; }

    public TimerKind Kind { get; internal set; }

    /// <summary>The transition code, or the task id.</summary>
    public string Ref { get; internal set; } = string.Empty;

    /// <summary>The visit of the step that armed the timer; a timer of a visit the case has left never fires.</summary>
    public int StepVisit { get; internal set; }

    public DateTime DueAt { get; internal set; }

    public TimerStatus Status { get; internal set; }

    public int Attempts { get; internal set; }

    public string? LastError { get; internal set; }

    /// <summary>The worker round that holds the timer until <see cref="LeaseUntil"/>; no other pod fires it meanwhile.</summary>
    public string? LeaseOwner { get; internal set; }

    public DateTime? LeaseUntil { get; internal set; }

    public DateTime CreatedAt { get; internal set; }

    public long Version { get; internal set; }

    /// <summary>The time that was left when the case was suspended, in seconds; negative when the timer was overdue.</summary>
    public long? RemainingSeconds { get; internal set; }

    /// <summary>True: the time to <see cref="DueAt"/> is counted in working hours on the case's calendar.</summary>
    public bool BusinessTime { get; internal set; }

    public bool IsPending => Status == TimerStatus.Pending;

    public bool IsHeld => Status == TimerStatus.Held;

    /// <summary>
    /// True while the worker round of this claim holds the timer: the claim is the one written on the row, and its
    /// lease has not run out. A round that lost its claim, to time or to another round, changes nothing.
    /// </summary>
    public bool IsHeldBy(string claim, DateTime now) => LeaseOwner == claim && LeaseUntil >= now;

    /// <summary>True when one more failed attempt is the last one allowed.</summary>
    public bool IsLastAttempt(int maxAttempts) => Attempts + 1 >= maxAttempts;

    /// <summary>After a failed attempt that is not the last allowed one: try again later, each time after a longer wait.</summary>
    public void Postpone(DateTime now, TimeSpan backoff, TimeSpan maxBackoff, string error)
    {
        Attempts++;
        LastError = error is { Length: > 2000 } ? error[..2000] : error;
        var wait = backoff * Math.Pow(2, Math.Min(Attempts - 1, 20));
        DueAt = now + (wait < maxBackoff ? wait : maxBackoff);
        LeaseOwner = null;
        LeaseUntil = null;
        Version++;
    }

    /// <summary>
    /// The last allowed attempt failed: the timer is tried no more. Only the engine calls this, in the command that
    /// also opens the incident, so a failed timer always has the incident an operator resolves.
    /// </summary>
    internal void GiveUp(string? error)
    {
        Attempts++;
        LastError = error is { Length: > 2000 } ? error[..2000] : error;
        Status = TimerStatus.Failed;
        LeaseOwner = null;
        LeaseUntil = null;
        Version++;
    }
}

/// <summary>
/// A message that arrived before a step waited for it and that its declaration says to keep. It belongs to a case,
/// or to a business key while no case exists; it is offered again when a waiting step is entered.
/// </summary>
public sealed class KeptMessage
{
    internal KeptMessage()
    {
    }

    public Guid Id { get; internal set; }

    public Guid MessageId { get; internal set; }

    public string Name { get; internal set; } = string.Empty;

    public Guid? CaseId { get; internal set; }

    public string DefinitionKey { get; internal set; } = string.Empty;

    public string Scope { get; internal set; } = "*";

    public string? BusinessKey { get; internal set; }

    public string Payload { get; internal set; } = "{}";

    public DateTime ReceivedAt { get; internal set; }

    /// <summary>When a kept message is dropped. Null for a parked one: it waits for its case as long as it takes.</summary>
    public DateTime? ExpiresAt { get; internal set; }

    /// <summary>
    /// The case a parked message waits for: it was accepted while that case was suspended at a step that waits for
    /// it, and only that case takes it, when it goes on. Null for a kept message, which any case of the tree may take.
    /// </summary>
    public Guid? ParkedFor { get; internal set; }

    public bool IsParked => ParkedFor is not null;

    /// <summary>A message kept for a business key that has no open case yet.</summary>
    public static KeptMessage ForKey(Guid messageId, string name, string definitionKey, string scope, string businessKey, string payload, DateTime now, TimeSpan keepFor) => new()
    {
        Id = Guid.NewGuid(),
        MessageId = messageId,
        Name = name,
        DefinitionKey = definitionKey,
        Scope = scope,
        BusinessKey = businessKey,
        Payload = payload,
        ReceivedAt = now,
        ExpiresAt = now + keepFor,
    };
}

/// <summary>
/// A request that was applied once (`msg:&lt;message id&gt;`, `cmd:&lt;client&gt;:&lt;command id&gt;`,
/// `http:&lt;hash&gt;`): a second delivery of it changes nothing.
/// </summary>
public sealed class AppliedRequest(string requestKey, DateTime appliedAt)
{
    public string RequestKey { get; private set; } = requestKey;

    public DateTime AppliedAt { get; private set; } = appliedAt;

    /// <summary>The case the request was applied to, when a repeat is answered with that case as it stands.</summary>
    public Guid? CaseId { get; init; }
}

public enum IncidentKind
{
    /// <summary>A data error refused a trigger.</summary>
    MoveFailed,

    /// <summary>A task has nobody who may take it.</summary>
    NobodyResolved,

    /// <summary>A job failed and has no attempt left.</summary>
    JobRetriesExhausted,

    /// <summary>A timer failed too many times and was given up.</summary>
    TimerFailing,
}

public enum IncidentStatus
{
    Open,
    Resolved,
}

/// <summary>Something that stopped a case, a task, a job or a timer, and that a person has to look at.</summary>
public sealed class Incident
{
    internal Incident()
    {
    }

    public Guid Id { get; internal set; }

    public Guid CaseId { get; internal set; }

    public IncidentKind Kind { get; internal set; }

    /// <summary>The data error behind a failed move; none for the other kinds.</summary>
    public string? Cause { get; internal set; }

    public string Step { get; internal set; } = string.Empty;

    public int StepVisit { get; internal set; }

    /// <summary>The task, job or timer the incident is about.</summary>
    public Guid? RefId { get; internal set; }

    public string? Details { get; internal set; }

    /// <summary>How many times the same thing happened while the incident was open.</summary>
    public int Occurrences { get; internal set; }

    public DateTime FirstSeenAt { get; internal set; }

    public DateTime LastSeenAt { get; internal set; }

    public IncidentStatus Status { get; internal set; }

    /// <summary>How it ended: Resolved, Repaired, StepLeft or CaseClosed.</summary>
    public string? Resolution { get; internal set; }

    public DateTime? ResolvedAt { get; internal set; }

    public Guid? ResolvedBy { get; internal set; }

    public long Version { get; internal set; }

    public bool IsOpen => Status == IncidentStatus.Open;
}
