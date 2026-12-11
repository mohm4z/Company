using System.Collections.Frozen;
using System.Globalization;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Engine;

/// <summary>The person who acts, with the groups (`source:CODE`) and permission codes the rules may ask for.</summary>
public sealed record Actor(Guid Id, IReadOnlySet<string> Groups, IReadOnlySet<string> Permissions)
{
    /// <summary>The memberships with their scope, as `source:CODE|scope`. Unless given, every group counts at `*`.</summary>
    public IReadOnlySet<string> Memberships { get; init; } = Groups.Select(group => group + "|" + Definition.DefaultScope).ToFrozenSet(StringComparer.Ordinal);

    public static Actor Of(Guid id, params string[] groups) =>
        new(id, groups.ToFrozenSet(StringComparer.Ordinal), FrozenSet<string>.Empty);

    /// <summary>A person with the memberships the directory holds, each at its scope.</summary>
    public static Actor Of(Guid id, IEnumerable<(string Group, string Scope)> memberships, IReadOnlySet<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(memberships);
        var rows = memberships.ToList();
        return new(id, rows.Select(row => row.Group).ToFrozenSet(StringComparer.Ordinal), permissions)
        {
            Memberships = rows.Select(row => row.Group + "|" + row.Scope).ToFrozenSet(StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// True when the person is in the group. With a scope (a rule that is `scoped`) only a membership at that scope
    /// or at `*` counts; with none, or <see cref="TaskCandidate.AnyScope"/>, any membership does.
    /// </summary>
    public bool In(string group, string? scope = null) =>
        scope is null or TaskCandidate.AnyScope
            ? Groups.Contains(group)
            : Memberships.Contains(group + "|" + scope) || Memberships.Contains(group + "|" + Definition.DefaultScope);

    /// <summary>The scopes at which the person is in the group.</summary>
    public IEnumerable<string> ScopesOf(string group) =>
        Memberships.Where(membership => membership.StartsWith(group + "|", StringComparison.Ordinal)).Select(membership => membership[(group.Length + 1)..]);
}

/// <summary>One row of the directory: the manager of a person for a relation, as a client system wrote it.</summary>
public sealed record ManagerLink(Guid Subject, string Source, string Relation, Guid Manager);

/// <summary>Everything one command gives the engine besides the case.</summary>
public sealed class EngineContext
{
    public required CompiledDefinition Definition { get; init; }

    public required Guid DefinitionId { get; init; }

    public required int DefinitionVersion { get; init; }

    public required DateTime Now { get; init; }

    public int MaxAutomaticSteps { get; init; } = 64;

    public TimeSpan JobTimeout { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How long a kept message waits when its declaration gives no `keepFor`.</summary>
    public TimeSpan KeepMessagesFor { get; init; } = TimeSpan.FromDays(7);

    private readonly List<ManagerLink> _managers = [];
    private readonly HashSet<Guid> _managersMissing = [];
    private HashSet<Guid>? _managersOf;

    /// <summary>The manager links the rules read; see <see cref="ManagersOf"/>.</summary>
    public IReadOnlyList<ManagerLink> Managers
    {
        get => _managers;
        init => _managers = [.. value];
    }

    /// <summary>The people whose links <see cref="Managers"/> holds. Null: it holds every link a rule can ask for.</summary>
    public IReadOnlySet<Guid>? ManagersOf
    {
        get => _managersOf;
        init => _managersOf = value is null ? null : [.. value];
    }

    /// <summary>
    /// The people whose manager a rule asked for while their links were not loaded: a rule can name a person through
    /// the data of the case. The caller loads their links (<see cref="AddManagers"/>) and asks again.
    /// </summary>
    public IReadOnlyCollection<Guid> ManagersMissing => _managersMissing;

    public void AddManagers(IReadOnlyCollection<Guid> subjects, IEnumerable<ManagerLink> links)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        _managers.AddRange(links);
        (_managersOf ??= []).UnionWith(subjects);
        _managersMissing.ExceptWith(subjects);
    }

    internal void MissManagersOf(Guid subject)
    {
        if (_managersOf is { } known && !known.Contains(subject))
        {
            _managersMissing.Add(subject);
        }
    }

    /// <summary>The other definitions the cases of the tree are pinned to, by id.</summary>
    public IReadOnlyDictionary<Guid, PinnedDefinition> Pinned { get; init; } = new Dictionary<Guid, PinnedDefinition>();

    /// <summary>
    /// The published definitions a call step may open: by key for the live version, by `key@n` for a numbered one.
    /// </summary>
    public IReadOnlyDictionary<string, PinnedDefinition> Callable { get; init; } = new Dictionary<string, PinnedDefinition>();

    /// <summary>How deep a tree of forks and calls may grow.</summary>
    public int MaxDepth { get; init; } = 8;

    /// <summary>Bytes the data of one case may take when a command has written it. More is the data error <c>DataTooLarge</c>.</summary>
    public int MaxDataBytes { get; init; } = 262144;

    /// <summary>
    /// Bytes the data one event carries (the input of a job, the payload of a signal) may take as it is written
    /// inside the event. More is the data error <c>DataTooLarge</c>, so no event is stored that a broker would refuse.
    /// </summary>
    public int MaxEventDataBytes { get; init; } = 786432;

    /// <summary>The bytes a text takes inside an event on the wire. The host gives the measure of its own serializer.</summary>
    public Func<string, int> WireSize { get; init; } = System.Text.Encoding.UTF8.GetByteCount;

    /// <summary>How many more attempts a failing job gets when its step does not say, and how long it waits between them.</summary>
    public int JobRetries { get; init; } = 3;

    public TimeSpan JobBackoff { get; init; } = TimeSpan.FromMinutes(1);

    public TimeSpan JobMaxBackoff { get; init; } = TimeSpan.FromHours(1);

    /// <summary>The definition a case of the tree is pinned to.</summary>
    public PinnedDefinition Of(WorkflowCase @case)
    {
        ArgumentNullException.ThrowIfNull(@case);
        if (@case.DefinitionId == DefinitionId)
        {
            return new PinnedDefinition(DefinitionId, DefinitionVersion, Definition);
        }

        return Pinned.TryGetValue(@case.DefinitionId, out var pinned)
            ? pinned
            : Callable.Values.FirstOrDefault(candidate => candidate.Id == @case.DefinitionId)
                ?? throw new InvalidOperationException($"The definition of case {@case.Id} was not loaded.");
    }

    /// <summary>The client system the command came from; null for a person at the API.</summary>
    public string? Client { get; init; }

    /// <summary>
    /// The settings a definition of the tree reads, by definition id: key to value, already chosen for the
    /// definition's owner and the scope of the tree.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, DataValue>> Settings { get; init; } =
        new Dictionary<Guid, IReadOnlyDictionary<string, DataValue>>();

    /// <summary>The calendar of a definition of the tree, by definition id; a definition without one counts every hour.</summary>
    public IReadOnlyDictionary<Guid, WorkCalendar> Calendars { get; init; } = new Dictionary<Guid, WorkCalendar>();

    /// <summary>
    /// What each person has of the queues that distribute or limit their tasks, by <see cref="Distribution.QueueKey"/>,
    /// as the store knew it when the command began.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<Guid, QueueLoad>> Workload { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<Guid, QueueLoad>>();

    /// <summary>The people of the groups (`source:CODE`) that a rule of the tree has to list one by one.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Guid>> Members { get; init; } = new Dictionary<string, IReadOnlyList<Guid>>();

    /// <summary>
    /// The same people by the scope of their membership (`source:CODE|scope`), for a rule that is `scoped`.
    /// Null: every membership counts at every scope.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Guid>>? MembersAt { get; init; }
}

/// <summary>A stored definition version, read and indexed.</summary>
public sealed record PinnedDefinition(Guid Id, int Version, CompiledDefinition Compiled);

public sealed record StartRequest(string? BusinessKey, string Scope, OrderedMap<DataValue> Variables, Actor? Starter)
{
    /// <summary>The messages kept for the business key before the case existed; the new case takes them over.</summary>
    public IReadOnlyList<KeptMessage> Kept { get; init; } = [];
}

/// <summary>A named message for a case, with its payload (a JSON object).</summary>
public sealed record IncomingMessage(Guid MessageId, string Name, DataValue Payload);

public enum DeliveryOutcome
{
    /// <summary>A step waited for the message and the case took its transition.</summary>
    Applied,

    /// <summary>No step waited for it; it is kept and offered when one does.</summary>
    Kept,
}

/// <summary>What a person sends with a manual transition.</summary>
public sealed record ManualAction(string Transition, OrderedMap<DataValue> Inputs, string? Comment = null, string? Reason = null);

public enum FactKind
{
    CaseStarted,
    StepChanged,
    CaseCompleted,
    CaseCancelled,
    SignalRaised,
    TaskCreated,
    TaskAssigned,
    TaskReleased,
    TaskCompleted,
    TaskCancelled,
    TaskOverdue,
    TaskEscalated,
    NotificationRequested,
    CaseSuspended,
    CaseResumed,
    IncidentRaised,
    IncidentResolved,
    JobCreated,
    JobCancelled,
    CaseVersionChanged,
}

/// <summary>The topic a fact leaves on. Each one numbers the facts of a case on its own, without a gap.</summary>
public enum FactStream
{
    Cases,
    Tasks,
    Jobs,
}

public static class FactStreams
{
    public static FactStream Of(FactKind kind) => kind switch
    {
        FactKind.TaskCreated or FactKind.TaskAssigned or FactKind.TaskReleased or FactKind.TaskCompleted or FactKind.TaskCancelled
            or FactKind.TaskOverdue or FactKind.TaskEscalated or FactKind.NotificationRequested => FactStream.Tasks,
        FactKind.JobCreated or FactKind.JobCancelled => FactStream.Jobs,
        _ => FactStream.Cases,
    };
}

/// <summary>Something that happened to the case and that other systems are told about.</summary>
public sealed record EngineFact(FactKind Kind, long Seq, DateTime At)
{
    /// <summary>The place of the fact among the facts of the whole tree in this command: events leave in this order.</summary>
    public int Order { get; init; }

    /// <summary>The index of the escalation entry that fired.</summary>
    public int? Entry { get; init; }

    /// <summary>What the escalation entry does: notify, reassign or move.</summary>
    public string? Action { get; init; }

    /// <summary>The template of a notification, and the people it goes to.</summary>
    public string? Template { get; init; }

    public IReadOnlyList<Guid> Recipients { get; init; } = [];

    /// <summary>The incident that was opened or closed, and how it ended.</summary>
    public Incident? Incident { get; init; }

    public string? Resolution { get; init; }

    public WorkTask? Task { get; init; }

    public WorkJob? Job { get; init; }

    public string? FromStep { get; init; }

    public string? ToStep { get; init; }

    public string? Transition { get; init; }

    public string? Trigger { get; init; }

    public string? Outcome { get; init; }

    public string? Reason { get; init; }

    /// <summary>For a version change: the version the case left.</summary>
    public int? FromVersion { get; init; }

    public string? Cause { get; init; }

    public Guid? Subject { get; init; }

    public string? SignalType { get; init; }

    public string? PayloadJson { get; init; }
}

/// <summary>A case with its open work, and everything one command added to it.</summary>
public sealed class CaseWork(
    WorkflowCase @case,
    IEnumerable<WorkTask> tasks,
    IEnumerable<WorkJob> jobs,
    IEnumerable<WorkTimer>? timers = null,
    IEnumerable<KeptMessage>? messages = null)
{
    private readonly List<WorkTimer> _timers = [.. timers ?? []];
    private readonly List<WorkTimer> _newTimers = [];
    private readonly List<KeptMessage> _messages = [.. messages ?? []];
    private readonly List<KeptMessage> _newMessages = [];
    private readonly List<KeptMessage> _removedMessages = [];
    private readonly List<WorkTask> _tasks = [.. tasks];
    private readonly List<WorkJob> _jobs = [.. jobs];
    private readonly List<WorkTask> _newTasks = [];
    private readonly List<WorkJob> _newJobs = [];
    private readonly List<HistoryEntry> _history = [];
    private readonly List<EngineFact> _facts = [];
    private readonly List<CaseWork> _children = [];
    private readonly List<Incident> _incidents = [];
    private readonly List<Incident> _newIncidents = [];

    /// <summary>The open incidents of the case, with the ones this command opened.</summary>
    public IReadOnlyList<Incident> Incidents => _incidents;

    public IReadOnlyList<Incident> NewIncidents => _newIncidents;

    /// <summary>The store hands over the open incidents it read with the case.</summary>
    public void Adopt(IEnumerable<Incident> incidents) => _incidents.AddRange(incidents);

    internal void Add(Incident incident)
    {
        _incidents.Add(incident);
        _newIncidents.Add(incident);
    }

    /// <summary>The case that opened this one, when it is loaded with it.</summary>
    public CaseWork? Parent { get; private set; }

    /// <summary>The children of the case in this unit of work: the open ones that were loaded and the ones it opened.</summary>
    public IReadOnlyList<CaseWork> Children => _children;

    /// <summary>The case was opened by this command and is not stored yet.</summary>
    public bool IsNew { get; init; }

    public CaseWork Root => Parent?.Root ?? this;

    /// <summary>The case and everything under it, parents first.</summary>
    public IEnumerable<CaseWork> Tree()
    {
        yield return this;
        foreach (var child in _children)
        {
            foreach (var member in child.Tree())
            {
                yield return member;
            }
        }
    }

    public void Attach(CaseWork child)
    {
        ArgumentNullException.ThrowIfNull(child);
        child.Parent = this;
        _children.Add(child);
    }

    public WorkflowCase Case { get; } = @case;

    public IReadOnlyList<WorkTask> Tasks => _tasks;

    public IReadOnlyList<WorkJob> Jobs => _jobs;

    public IReadOnlyList<WorkTask> NewTasks => _newTasks;

    public IReadOnlyList<WorkJob> NewJobs => _newJobs;

    public IReadOnlyList<HistoryEntry> History => _history;

    public IReadOnlyList<EngineFact> Facts => _facts;

    /// <summary>The pending timers of the case.</summary>
    public IReadOnlyList<WorkTimer> Timers => _timers;

    public IReadOnlyList<WorkTimer> NewTimers => _newTimers;

    /// <summary>The messages kept for the case.</summary>
    public IReadOnlyList<KeptMessage> Messages => _messages;

    public IReadOnlyList<KeptMessage> NewMessages => _newMessages;

    /// <summary>Stored messages the command used up or dropped: their rows are deleted.</summary>
    public IReadOnlyList<KeptMessage> RemovedMessages => _removedMessages;

    internal void Add(WorkTimer timer)
    {
        _timers.Add(timer);
        _newTimers.Add(timer);
    }

    internal void Add(KeptMessage message)
    {
        _messages.Add(message);
        _newMessages.Add(message);
    }

    /// <summary>A stored message kept for the business key comes under the case.</summary>
    internal void Adopt(KeptMessage message)
    {
        message.CaseId = Case.Id;
        if (!_messages.Contains(message))
        {
            _messages.Add(message);
        }
    }

    internal void Remove(KeptMessage message)
    {
        _messages.Remove(message);
        if (!_newMessages.Remove(message))
        {
            _removedMessages.Add(message);
        }
    }

    internal void Add(WorkTask task)
    {
        _tasks.Add(task);
        _newTasks.Add(task);
    }

    internal void Add(WorkJob job)
    {
        _jobs.Add(job);
        _newJobs.Add(job);
    }

    internal void Add(HistoryEntry line) => _history.Add(line);

    internal void Add(EngineFact fact) => _facts.Add(fact with { Order = Root.NextOrder() });

    private int _told;

    private int NextOrder() => ++_told;

    private int _moves;

    /// <summary>
    /// Counts one move made without waiting, for the whole tree and for the life of this work, which is one
    /// command. False when the command has made more of them than <paramref name="budget"/>.
    /// </summary>
    internal bool Spend(int budget) => ++Root._moves <= budget;
}

/// <summary>The checks of one value against its declaration.</summary>
public static class VariableRules
{
    /// <summary>The keys that are not declared, do not fit, or (with <paramref name="whole"/>) are required and missing.</summary>
    public static IReadOnlyList<string> Check(OrderedMap<VariableDeclaration>? declared, OrderedMap<DataValue> values, bool whole)
    {
        ArgumentNullException.ThrowIfNull(values);
        var known = declared.OrEmpty();
        var problems = new List<string>();
        foreach (var entry in values)
        {
            if (!known.TryGetValue(entry.Key, out var declaration) || !Fits(declaration, entry.Value))
            {
                problems.Add(entry.Key);
            }
        }

        if (whole)
        {
            problems.AddRange(known.Where(entry => entry.Value.EffectiveRequired && values.Find(entry.Key) is null or DataNull).Select(entry => entry.Key));
        }

        return problems;
    }

    public static bool Fits(VariableDeclaration declaration, DataValue value)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        if (value is null or DataNull)
        {
            return !declaration.EffectiveRequired;
        }

        var typed = declaration.Type switch
        {
            VariableType.String => value is DataText,
            VariableType.Number => value is DataNumber,
            VariableType.Boolean => value is DataBoolean,
            VariableType.Date => value is DataText date
                && DateOnly.TryParseExact(date.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            VariableType.Datetime => value is DataText stamp
                && DateTimeOffset.TryParse(stamp.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _),
            VariableType.Array => value is DataList,
            VariableType.Object => value is DataMap,
            _ => false,
        };
        if (!typed)
        {
            return false;
        }

        if (value is DataNumber number && ((declaration.Min is { } min && number.Value < min) || (declaration.Max is { } max && number.Value > max)))
        {
            return false;
        }

        if (value is DataText text && declaration.MaxLength is { } length && text.Value.Length > length)
        {
            return false;
        }

        return declaration.Enum is null || declaration.Enum.Contains(value);
    }
}

/// <summary>What this build of the engine does not run yet; a definition that needs it is refused at publish.</summary>
public static class EngineSupport
{
    public static IReadOnlyList<ValidationFinding> Check(DefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var findings = new List<ValidationFinding>();
        var queues = document.Queues.OrEmpty();
        for (var i = 0; i < queues.Count; i++)
        {
            if (queues[i].ReturnAfterAbsence is not null)
            {
                findings.Add(ValidationFinding.Warning(
                    ValidationCodes.WF001,
                    DefinitionPath.Root.Property("queues").Index(i).Property("returnAfterAbsence"),
                    "This version of the engine does not take a task back from a person who is away: 'returnAfterAbsence' is read and not acted on."));
            }
        }

        return findings;
    }
}
