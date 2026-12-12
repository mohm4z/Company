using System.Collections.Concurrent;
using BB.Application.Messaging;
using BB.Domain;
using Workflow.Application.Administration;
using Workflow.Application.Configuration;
using Workflow.Application.Observability;
using Workflow.Application.Ports;
using Workflow.Contracts;
using Workflow.Contracts.Events;
using Workflow.Domain;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;

namespace Workflow.Application.Cases;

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
    ICallerPermissions permissions,
    TimeProvider time,
    WorkflowOptions options,
    RequestReceipt receipt,
    WorkflowMetrics metrics)
{
    /// <summary>True when someone else saves the unit of work (the Kafka consumer saves with its inbox row).</summary>
    /// <summary>How many called definitions one command reads at most.</summary>
    private const int MaxCallable = 32;

    public bool DeferSave { get; set; }

    public DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<Actor> ActorAsync(Guid subject, CancellationToken cancellationToken) =>
        Actor.Of(subject, await store.GroupsOfAsync(subject, cancellationToken), permissions.Current);

    /// <summary>A person who is not the caller, with the groups the directory holds; what they are permitted elsewhere is not known here.</summary>
    public async Task<Actor> PersonAsync(Guid subject, CancellationToken cancellationToken) =>
        Actor.Of(subject, await store.GroupsOfAsync(subject, cancellationToken), System.Collections.Frozen.FrozenSet<string>.Empty);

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
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(otherDefinitions);
        var main = definitions.Compile(definition);
        var readsSettings = ReadsSettings(definition);
        var pinned = new Dictionary<Guid, PinnedDefinition>();
        foreach (var id in otherDefinitions.Where(id => id != definition.Id).Distinct())
        {
            var other = await store.FindDefinitionAsync(id, cancellationToken)
                ?? throw new InvalidOperationException($"A case of the tree is pinned to definition {id}, which does not exist.");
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

        var memberships = await store.MembersOfAsync(
            [.. tree.Values.SelectMany(compiled => compiled.RecipientGroups).Distinct(StringComparer.Ordinal)], cancellationToken);
        var members = memberships
            .GroupBy(row => row.Group, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, IReadOnlyList<Guid> (group) => [.. group.Select(row => row.Subject).Distinct().Order()], StringComparer.Ordinal);
        var membersAt = memberships
            .GroupBy(row => row.Group + "|" + row.Scope, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, IReadOnlyList<Guid> (group) => [.. group.Select(row => row.Subject).Distinct().Order()], StringComparer.Ordinal);

        var workload = new Dictionary<string, IReadOnlyDictionary<Guid, QueueLoad>>(StringComparer.Ordinal);
        foreach (var compiled in tree.Values)
        {
            foreach (var queue in compiled.LoadedQueues)
            {
                var key = Distribution.QueueKey(compiled.Key, queue);
                if (!workload.ContainsKey(key))
                {
                    workload[key] = await store.QueueLoadsAsync(compiled.Key, queue, cancellationToken);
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
            MaxEventDataBytes = options.Engine.MaxEventDataBytes,
            WireSize = WireSize,
            JobTimeout = options.Jobs.GetDefaultTimeout(),
            JobRetries = options.Jobs.DefaultRetries,
            JobBackoff = options.Jobs.GetDefaultBackoff(),
            JobMaxBackoff = options.Jobs.GetMaxBackoff(),
            KeepMessagesFor = options.Messages.GetKeepFor(),
            Managers = await store.ManagersOfAsync(people, cancellationToken),
            ManagersOf = new HashSet<Guid>(people),
            Client = client,
            Pinned = pinned,
            Callable = callable,
            Settings = settings,
            Calendars = calendars,
            Members = members,
            MembersAt = membersAt,
            Workload = workload,
        };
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
    /// Loads the manager links of the people a rule asked for and the context did not hold: a rule can name a person
    /// through the data of the case. True when there were any: what was judged without them is judged again.
    /// </summary>
    public async Task<bool> LearnManagersAsync(EngineContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ManagersMissing.Count == 0)
        {
            return false;
        }

        Guid[] subjects = [.. context.ManagersMissing];
        context.AddManagers(subjects, await store.ManagersOfAsync(subjects, cancellationToken));
        return true;
    }

    /// <summary>The case with the context of its pinned definition version.</summary>
    public Task<(CaseWork Work, EngineContext Context)?> LoadAsync(Guid caseId, string? client, Actor? actor, CancellationToken cancellationToken) =>
        LoadAsync(caseId, client, actor, [], forChange: true, cancellationToken);

    /// <summary>The same for a read that changes nothing: the tree is not tracked, so nothing of it can be saved.</summary>
    public Task<(CaseWork Work, EngineContext Context)?> ReadAsync(Guid caseId, Actor? actor, CancellationToken cancellationToken) =>
        LoadAsync(caseId, null, actor, [], forChange: false, cancellationToken);

    /// <summary><paramref name="named"/>: people whose manager links are loaded besides the ones the case itself names.</summary>
    private async Task<(CaseWork Work, EngineContext Context)?> LoadAsync(
        Guid caseId, string? client, Actor? actor, IReadOnlyCollection<Guid> named, bool forChange, CancellationToken cancellationToken)
    {
        var work = forChange ? await store.LoadCaseAsync(caseId, cancellationToken) : await store.ReadCaseAsync(caseId, cancellationToken);
        if (work is null)
        {
            return null;
        }

        var definition = await store.FindDefinitionAsync(work.Case.DefinitionId, cancellationToken)
            ?? throw new InvalidOperationException($"Case {caseId} is pinned to a definition that does not exist.");
        // The holders of the open tasks too: an escalation entry may ask for the manager of the holder.
        Guid?[] people = [work.Case.StartedBy, actor?.Id, .. work.Root.Tree().SelectMany(member => member.Tasks).Select(task => task.Assignee)];
        Guid[] others = [.. work.Root.Tree().Select(member => member.Case.DefinitionId).Distinct()];
        var context = await ContextAsync(definition, work.Case.Scope, client, [.. people.OfType<Guid>().Concat(named).Distinct()], others, cancellationToken);

        // The people the data of the case names, whose manager a rule asks for.
        CaseEngine.AskManagers(context, work);
        await LearnManagersAsync(context, cancellationToken);
        return (work, context);
    }

    /// <summary>True when the client system owns the definition: it is its <c>owner</c>, or <c>access.clients</c> lists it.</summary>
    public bool Owns(string client, Definition definition) => definitions.Compile(definition).OwnedBy(client);

    /// <summary>
    /// Runs a command on a case. A command of a client system is applied only when that client owns the definition
    /// of the root of the case's tree (docs/WORKFLOW-PLAN.md §6.5); a caller with no client is a person or the
    /// service itself, and is judged by the rules of the engine.
    /// </summary>
    public Task<Result<(CaseWork Work, EngineContext Context)>> RunAsync(
        Guid caseId,
        string? client,
        Actor? actor,
        Func<EngineContext, CaseWork, Result> command,
        CancellationToken cancellationToken) =>
        RunAsync(caseId, client, actor, command, park: null, faultOnReceivers: false, judgedOnRoot: true, once: false, cancellationToken);

    /// <summary>
    /// A command that carries rows read before it (kept messages a case adopts): it is tried once. Those rows belong
    /// to the unit of work the lost attempt threw away, so they cannot be applied to a tree that is read again; the
    /// conflict goes to the caller, and the round that offers kept messages comes back to them.
    /// </summary>
    public Task<Result<(CaseWork Work, EngineContext Context)>> RunOnceAsync(
        Guid caseId,
        Func<EngineContext, CaseWork, Result> command,
        CancellationToken cancellationToken) =>
        RunAsync(caseId, null, null, command, park: null, faultOnReceivers: false, judgedOnRoot: true, once: true, cancellationToken);

    /// <summary>
    /// Runs a fact on a case: something that happened outside and cannot be refused for a data error of the case — a
    /// message. When the engine meets such an error, <paramref name="park"/> keeps the fact beside the incident and
    /// the answer is a success: the fact is applied when the incident is resolved (docs/WORKFLOW-PLAN.md §5.2b).
    /// </summary>
    public Task<Result<(CaseWork Work, EngineContext Context)>> RunFactAsync(
        Guid caseId,
        string? client,
        Func<EngineContext, CaseWork, Result> command,
        Func<EngineContext, CaseWork, Result> park,
        CancellationToken cancellationToken) =>
        RunAsync(caseId, client, null, command, park, faultOnReceivers: true, judgedOnRoot: true, once: false, cancellationToken);

    /// <summary>
    /// Each case of a saved tree that has a Continue timer goes on now, in a command of its own, the root first. One
    /// whose waiting work cannot be applied leaves an incident on that case alone; its timer stays for the timer
    /// round, as does the timer of a case somebody changed at the same moment.
    /// </summary>
    public async Task ContinueAsync(CaseWork tree, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var continues = tree.Root.Tree()
            .SelectMany(member => member.Timers.Where(timer => timer.Kind == TimerKind.Continue && timer.IsPending))
            .Select(timer => (timer.CaseId, timer.Id))
            .ToList();
        foreach (var (caseId, timerId) in continues)
        {
            store.Discard();
            try
            {
                await RunAsync(caseId, null, null, (context, work) => CaseEngine.FireTimer(context, work, timerId), cancellationToken);
            }
            catch (Exception exception) when (store.IsConflict(exception))
            {
                // The timer round fires it.
            }
        }

        store.Discard();
    }

    /// <summary>
    /// Runs the answer to a job. A client system is heard only when it owns the definition of the case the job
    /// belongs to: the workers of a called process are those of its own owner, not of the process that called it.
    /// </summary>
    public Task<Result<(CaseWork Work, EngineContext Context)>> RunForJobAsync(
        Guid caseId,
        string? client,
        Func<EngineContext, CaseWork, Result> command,
        Func<EngineContext, CaseWork, Result>? park,
        CancellationToken cancellationToken) =>
        RunAsync(caseId, client, null, command, park, faultOnReceivers: false, judgedOnRoot: false, once: false, cancellationToken);

    /// <summary>
    /// One command or fact on a case: up to 1 + <c>Workflow:Engine:CommandRetries</c> attempts. An attempt that
    /// loses the race for its case tree keeps nothing, and the command runs again on the tree as it then stands; the
    /// last conflict goes to the caller. A command whose save is deferred to its caller is not tried again here, and
    /// neither is one that asks for a single attempt (<paramref name="once"/>).
    /// </summary>
    private async Task<Result<(CaseWork Work, EngineContext Context)>> RunAsync(
        Guid caseId,
        string? client,
        Actor? actor,
        Func<EngineContext, CaseWork, Result> command,
        Func<EngineContext, CaseWork, Result>? park,
        bool faultOnReceivers,
        bool judgedOnRoot,
        bool once,
        CancellationToken cancellationToken)
    {
        var began = time.GetTimestamp();
        var outcome = "failed";
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var result = await ApplyAsync(caseId, client, actor, command, park, faultOnReceivers, judgedOnRoot, cancellationToken);
                    outcome = result.IsSuccess ? "applied" : "refused";
                    return result;
                }
                catch (Exception exception) when (!once && !DeferSave && attempt < options.Engine.CommandRetries && store.IsConflict(exception))
                {
                    store.Discard();
                    metrics.Retried();
                }
            }
        }
        finally
        {
            metrics.Trigger(time.GetElapsedTime(began), outcome);
        }
    }

    private async Task<Result<(CaseWork Work, EngineContext Context)>> ApplyAsync(
        Guid caseId,
        string? client,
        Actor? actor,
        Func<EngineContext, CaseWork, Result> command,
        Func<EngineContext, CaseWork, Result>? park,
        bool faultOnReceivers,
        bool judgedOnRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var loaded = await LoadAsync(caseId, client, actor, cancellationToken);
        if (loaded is not { } found)
        {
            return WorkflowErrors.Case.NotFound;
        }

        if (client is not null)
        {
            var judged = judgedOnRoot ? found.Work.Root.Case.DefinitionId : found.Work.Case.DefinitionId;
            var definition = judged == found.Context.DefinitionId ? found.Context.Definition : found.Context.Pinned[judged].Compiled;
            if (!definition.OwnedBy(client))
            {
                return WorkflowErrors.Client.NotOwner;
            }
        }

        // An earlier delivery of this request was applied: nothing runs again, and the case is answered as it stands.
        if (await IsRepeatAsync(cancellationToken))
        {
            return found;
        }

        var result = command(found.Context, found.Work);

        // The command asked for the manager of a person its own data named (an input, a message, a job result):
        // their links are loaded, and the command runs again on the case as it was stored.
        var named = new HashSet<Guid>();
        for (var round = 0; round < 2 && found.Context.ManagersMissing.Count > 0; round++)
        {
            named.UnionWith(found.Context.ManagersMissing);
            store.Discard();
            if (await LoadAsync(caseId, client, actor, named, forChange: true, cancellationToken) is not { } again)
            {
                return WorkflowErrors.Case.NotFound;
            }

            found = again;
            result = command(found.Context, found.Work);
        }

        if (result.IsFailure)
        {
            store.Discard();
            return await RecordFaultAsync(caseId, client, result, park, faultOnReceivers, cancellationToken) is { } kept
                ? kept
                : Result.Failure<(CaseWork, EngineContext)>([.. result.Errors]);
        }

        var saved = await CommitAsync(found.Work, isNew: false, cancellationToken);
        return saved.IsSuccess ? found : Result.Failure<(CaseWork, EngineContext)>([.. saved.Errors]);
    }

    /// <summary>
    /// A data error refused the command. Nothing of the command was kept; an incident on the case, as it is read
    /// again, says what happened, and counts the repeats while it stays open. A fact is kept beside it by
    /// <paramref name="park"/>, in the same save: the case as it then stands is answered, and null otherwise.
    /// With <paramref name="faultOnReceivers"/> a kept fact writes no incident here: each case it was kept for takes
    /// it in a command of its own, and the one that cannot gets the incident, on itself.
    /// </summary>
    private async Task<(CaseWork Work, EngineContext Context)?> RecordFaultAsync(
        Guid caseId, string? client, Result refused, Func<EngineContext, CaseWork, Result>? park, bool faultOnReceivers, CancellationToken cancellationToken)
    {
        var fault = refused.Errors.FirstOrDefault(error => error.Code == WorkflowErrors.Action.DataError.Code);
        if (fault is null || await LoadAsync(caseId, client, null, cancellationToken) is not { } fresh)
        {
            return null;
        }

        var cut = fault.Message.IndexOf(": ", StringComparison.Ordinal);
        var cause = cut > 0 ? fault.Message[..cut] : "ValueInvalid";
        var parked = park is not null && park(fresh.Context, fresh.Work).IsSuccess;
        if (!(parked && faultOnReceivers) && CaseEngine.RecordFault(fresh.Context, fresh.Work, cause, fault.Message).IsFailure)
        {
            store.Discard();
            return null;
        }

        // A refusal leaves no receipt: the same request, sent again after the repair, is judged again.
        var saved = await CommitAsync(fresh.Work, isNew: false, applied: parked, cancellationToken);
        return parked && saved.IsSuccess ? fresh : null;
    }

    public Task<Result> CommitAsync(CaseWork work, bool isNew, CancellationToken cancellationToken) =>
        CommitAsync(work, isNew, applied: true, cancellationToken);

    /// <summary>
    /// Saves what a command did. With <paramref name="applied"/> the receipt of the HTTP request goes into the same
    /// save, once for a request: the change and the proof that it was made cannot part. A text that is longer than
    /// the place it is stored in (a comment, a reason, a code a caller gave) refuses the whole command here, before
    /// the database is asked: nothing of it is kept, and the answer names the field.
    /// </summary>
    private async Task<Result> CommitAsync(CaseWork work, bool isNew, bool applied, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        store.Track(work, isNew);
        if (store.Overflows() is { Count: > 0 } tooLong)
        {
            store.Discard();
            return Result.Failure([.. tooLong]);
        }

        FactPublisher.Publish(outbox, work);
        var marks = applied && !DeferSave && receipt is { Key: not null, Saved: false, Repeat: false };
        if (marks)
        {
            store.Keep(new AppliedRequest(receipt.Key!, Now) { CaseId = work.Case.Id });
        }

        await SaveAsync(cancellationToken);
        receipt.Saved |= marks;
        metrics.Applied(work);
        return Result.Success();
    }

    /// <summary>
    /// Saves what a service outside the command pipeline changed (a person of the directory, a kept message): a text
    /// that cannot fit refuses the change, as <see cref="CommitAsync(CaseWork, bool, CancellationToken)"/> does.
    /// </summary>
    public async Task<Result> SaveCheckedAsync(CancellationToken cancellationToken)
    {
        if (store.Overflows() is { Count: > 0 } tooLong)
        {
            store.Discard();
            return Result.Failure([.. tooLong]);
        }

        await SaveAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// True when an earlier delivery of the HTTP request being served was applied. The store is asked once, before
    /// the request writes anything: a request that saves more than once is not a repeat of itself.
    /// </summary>
    public async Task<bool> IsRepeatAsync(CancellationToken cancellationToken)
    {
        if (receipt.Key is not { } key || DeferSave)
        {
            return false;
        }

        if (!receipt.Asked)
        {
            receipt.Asked = true;
            if (await store.FindAppliedAsync(key, cancellationToken) is { } before)
            {
                receipt.Repeat = true;
                receipt.RepeatCase = before.CaseId;
            }
        }

        return receipt.Repeat;
    }

    /// <summary>The case an earlier delivery of the HTTP request being served was applied to, or null when the request is new.</summary>
    public async Task<Guid?> RepeatedCaseAsync(CancellationToken cancellationToken) =>
        await IsRepeatAsync(cancellationToken) ? receipt.RepeatCase : null;

    public Task SaveAsync(CancellationToken cancellationToken) => DeferSave ? Task.CompletedTask : store.SaveAsync(cancellationToken);

    /// <summary>
    /// The read rule of a case for one person (<see cref="CaseEngine.MayRead"/>), with the one grant a loaded case
    /// cannot show: a task of the tree the person completed. Every read of a case, its history or a task asks here.
    /// </summary>
    public async Task<bool> MayReadAsync(EngineContext context, CaseWork work, Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(actor);
        return CaseEngine.MayRead(context, work, actor, completed: false)
            || CaseEngine.MayRead(context, work, actor, completed: await store.CompletedInTreeAsync(work.Root.Case.Id, actor.Id, cancellationToken));
    }

    /// <summary>
    /// The bytes a text takes as a string inside an event. The outbox writes events with the web defaults of
    /// System.Text.Json, whose encoder writes a quote, and every letter outside ASCII, as six bytes.
    /// </summary>
    public static int WireSize(string text) => System.Text.Json.JsonEncodedText.Encode(text).EncodedUtf8Bytes.Length;

    /// <summary>True when a JSON text a caller sent is no larger than the data of one case may be. Null fits.</summary>
    public bool Fits(string? json) => json is null || System.Text.Encoding.UTF8.GetByteCount(json) <= options.Engine.MaxDataBytes;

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
            // The topic is the one whose counter numbered the fact (FactStreams): CaseSeq has no gap on its topic.
            var topic = FactStreams.Of(fact.Kind) switch
            {
                FactStream.Tasks => WorkflowTopics.Tasks,
                FactStream.Jobs => WorkflowTopics.Jobs,
                _ => WorkflowTopics.Cases,
            };
            switch (fact.Kind)
            {
                case FactKind.CaseStarted when !c.IsRoot:
                    outbox.Enqueue(topic, key, new ChildCaseStarted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, c.Scope, fact.ToStep ?? c.Step, c.StartedBy, c.StartedByClient));
                    break;
                case FactKind.CaseStarted:
                    outbox.Enqueue(topic, key, new CaseStarted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, c.Scope, fact.ToStep ?? c.Step, c.StartedBy, c.StartedByClient));
                    break;
                case FactKind.StepChanged:
                    outbox.Enqueue(topic, key, new CaseStepChanged(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.FromStep ?? string.Empty, fact.ToStep ?? string.Empty, fact.Transition, fact.Trigger ?? string.Empty));
                    break;
                case FactKind.CaseCompleted when !c.IsRoot:
                    outbox.Enqueue(topic, key, new ChildCaseCompleted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Outcome ?? string.Empty));
                    break;
                case FactKind.CaseCompleted:
                    outbox.Enqueue(topic, key, new CaseCompleted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Outcome ?? string.Empty));
                    break;
                case FactKind.CaseCancelled when !c.IsRoot:
                    outbox.Enqueue(topic, key, new ChildCaseCancelled(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Reason ?? string.Empty));
                    break;
                case FactKind.CaseCancelled:
                    outbox.Enqueue(topic, key, new CaseCancelled(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Reason ?? string.Empty));
                    break;
                case FactKind.SignalRaised:
                    outbox.Enqueue(topic, key, new CaseSignalRaised(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.SignalType ?? string.Empty, fact.PayloadJson ?? "{}"));
                    break;
                case FactKind.TaskCreated when task is not null:
                    outbox.Enqueue(topic, key, new TaskCreated(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, task.Step, task.QueueCode, task.DueAt));
                    break;
                case FactKind.TaskAssigned when task is not null && fact.Subject is { } assignee:
                    outbox.Enqueue(topic, key, new TaskAssigned(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, assignee, null, fact.Cause ?? string.Empty));
                    break;
                case FactKind.TaskReleased when task is not null && fact.Subject is { } previous:
                    outbox.Enqueue(topic, key, new TaskReleased(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, previous, fact.Cause ?? string.Empty));
                    break;
                case FactKind.TaskCompleted when task is not null && fact.Subject is { } completedBy:
                    outbox.Enqueue(topic, key, new TaskCompleted(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, fact.Outcome ?? string.Empty, completedBy, null));
                    break;
                case FactKind.TaskCancelled when task is not null:
                    outbox.Enqueue(topic, key, new TaskCancelled(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id));
                    break;
                case FactKind.TaskOverdue when task is not null:
                    outbox.Enqueue(topic, key, new TaskOverdue(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, task.DueAt ?? fact.At));
                    break;
                case FactKind.TaskEscalated when task is not null:
                    outbox.Enqueue(topic, key, new TaskEscalated(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task.Id, fact.Entry ?? 0, fact.Action ?? string.Empty));
                    break;
                case FactKind.NotificationRequested when fact.Template is { } template:
                    outbox.Enqueue(topic, key, new TaskNotificationRequested(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, task?.Id, template, [.. fact.Recipients.Select(person => new NotificationRecipient(person))]));
                    break;
                case FactKind.JobCreated when job is not null:
                    outbox.Enqueue(topic, key, new JobCreated(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, job.Id, job.JobType, job.Attempt, job.Input, job.DeadlineAt));
                    break;
                case FactKind.CaseSuspended:
                    outbox.Enqueue(topic, key, new CaseSuspended(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.Reason ?? string.Empty));
                    break;
                case FactKind.CaseVersionChanged:
                    outbox.Enqueue(topic, key, new CaseVersionChanged(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, fact.FromVersion ?? c.DefinitionVersion, c.DefinitionVersion, fact.Subject ?? Guid.Empty));
                    break;
                case FactKind.CaseResumed:
                    outbox.Enqueue(topic, key, new CaseResumed(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At));
                    break;
                case FactKind.IncidentRaised when fact.Incident is { } raised:
                    outbox.Enqueue(topic, key, new CaseIncidentRaised(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, raised.Id, raised.Kind.ToString(), raised.Cause));
                    break;
                case FactKind.IncidentResolved when fact.Incident is { } settled:
                    outbox.Enqueue(topic, key, new CaseIncidentResolved(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, settled.Id, fact.Resolution ?? string.Empty));
                    break;
                case FactKind.JobCancelled when job is not null:
                    outbox.Enqueue(topic, key, new JobCancelled(c.Id, c.RootCaseId, c.ParentCaseId, c.BranchCode, c.DefinitionKey, c.DefinitionVersion, c.BusinessKey,
                        c.CommandKey, fact.Seq, fact.At, job.Id));
                    break;
                default:
                    break;
            }
        }
    }
}
