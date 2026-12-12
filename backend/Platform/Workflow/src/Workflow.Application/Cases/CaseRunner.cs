using System.Collections.Concurrent;
using BB.Application.Messaging;
using BB.Application.Realtime;
using Workflow.Application.Realtime;
using BB.Domain;
using Workflow.Application.Administration;
using Workflow.Application.Configuration;
using Workflow.Application.Ports;
using Workflow.Contracts;
using Workflow.Contracts.Events;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Domain.Administration;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;

namespace Workflow.Application.Cases;

public sealed record ExpectedWorkflowVersion(long? Version, int? StepVisit = null, bool RequireVisit = false);

/// <summary>Compiled documents by version id. A published version never changes, so an entry is never stale.</summary>
public sealed class DefinitionCache
{
    private readonly ConcurrentDictionary<Guid, CompiledDefinition> _compiled = new();

    public CompiledDefinition Compile(Definition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Status == DefinitionStatus.Draft
            ? Read(definition)
            : _compiled.GetOrAdd(definition.Id, _ => Read(definition));
    }

    private static CompiledDefinition Read(Definition definition)
    {
        var parsed = DefinitionParser.Parse(definition.Document);
        return parsed.IsSuccess
            ? new CompiledDefinition(parsed.Document)
            : throw new InvalidOperationException($"The stored document of definition {definition.Id} cannot be read.");
    }
}

/// <summary>
/// The one path every case command takes: load the case, build the engine's context, run the command, and write
/// the case, its new work, its history and its events in one transaction — or nothing at all.
/// </summary>
public sealed class CaseRunner(
    IWorkflowStore store,
    DefinitionCache definitions,
    IOutbox outbox,
    IRealtimeNotifier notifier,
    ICallerPermissions permissions,
    TimeProvider time,
    WorkflowOptions options)
{
    /// <summary>True when someone else saves the unit of work (the Kafka consumer saves with its inbox row).</summary>
    /// <summary>How many called definitions one command reads at most.</summary>
    private const int MaxCallable = 32;

    public bool DeferSave { get; set; }

    public DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<Actor> RecipientAsync(Guid subject, CancellationToken cancellationToken) =>
        new(subject, await store.GroupsOfAsync(subject, cancellationToken), permissions.ForSubject(subject));

    public async Task<Actor> ActorAsync(Guid subject, CancellationToken cancellationToken) =>
        new(subject, await store.GroupsOfAsync(subject, cancellationToken), permissions.Current);

    /// <summary>
    /// What the engine needs for a command on a case of this definition: the definition, the other definitions the
    /// cases of its tree are pinned to, and the published ones its call steps may open.
    /// </summary>
    public async Task<EngineContext> ContextAsync(
        Definition definition,
        string scope,
        string? client,
        IReadOnlyCollection<Guid> people,
        IReadOnlyCollection<Guid> otherDefinitions,
        CancellationToken cancellationToken,
        IEnumerable<DataValue>? variableData = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(otherDefinitions);
        var main = definitions.Compile(definition);
        var readsSettings = ReadsSettings(definition);
        var scopes = new Dictionary<Guid, string> { [definition.Id] = definition.Scope };
        var pinned = new Dictionary<Guid, PinnedDefinition>();
        foreach (var id in otherDefinitions.Where(id => id != definition.Id).Distinct())
        {
            var other = await store.FindDefinitionAsync(id, cancellationToken)
                ?? throw new InvalidOperationException($"A case of the tree is pinned to definition {id}, which does not exist.");
            scopes[id] = other.Scope;
            pinned[id] = new PinnedDefinition(other.Id, other.Version, definitions.Compile(other));
            readsSettings |= ReadsSettings(other);
        }

        // A called case can reach a call step of its own within the same command, so the definitions those open are read too.
        var callable = new Dictionary<string, PinnedDefinition>(StringComparer.Ordinal);
        var pending = new Queue<CompiledDefinition>([main, .. pinned.Values.Select(entry => entry.Compiled)]);
        while (pending.Count > 0 && callable.Count < MaxCallable)
        {
            foreach (var (key, version) in pending.Dequeue().CallTargets)
            {
                var name = version is { } number ? $"{key}@{number}" : key;
                if (callable.ContainsKey(name))
                {
                    continue;
                }

                var target = await CalledAsync(key, version, scope, cancellationToken)
                    ?? (scope == Definition.DefaultScope ? null : await CalledAsync(key, version, Definition.DefaultScope, cancellationToken));
                if (target is null || target.Status == DefinitionStatus.Draft)
                {
                    // The engine names the missing definition when the call step is entered.
                    continue;
                }

                var entry = new PinnedDefinition(target.Id, target.Version, definitions.Compile(target));
                scopes[target.Id] = target.Scope;
                callable[name] = entry;
                pending.Enqueue(entry.Compiled);
                readsSettings |= ReadsSettings(target);
            }
        }

        // What the administrator keeps for the definitions of the tree: read only when one of them asks for it.
        var tree = new Dictionary<Guid, CompiledDefinition> { [definition.Id] = main };
        foreach (var entry in pinned.Values.Concat(callable.Values))
        {
            tree.TryAdd(entry.Id, entry.Compiled);
        }

        var settings = new Dictionary<Guid, IReadOnlyDictionary<string, DataValue>>();
        if (readsSettings)
        {
            var rows = await store.ListSettingsAsync(cancellationToken);
            foreach (var (id, compiled) in tree)
            {
                settings[id] = SettingsOf(rows, compiled.Owner, scope);
            }
        }

        var calendars = new Dictionary<Guid, WorkCalendar>();
        if (tree.Values.Any(compiled => compiled.UsesBusinessTime))
        {
            var rows = await store.ListCalendarsAsync(cancellationToken);
            foreach (var (id, compiled) in tree.Where(entry => entry.Value.UsesBusinessTime))
            {
                var code = compiled.Document.EffectiveCalendar;
                var row = rows.FirstOrDefault(calendar => calendar.Owner == compiled.Owner && calendar.Code == code)
                    ?? rows.FirstOrDefault(calendar => calendar.Owner == Setting.Any && calendar.Code == code);
                calendars[id] = row is null ? CalendarReader.Of(options.Calendars.Default) : CalendarReader.Of(row);
            }
        }

        var members = await store.MembersOfAsync(
            [.. tree.Values.SelectMany(compiled => compiled.RecipientGroups).Distinct(StringComparer.Ordinal)], cancellationToken);

        var policies = new Dictionary<string, QueueDeclaration>(StringComparer.Ordinal);
        var workload = new Dictionary<string, IReadOnlyDictionary<Guid, QueueLoad>>(StringComparer.Ordinal);
        foreach (var (id, compiled) in tree)
        {
            var declared = compiled.Document.Queues.OrEmpty();
            var current = await store.QueuePoliciesAsync(compiled.Key, scopes[id], [.. declared.Select(q => q.Code)], cancellationToken);
            foreach (var queue in declared)
            {
                var key = Distribution.QueueKey(id, queue.Code);
                var latest = current.GetValueOrDefault(queue.Code) ?? queue;
                policies[key] = queue with { Distribution = latest.Distribution, CapacityPerPerson = latest.CapacityPerPerson, ReturnAfterAbsence = latest.ReturnAfterAbsence };
                if (latest.IsPush || latest.CapacityPerPerson.HasValue)
                {
                    workload[key] = await store.QueueLoadsAsync(compiled.Key, scopes[id], queue.Code, cancellationToken);
                }
            }
        }

        return new EngineContext
        {
            Definition = main,
            DefinitionId = definition.Id,
            DefinitionVersion = definition.Version,
            Now = Now,
            MaxAutomaticSteps = options.Engine.MaxAutomaticSteps,
            MaxDepth = options.Engine.MaxTreeDepth,
            MaxDataBytes = options.Engine.MaxDataBytes,
            JobTimeout = options.Jobs.GetDefaultTimeout(),
            JobRetries = options.Jobs.DefaultRetries,
            JobBackoff = options.Jobs.GetDefaultBackoff(),
            JobMaxBackoff = options.Jobs.GetMaxBackoff(),
            KeepMessagesFor = options.Messages.GetKeepFor(),
            Managers = await store.ManagersOfAsync([.. people.Concat(SubjectIds(variableData ?? [])).Distinct()], cancellationToken),
            Client = client,
            Pinned = pinned,
            Callable = callable,
            Settings = settings,
            Calendars = calendars,
            Members = members,
            DefinitionScopes = scopes,
            QueuePolicies = policies,
            Workload = workload,
            AbsentSince = await store.AbsentPeopleAsync(Now, cancellationToken),
        };
    }

    // Directory links are keyed by subject. Include UUIDs already in the case data so a managerOf
    // rule can resolve its reference even when that person never held a task or started the case.
    private static IEnumerable<Guid> SubjectIds(IEnumerable<DataValue> values)
    {
        foreach (var value in values)
        {
            if (Guid.TryParse(value.AsText(), out var subject))
            {
                yield return subject;
            }
            else if (value.AsMap() is { } map)
            {
                foreach (var item in SubjectIds(map.Values))
                {
                    yield return item;
                }
            }
            else if (value.AsList() is { } list)
            {
                foreach (var item in SubjectIds(list))
                {
                    yield return item;
                }
            }
        }
    }

    /// <summary>A document that reads no setting never has the word in it; one that has it costs one small query.</summary>
    private static bool ReadsSettings(Definition definition) => definition.Document.Contains("setting", StringComparison.Ordinal);

    /// <summary>
    /// The settings as one owner reads them at one scope: its own value at the scope, else its own for every scope,
    /// else everyone's at the scope, else everyone's for every scope.
    /// </summary>
    private static Dictionary<string, DataValue> SettingsOf(IReadOnlyList<Setting> rows, string owner, string scope)
    {
        var chosen = new Dictionary<string, (int Rank, DataValue Value)>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if ((row.Owner != owner && row.Owner != Setting.Any) || (row.Scope != scope && row.Scope != Setting.Any))
            {
                continue;
            }

            var rank = (row.Owner == owner ? 2 : 0) + (row.Scope == scope ? 1 : 0);
            if ((!chosen.TryGetValue(row.Key, out var best) || rank > best.Rank) && DataValue.TryParse(row.Value, out var value))
            {
                chosen[row.Key] = (rank, value);
            }
        }

        return chosen.ToDictionary(entry => entry.Key, entry => entry.Value.Value, StringComparer.Ordinal);
    }

    private Task<Definition?> CalledAsync(string key, int? version, string scope, CancellationToken cancellationToken) =>
        version is { } number
            ? store.FindDefinitionVersionAsync(key, scope, number, cancellationToken)
            : store.FindLiveDefinitionAsync(key, scope, cancellationToken);

    /// <summary>
    /// The case with the context of its pinned definition version. <paramref name="named"/> is the data the command
    /// brings: a person it names is read with their managers too, since the step it opens may ask for them.
    /// </summary>
    public async Task<(CaseWork Work, EngineContext Context)?> LoadAsync(
        Guid caseId, string? client, Actor? actor, CancellationToken cancellationToken, IEnumerable<DataValue>? named = null)
    {
        var work = await store.LoadCaseAsync(caseId, cancellationToken);
        if (work is null)
        {
            return null;
        }

        var definition = await store.FindDefinitionAsync(work.Case.DefinitionId, cancellationToken)
            ?? throw new InvalidOperationException($"Case {caseId} is pinned to a definition that does not exist.");
        // The holders of the open tasks too: an escalation entry may ask for the manager of the holder.
        Guid?[] people = [work.Case.StartedBy, actor?.Id, .. work.Root.Tree().SelectMany(member => member.Tasks).Select(task => task.Assignee)];
        Guid[] others = [.. work.Root.Tree().Select(member => member.Case.DefinitionId).Distinct()];
        var context = await ContextAsync(definition, work.Case.Scope, client, [.. people.OfType<Guid>().Distinct()], others, cancellationToken,
            work.Root.Tree().Select(member => DataValue.Parse(member.Case.Data)).Concat(named ?? []));
        if (context.Definition.UsesActorLedger || context.Pinned.Values.Any(d => d.Compiled.UsesActorLedger)
            || context.Callable.Values.Any(d => d.Compiled.UsesActorLedger))
        {
            work.Root.IncludeArchivedActors(await store.ClosedActorLedgersAsync(work.Case.RootCaseId, cancellationToken));
        }
        return (work, context);
    }

    public Task<Result<(CaseWork Work, EngineContext Context)>> RunAsync(
        Guid caseId, string? client, Actor? actor, Func<EngineContext, CaseWork, Result> command, CancellationToken cancellationToken,
        bool useJobDefinition = false, ExpectedWorkflowVersion? expected = null, Guid? taskId = null, ParkedFact? fact = null,
        IEnumerable<DataValue>? named = null) =>
        store.WithRootLockAsync(caseId, options.Engine.RootLockWaitSeconds,
            () => ApplyAsync(caseId, client, actor, command, cancellationToken, useJobDefinition, expected, taskId, fact, named), cancellationToken);

    private async Task<Result<(CaseWork Work, EngineContext Context)>> ApplyAsync(
        Guid caseId,
        string? client,
        Actor? actor,
        Func<EngineContext, CaseWork, Result> command,
        CancellationToken cancellationToken,
        bool useJobDefinition = false, ExpectedWorkflowVersion? expected = null, Guid? taskId = null, ParkedFact? fact = null,
        IEnumerable<DataValue>? named = null)
    {
        using var measurement = WorkflowMeasurements.MeasureTrigger();
        ArgumentNullException.ThrowIfNull(command);
        var loaded = await LoadAsync(caseId, client, actor, cancellationToken, named);
        if (loaded is not { } found)
        {
            return WorkflowErrors.Case.NotFound;
        }

        using var continuation = System.Diagnostics.Activity.Current is null && found.Work.Root.Case.TraceParent is { } parent
            ? new System.Diagnostics.Activity("Workflow.Command").SetParentId(parent).Start()
            : null;
        if (client is not null)
        {
            var target = useJobDefinition ? found.Work.Case : found.Work.Root.Case;
            if (!found.Context.Of(target).Compiled.AllowsClient(client))
            {
                return WorkflowErrors.Client.NotOwner;
            }
        }

        Result? versionCheck = null;
        if (expected is not null)
        {
            IVersioned? entity = taskId is { } id ? found.Work.Tasks.FirstOrDefault(task => task.Id == id) : found.Work.Case;
            if (entity is not null)
            {
                versionCheck = Concurrency.Check(entity, expected.Version);
            }

            if (expected.RequireVisit && expected.StepVisit is null)
            {
                return Error.Validation(Concurrency.VersionRequiredCode, "Send the step visit of the action.", "stepVisit");
            }

            if (expected.RequireVisit && expected.StepVisit != found.Work.Case.StepVisit)
            {
                return WorkflowErrors.Action.StepMoved;
            }
        }

        var version = found.Work.Root.Case.Version;
        if (fact is not null && found.Work.Case.Status == CaseStatus.Faulted)
        {
            if (found.Work.Incidents.Any(incident => incident.IsOpen && incident.RefId == fact.Id && incident.ParkedFactJson ==
                System.Text.Json.JsonSerializer.Serialize(fact))) return found;
            return WorkflowErrors.Case.Faulted;
        }
        var result = command(found.Context, found.Work);
        if (result.IsFailure)
        {
            store.Discard();
            if (versionCheck is not { IsFailure: true } && result.Errors.Any(error => error.Code == WorkflowErrors.Action.DataError.Code))
            {
                var receivers = found.Work.MessageRecipients;
                var target = fact?.Kind == ParkedFact.Delivery ? receivers.Current ?? caseId : caseId;
                var parked = await RecordFaultAsync(target, client, version, fact, result, receivers.All, cancellationToken);
                if (fact is not null)
                {
                    return parked is { } saved ? saved : WorkflowErrors.Action.StepMoved;
                }
            }
            return Result.Failure<(CaseWork, EngineContext)>([.. result.Errors]);
        }

        if (versionCheck is { IsFailure: true })
        {
            store.Discard();
            return Result.Failure<(CaseWork, EngineContext)>([.. versionCheck.Errors]);
        }

        try
        {
            await CommitAsync(found.Work, isNew: false, cancellationToken);
        }
        catch (QueueCapacityException)
        {
            store.Discard();
            return WorkflowErrors.Task.CapacityReached;
        }
        catch (ValueTooLongException tooLong)
        {
            store.Discard();
            return WorkflowErrors.Action.InputsInvalid with { Field = tooLong.Field };
        }
        return found;
    }

    /// <summary>
    /// A data error refused the command. Nothing of the command was kept; an incident on the case, as it is read
    /// again, says what happened, and counts the repeats while it stays open.
    /// </summary>
    private async Task<(CaseWork, EngineContext)?> RecordFaultAsync(Guid caseId, string? client, long version, ParkedFact? input, Result refused, IReadOnlyList<Guid> receivers, CancellationToken cancellationToken)
    {
        var fault = refused.Errors.FirstOrDefault(error => error.Code == WorkflowErrors.Action.DataError.Code);
        if (fault is null || await LoadAsync(caseId, client, null, cancellationToken) is not { } fresh || fresh.Work.Root.Case.Version != version)
        {
            return null;
        }

        var cut = fault.Message.IndexOf(": ", StringComparison.Ordinal);
        var cause = cut > 0 ? fault.Message[..cut] : "ValueInvalid";
        if (CaseEngine.RecordFault(fresh.Context, fresh.Work, cause, fault.Message, input, receivers).IsSuccess)
        {
            if (input is { Kind: ParkedFact.Delivery } && !await store.WasAppliedAsync("msg:" + input.Id.ToString("D"), cancellationToken))
            {
                store.Add(new AppliedRequest("msg:" + input.Id.ToString("D"), Now));
            }
            await CommitAsync(fresh.Work, isNew: false, cancellationToken);
            return fresh;
        }
        return null;
    }

    public async Task CommitAsync(CaseWork work, bool isNew, CancellationToken cancellationToken)
    {
        store.Track(work, isNew);
        store.EnsureFits();
        FactPublisher.Publish(outbox, work);
        await NotifyTasksAsync(work, cancellationToken);
        await SaveAsync(cancellationToken);
    }

    private async Task NotifyTasksAsync(CaseWork work, CancellationToken cancellationToken)
    {
        var changes = work.Root.Tree().SelectMany(member => member.Facts)
            .Where(fact => fact.Task is not null && fact.Kind is FactKind.TaskCreated or FactKind.TaskAssigned or FactKind.TaskReleased
                or FactKind.TaskCompleted or FactKind.TaskCancelled or FactKind.TaskOverdue or FactKind.TaskEscalated)
            .GroupBy(fact => fact.Task!.Id).ToList();
        if (changes.Count == 0)
        {
            return;
        }

        var groups = changes.SelectMany(change => change.Last().Task!.Candidates)
            .Where(candidate => candidate.Kind == CandidateKind.Group)
            .Select(candidate => candidate.Value.Split('@')[0]).Distinct(StringComparer.Ordinal).ToArray();
        var memberships = await store.MembersOfAsync(groups, cancellationToken);
        foreach (var change in changes)
        {
            var task = change.Last().Task!;
            if (task.Candidates.Any(candidate => candidate.Kind == CandidateKind.Permission))
            {
                continue;
            }

            var users = change.SelectMany(fact => new[] { fact.Subject, fact.PreviousHolder }).Append(task.Assignee).OfType<Guid>().ToHashSet();
            foreach (var candidate in task.Candidates)
            {
                if (candidate.Kind == CandidateKind.Group)
                {
                    foreach (var key in candidate.GroupKeys())
                    {
                        if (memberships.TryGetValue(key, out var members))
                        {
                            users.UnionWith(members);
                        }
                    }
                }
                else if (candidate.Kind == CandidateKind.User && Guid.TryParse(candidate.Value, out var user))
                {
                    users.Add(user);
                }
            }

            if (users.Count <= options.Realtime.MaxRecipients)
            {
                foreach (var user in users)
                {
                    notifier.Changed(WorkflowRealtime.Tasks, "Task", task.Id.ToString("D"), RealtimeKind.Changed, user);
                }
            }
        }
    }

    public Task SaveAsync(CancellationToken cancellationToken) => DeferSave ? Task.CompletedTask : store.SaveAsync(cancellationToken);

    /// <summary>A JSON object as a map of values; null or empty text is an empty map.</summary>
    public static bool TryReadMap(string? json, out OrderedMap<DataValue> map)
    {
        map = OrderedMap<DataValue>.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        if (DataValue.TryParse(json, out var value) && value.AsMap() is { } entries)
        {
            map = entries;
            return true;
        }

        return false;
    }
}

/// <summary>Turns what the engine reports into the events of the contract, in the outbox of the same transaction.</summary>
public static class FactPublisher
{
    /// <summary>The facts of every case of the tree the command touched, under the key of the tree.</summary>
    public static void Publish(IOutbox outbox, CaseWork work)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(work);
        // In the order things happened: a child that ends is told before the parent it lets go on.
        var told = work.Root.Tree()
            .SelectMany(member => member.Facts.Select(fact => (Member: member, Fact: fact)))
            .OrderBy(entry => entry.Fact.Order);
        foreach (var (member, fact) in told)
        {
            PublishCase(outbox, member, [fact]);
        }
    }

    private static void PublishCase(IOutbox outbox, CaseWork work, EngineFact[] facts)
    {
        var c = work.Case;
        var key = WorkflowKeys.Event(c.RootCaseId);
        foreach (var fact in facts)
        {
            var task = fact.Task;
            var job = fact.Job;
            switch (fact.Kind)
            {
                case FactKind.CaseStarted when !c.IsRoot:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new ChildCaseStarted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, c.Scope, fact.ToStep ?? c.Step, c.StartedBy, c.StartedByClient));
                    break;
                case FactKind.CaseStarted:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseStarted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, c.Scope, fact.ToStep ?? c.Step, c.StartedBy, c.StartedByClient));
                    break;
                case FactKind.StepChanged:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseStepChanged(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.FromStep ?? string.Empty, fact.ToStep ?? string.Empty, fact.Transition, fact.Trigger ?? string.Empty));
                    break;
                case FactKind.CaseCompleted when !c.IsRoot:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new ChildCaseCompleted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Outcome ?? string.Empty));
                    break;
                case FactKind.CaseCompleted:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseCompleted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Outcome ?? string.Empty));
                    break;
                case FactKind.CaseCancelled when !c.IsRoot:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new ChildCaseCancelled(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Reason ?? string.Empty));
                    break;
                case FactKind.CaseCancelled:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseCancelled(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Reason ?? string.Empty));
                    break;
                case FactKind.SignalRaised:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseSignalRaised(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.SignalType ?? string.Empty, fact.PayloadJson ?? "{}"));
                    break;
                case FactKind.TaskCreated when task is not null:
                    outbox.Enqueue(WorkflowTopics.Tasks, key, new TaskCreated(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, task.Step, task.QueueCode, task.DueAt));
                    break;
                case FactKind.TaskAssigned when task is not null && fact.Subject is { } assignee:
                    outbox.Enqueue(WorkflowTopics.Tasks, key, new TaskAssigned(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, assignee, null, fact.Cause ?? string.Empty));
                    break;
                case FactKind.TaskReleased when task is not null && fact.Subject is { } previous:
                    outbox.Enqueue(WorkflowTopics.Tasks, key, new TaskReleased(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, previous, fact.Cause ?? string.Empty));
                    break;
                case FactKind.TaskCompleted when task is not null && fact.Subject is { } completedBy:
                    outbox.Enqueue(WorkflowTopics.Tasks, key, new TaskCompleted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, fact.Outcome ?? string.Empty, completedBy, null));
                    break;
                case FactKind.TaskCancelled when task is not null:
                    outbox.Enqueue(WorkflowTopics.Tasks, key, new TaskCancelled(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id));
                    break;
                case FactKind.TaskOverdue when task is not null:
                    outbox.Enqueue(WorkflowTopics.Tasks, key, new TaskOverdue(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, task.DueAt ?? fact.At));
                    break;
                case FactKind.TaskEscalated when task is not null:
                    outbox.Enqueue(WorkflowTopics.Tasks, key, new TaskEscalated(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, fact.Entry ?? 0, fact.Action ?? string.Empty));
                    break;
                case FactKind.NotificationRequested when fact.Template is { } template:
                    outbox.Enqueue(WorkflowTopics.Tasks, key, new TaskNotificationRequested(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task?.Id, template, [.. fact.Recipients.Select(person => new NotificationRecipient(person))]));
                    break;
                case FactKind.JobCreated when job is not null:
                    outbox.Enqueue(WorkflowTopics.Jobs, key, new JobCreated(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, job.Id, job.JobType, job.Attempt, job.Input, job.DeadlineAt));
                    break;
                case FactKind.CaseSuspended:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseSuspended(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Reason ?? string.Empty));
                    break;
                case FactKind.CaseVersionChanged:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseVersionChanged(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.FromVersion ?? c.DefinitionVersion, c.DefinitionVersion, fact.Subject ?? Guid.Empty));
                    break;
                case FactKind.CaseResumed:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseResumed(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At));
                    break;
                case FactKind.IncidentRaised when fact.Incident is { } raised:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseIncidentRaised(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, raised.Id, raised.Kind.ToString(), raised.Cause));
                    break;
                case FactKind.IncidentResolved when fact.Incident is { } settled:
                    outbox.Enqueue(WorkflowTopics.Cases, key, new CaseIncidentResolved(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, settled.Id, fact.Resolution ?? string.Empty));
                    break;
                case FactKind.JobCancelled when job is not null:
                    outbox.Enqueue(WorkflowTopics.Jobs, key, new JobCancelled(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, job.Id));
                    break;
                default:
                    break;
            }
        }
    }
}
