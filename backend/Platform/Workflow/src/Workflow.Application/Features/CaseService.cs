using System.Text.Json;
using BB.Domain;
using Workflow.Application.Cases;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;
using Workflow.Domain.Rules;

namespace Workflow.Application.Features;

public sealed record StartCaseInput(
    string DefinitionKey,
    string? BusinessKey,
    string? Scope,
    int? Version,
    string? VariablesJson,
    Guid? Starter,
    string? Client);

/// <summary>What a person or a client system sends with a manual transition.</summary>
/// <summary><paramref name="StepVisit"/>: the visit a case action was offered at; a task action needs none, its task names it.</summary>
public sealed record ActionInput(string Transition, string? InputsJson, string? Comment, string? Reason, int? StepVisit = null);

/// <summary>Start cases, read them, and act on them outside a task.</summary>
public sealed class CaseService(IWorkflowStore store, CaseRunner runner, DefinitionCache definitions, ICallerPermissions permissions)
{
    public const int MaxBusinessKeyLength = 128;

    /// <summary>How many lines of a record one call answers when it does not say.</summary>
    public const int HistoryPage = 200;

    /// <summary>The most lines of a record one call answers.</summary>
    public const int HistoryPageMax = 1000;

    /// <summary>The permission that lets its holder read every case.</summary>
    public const string ReadAllPermission = "Workflow.Cases.ReadAll";

    /// <summary>
    /// Starts a case. A business key that already has an open case answers that case instead of a second one, to a
    /// caller who passes the start rule and may read it; one who may not read it learns only that the key is taken.
    /// </summary>
    public async Task<Result<StartedCaseDto>> StartAsync(StartCaseInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope ?? Definition.DefaultScope;
        var definition = input.Version is { } version
            ? await store.FindDefinitionVersionAsync(input.DefinitionKey, scope, version, cancellationToken)
            : await store.FindLiveDefinitionAsync(input.DefinitionKey, scope, cancellationToken)
                ?? await store.FindLiveDefinitionAsync(input.DefinitionKey, Definition.DefaultScope, cancellationToken);
        if (definition is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        if (definition.Status != DefinitionStatus.Published)
        {
            return WorkflowErrors.Definition.NotPublished;
        }

        // Before anything is read for the caller: a client system starts, and is answered about, only what it owns.
        if (input.Client is { } client && !runner.Owns(client, definition))
        {
            return WorkflowErrors.Client.NotOwner;
        }

        if (input.BusinessKey is { } businessKey && !IsBusinessKey(businessKey))
        {
            return WorkflowErrors.Case.BusinessKeyRequired;
        }

        if (!runner.Fits(input.VariablesJson) || !CaseRunner.TryReadMap(input.VariablesJson, out var variables))
        {
            return WorkflowErrors.Case.VariablesInvalid;
        }

        var starter = input.Starter is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;

        // An earlier delivery of this request started the case: it is answered as it stands, and nothing starts twice.
        if (await runner.RepeatedCaseAsync(cancellationToken) is { } before && await runner.LoadAsync(before, input.Client, starter, cancellationToken) is { } known)
        {
            return new StartedCaseDto(Describe(known.Context, known.Work, starter), Created: false);
        }

        var context = await runner.ContextAsync(definition, scope, input.Client, starter is null ? [] : [starter.Id], [], cancellationToken);
        if (input.BusinessKey is not null
            && await store.FindOpenCaseIdAsync($"{definition.Key}|{scope}|{input.BusinessKey}", cancellationToken) is { } open
            && await runner.LoadAsync(open, input.Client, starter, cancellationToken) is { } existing)
        {
            // A repeat is judged like a first start, so it is never a way around the rule of who may start.
            var allowed = CaseEngine.MayStart(context, new StartRequest(input.BusinessKey, scope, variables, starter));
            if (allowed.IsFailure)
            {
                store.Discard();
                return Result.Failure<StartedCaseDto>([.. allowed.Errors]);
            }

            // The case is shown to a caller who may read it, and to the client system that owns it. Anyone else
            // learns only that the business key is taken.
            return input.Client is not null || await MayReadAsync(existing.Context, existing.Work, starter, cancellationToken)
                ? new StartedCaseDto(Describe(existing.Context, existing.Work, starter), Created: false)
                : WorkflowErrors.Case.AlreadyOpen;
        }

        var kept = input.BusinessKey is null ? [] : await store.KeptForKeyAsync(definition.Key, scope, input.BusinessKey, cancellationToken);
        var started = CaseEngine.Start(context, new StartRequest(input.BusinessKey, scope, variables, starter) { Kept = kept });

        // A rule asked for the manager of a person the variables name: their links are loaded, and the case starts again.
        for (var round = 0; round < 2 && await runner.LearnManagersAsync(context, cancellationToken); round++)
        {
            store.Discard();
            kept = input.BusinessKey is null ? [] : await store.KeptForKeyAsync(definition.Key, scope, input.BusinessKey, cancellationToken);
            started = CaseEngine.Start(context, new StartRequest(input.BusinessKey, scope, variables, starter) { Kept = kept });
        }

        if (started.IsFailure)
        {
            store.Discard();
            return Result.Failure<StartedCaseDto>([.. started.Errors]);
        }

        var saved = await runner.CommitAsync(started.Value, isNew: true, cancellationToken);
        return saved.IsSuccess
            ? new StartedCaseDto(Describe(context, started.Value, starter), Created: true)
            : Result.Failure<StartedCaseDto>([.. saved.Errors]);
    }

    public async Task<Result<CaseDto>> GetAsync(Guid id, Guid? reader, CancellationToken cancellationToken)
    {
        // A case the caller may not read is answered like one that does not exist.
        var actor = reader is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return await runner.ReadAsync(id, actor, cancellationToken) is { } found && await MayReadAsync(found.Context, found.Work, actor, cancellationToken)
            ? Describe(found.Context, found.Work, actor)
            : WorkflowErrors.Case.NotFound;
    }

    /// <summary>
    /// The cases the reader may read, the newest first; with <paramref name="mine"/> only the ones they started.
    /// The list applies the grants of <see cref="CaseEngine.MayRead"/> in its query: what it shows is what opens.
    /// </summary>
    public async Task<IReadOnlyList<CaseSummaryDto>> ListAsync(Guid? reader, bool mine, int take, CancellationToken cancellationToken)
    {
        take = Math.Clamp(take, 1, 200);
        if (!mine && permissions.Current.Contains(ReadAllPermission))
        {
            return [.. (await store.ListCasesAsync(null, take, cancellationToken)).Select(CaseSummaryDto.Of)];
        }

        if (reader is not { } subject)
        {
            return [];
        }

        if (mine)
        {
            return [.. (await store.ListCasesAsync(subject, take, cancellationToken)).Select(CaseSummaryDto.Of)];
        }

        var actor = await runner.ActorAsync(subject, cancellationToken);
        var open = new List<Guid>();
        var scoped = new List<(Guid Definition, string Scope)>();
        var managed = new List<(Guid Definition, string Source, string Relation)>();
        foreach (var definition in await store.ListDefinitionsAsync(cancellationToken))
        {
            if (definition.Status == DefinitionStatus.Draft || definitions.Compile(definition).Document is not { Access: { } access } document)
            {
                continue;
            }

            var read = Lets(access.Read, document.Owner, actor);
            var administer = Lets(access.Administer, document.Owner, actor);
            if (read.Everywhere || administer.Everywhere)
            {
                open.Add(definition.Id);
            }
            else
            {
                scoped.AddRange(read.Scopes.Concat(administer.Scopes).Distinct(StringComparer.Ordinal).Select(scope => (definition.Id, scope)));
                managed.AddRange(new[] { access.Read, access.Administer }
                    .Select(rule => rule?.ManagerOf)
                    .Where(managerOf => managerOf is { Of: StarterSubject })
                    .Select(managerOf => (definition.Id, managerOf!.EffectiveSource(document.Owner), managerOf.EffectiveRelation))
                    .Distinct());
            }
        }

        return [.. (await store.ListReadableCasesAsync(actor, open, scoped, managed, take, cancellationToken)).Select(CaseSummaryDto.Of)];
    }

    public Task<Result<IReadOnlyList<HistoryDto>>> HistoryAsync(Guid id, Guid? reader, CancellationToken cancellationToken) =>
        HistoryAsync(id, reader, null, null, cancellationToken);

    /// <summary>
    /// The record of a case in order, a page at a time: up to <paramref name="take"/> lines (<see cref="HistoryPage"/>
    /// when not said, <see cref="HistoryPageMax"/> at most) after the line numbered <paramref name="after"/>. A page
    /// that comes back full is followed by asking again with the number of its last line.
    /// </summary>
    public async Task<Result<IReadOnlyList<HistoryDto>>> HistoryAsync(Guid id, Guid? reader, long? after, int? take, CancellationToken cancellationToken)
    {
        var actor = reader is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        if (await runner.ReadAsync(id, actor, cancellationToken) is not { } found || !await MayReadAsync(found.Context, found.Work, actor, cancellationToken))
        {
            return WorkflowErrors.Case.NotFound;
        }

        var lines = await store.HistoryAsync(id, after ?? 0, Math.Clamp(take ?? HistoryPage, 1, HistoryPageMax), cancellationToken);
        return Result.Success<IReadOnlyList<HistoryDto>>([.. lines.Select(HistoryDto.Of)]);
    }

    /// <summary>A case action: a manual transition the step offers on the case itself.</summary>
    public async Task<Result<CaseDto>> ActAsync(Guid id, Guid subject, ActionInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!runner.Fits(input.InputsJson) || !CaseRunner.TryReadMap(input.InputsJson, out var inputs))
        {
            return WorkflowErrors.Action.InputsInvalid;
        }

        if (input.StepVisit is not { } visit)
        {
            return WorkflowErrors.Action.StepVisitRequired;
        }

        var actor = await runner.ActorAsync(subject, cancellationToken);
        var action = new ManualAction(input.Transition, inputs, input.Comment, input.Reason);
        return Answer(await runner.RunAsync(id, null, actor, (context, work) => CaseEngine.Act(context, work, actor, action, visit), cancellationToken), actor);
    }

    public async Task<Result<CaseDto>> CancelAsync(Guid id, string reason, Guid? by, string? client, CancellationToken cancellationToken)
    {
        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.Cancel(context, work, reason, actor), cancellationToken), actor);
    }

    /// <summary>Stops a root case and its whole tree for a while; nothing is lost.</summary>
    public async Task<Result<CaseDto>> SuspendAsync(Guid id, string? reason, Guid? by, string? client, CancellationToken cancellationToken)
    {
        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.Suspend(context, work, reason, actor), cancellationToken), actor);
    }

    /// <summary>A suspended tree runs again, and what waited meanwhile is applied.</summary>
    public async Task<Result<CaseDto>> ResumeAsync(Guid id, string? reason, Guid? by, string? client, CancellationToken cancellationToken)
    {
        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        var resumed = await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.Resume(context, work, reason, actor), cancellationToken);
        if (resumed.IsFailure || runner.DeferSave)
        {
            return Answer(resumed, actor);
        }

        // The resume is saved. Each case now goes on in a command of its own, the root first: one whose waiting work
        // cannot be applied leaves an incident on that case alone, and the timer round tries its Continue again.
        await runner.ContinueAsync(resumed.Value.Work, cancellationToken);
        return await runner.LoadAsync(id, client, actor, cancellationToken) is { } now
            ? Describe(now.Context, now.Work, actor)
            : Answer(resumed, actor);
    }

    /// <summary>An operator's repair: the case is put at another step of its own flow.</summary>
    public async Task<Result<CaseDto>> MoveAsync(Guid id, string? to, string? reason, Guid? by, string? client, CancellationToken cancellationToken)
    {
        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(
            await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.MoveTo(context, work, to ?? string.Empty, reason, actor), cancellationToken), actor);
    }

    public async Task<Result<CaseDto>> SetVariablesAsync(Guid id, string? variablesJson, Guid? by, string? client, CancellationToken cancellationToken)
    {
        if (!runner.Fits(variablesJson) || !CaseRunner.TryReadMap(variablesJson, out var values))
        {
            return WorkflowErrors.Case.VariablesInvalid;
        }

        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.SetVariables(context, work, values, actor), cancellationToken), actor);
    }

    /// <summary>The open case of a business key, for commands that name a case that way.</summary>
    public async Task<Guid?> FindOpenAsync(string definitionKey, string? scope, string businessKey, CancellationToken cancellationToken) =>
        await store.FindOpenCaseIdAsync($"{definitionKey}|{scope ?? Definition.DefaultScope}|{businessKey}", cancellationToken);

    public static bool IsBusinessKey(string key) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= MaxBusinessKeyLength && !key.Contains('|', StringComparison.Ordinal);

    internal static CaseDto Describe(EngineContext context, CaseWork work, Actor? actor)
    {
        var @case = work.Case;
        var definition = context.Definition;
        IReadOnlyList<ActionDto> ActionsOf(bool onTask) =>
            actor is null ? [] : [.. CaseEngine.Offered(context, work, actor, onTask).Select(ActionDto.Of)];

        var variables = (DataValue.Parse(@case.Data).AsMap() ?? OrderedMap<DataValue>.Empty)
            .Select(entry => KeyValuePair.Create(entry.Key, definition.FindVariable(entry.Key) is { EffectiveSensitive: true } ? DataValue.Of("***") : entry.Value))
            .ToOrderedMap();
        using var json = JsonDocument.Parse(new DataMap(variables).ToJson());
        var taskActions = ActionsOf(onTask: true);
        return new CaseDto(
            @case.Id,
            @case.DefinitionKey,
            @case.DefinitionVersion,
            @case.BusinessKey,
            @case.Scope,
            @case.Status.ToString(),
            @case.Step,
            @case.Outcome,
            @case.Priority,
            json.RootElement.Clone(),
            @case.StartedBy,
            @case.StartedAt,
            @case.ClosedAt,
            [.. work.Tasks.Where(task => task.IsOpen).Select(task => TaskDto.Of(task, MayWork(task, actor) ? taskActions : []))],
            ActionsOf(onTask: false),
            [.. work.Timers.Where(timer => timer.IsPending).OrderBy(timer => timer.DueAt).Select(timer => new TimerDto(timer.Id, timer.Kind.ToString(), timer.Ref, timer.DueAt))],
            @case.RootCaseId,
            @case.ParentCaseId,
            @case.BranchCode,
            [.. work.Children.Select(child => new ChildCaseDto(child.Case.Id, child.Case.DefinitionKey, child.Case.BranchCode, child.Case.Step, child.Case.Status.ToString()))],
            [.. work.Incidents.Where(incident => incident.IsOpen).Select(IncidentDto.Of)],
            @case.StepVisit);
    }

    /// <summary>Whether the caller may read the case: by the permission for every case, or by the rule of the case.</summary>
    private async Task<bool> MayReadAsync(EngineContext context, CaseWork work, Actor? actor, CancellationToken cancellationToken) =>
        permissions.Current.Contains(ReadAllPermission) || (actor is not null && await runner.MayReadAsync(context, work, actor, cancellationToken));

    /// <summary>
    /// The part of an access rule that is the same for every case of the definition: the people it names by id, the
    /// groups and the permission. It lets the person in at every scope, or — a rule that is `scoped`, a membership at
    /// one scope — at the scopes it names. The starter and the starter's manager are asked of each case by the query.
    /// </summary>
    private static (bool Everywhere, IReadOnlyList<string> Scopes) Lets(ActorRule? rule, string owner, Actor actor)
    {
        if (rule is null)
        {
            return (false, []);
        }

        if (rule.Permission is { } permission && actor.Permissions.Contains(permission))
        {
            return (true, []);
        }

        if (rule.Users.OrEmpty().OfType<LiteralUser>().Any(user => Guid.TryParse(user.Subject, out var named) && named == actor.Id))
        {
            return (true, []);
        }

        var scopes = new List<string>();
        foreach (var group in rule.Groups.OrEmpty().Select(group => group.Qualified(owner)))
        {
            var held = actor.ScopesOf(group).ToList();
            if (held.Count > 0 && (!rule.EffectiveScoped || held.Contains(Definition.DefaultScope)))
            {
                return (true, []);
            }

            scopes.AddRange(held);
        }

        return (false, scopes);
    }

    /// <summary>True when the person holds the task, or may take it because it is Ready and they are a candidate.</summary>
    internal static bool MayWork(WorkTask task, Actor? actor) =>
        actor is not null && task.IsOpen && (task.Assignee == actor.Id || (task.Assignee is null && IsCandidate(task, actor)));

    internal static bool IsCandidate(WorkTask task, Actor actor)
    {
        var id = actor.Id.ToString("D");
        return task.Candidates.Any(candidate => candidate.Kind switch
        {
            CandidateKind.User => candidate.Value == id,
            CandidateKind.Group => actor.In(candidate.Value, candidate.Scope),
            CandidateKind.Permission => actor.Permissions.Contains(candidate.Value),
            _ => false,
        });
    }

    private static Result<CaseDto> Answer(Result<(CaseWork Work, EngineContext Context)> result, Actor? actor) =>
        result.IsSuccess ? Describe(result.Value.Context, result.Value.Work, actor) : Result.Failure<CaseDto>([.. result.Errors]);
}
