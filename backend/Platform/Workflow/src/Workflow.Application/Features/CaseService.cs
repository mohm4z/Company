using System.Globalization;
using System.Text.Json;
using BB.Application.Paging;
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
public sealed record ActionInput(string Transition, string? InputsJson, string? Comment, string? Reason);

/// <summary>Start cases, read them, and act on them outside a task.</summary>
public sealed class CaseService(IWorkflowStore store, CaseRunner runner, ICallerPermissions permissions)
{
    public const int MaxBusinessKeyLength = 128;

    /// <summary>The permission that lets its holder read every case.</summary>
    public const string ReadAllPermission = "Workflow.Cases.ReadAll";

    /// <summary>Starts a case. A business key that already has an open case answers that case instead of a second one.</summary>
    public Task<Result<StartedCaseDto>> StartAsync(StartCaseInput input, CancellationToken cancellationToken) =>
        StartAsync(input, retryAdmission: true, cancellationToken);

    private async Task<Result<StartedCaseDto>> StartAsync(StartCaseInput input, bool retryAdmission, CancellationToken cancellationToken)
    {
        using var measurement = WorkflowMeasurements.MeasureTrigger();
        ArgumentNullException.ThrowIfNull(input);
        var scope = input.Scope ?? Definition.DefaultScope;
        if (scope.Length is < 1 or > 100) return WorkflowErrors.Action.InputsInvalid with { Field = "scope" };
        var definition = input.Version is { } version
            ? await FindStartVersionAsync(input.DefinitionKey, scope, version, cancellationToken)
            : await store.FindLiveDefinitionAsync(input.DefinitionKey, scope, cancellationToken)
                ?? await store.FindLiveDefinitionAsync(input.DefinitionKey, Definition.DefaultScope, cancellationToken);
        if (definition is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        if (input.BusinessKey is { } businessKey && !IsBusinessKey(businessKey))
        {
            return WorkflowErrors.Case.BusinessKeyRequired;
        }

        if (!CaseRunner.TryReadMap(input.VariablesJson, out var variables))
        {
            return WorkflowErrors.Case.VariablesInvalid;
        }

        var starter = input.Starter is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        var context = await runner.ContextAsync(definition, scope, input.Client, starter is null ? [] : [starter.Id], [], cancellationToken, variables.Values);
        var request = new StartRequest(input.BusinessKey, scope, variables, starter);
        if (input.BusinessKey is not null
            && await store.FindOpenCaseIdAsync($"{definition.Key}|{scope}|{input.BusinessKey}", cancellationToken) is { } open
            && await runner.LoadAsync(open, input.Client, starter, cancellationToken) is { } existing)
        {
            var preconditions = CaseEngine.PrepareStart(context, request);
            if (preconditions.IsFailure)
            {
                return Result.Failure<StartedCaseDto>([.. preconditions.Errors]);
            }

            if (input.Client is { } client
                ? !existing.Context.Definition.AllowsClient(client)
                : !await MayReadAsync(existing.Context, existing.Work, starter, cancellationToken))
            {
                return WorkflowErrors.Case.NotFound;
            }

            return new StartedCaseDto(Describe(existing.Context, existing.Work, starter), Created: false);
        }

        var kept = input.BusinessKey is null ? [] : await store.KeptForKeyAsync(definition.Key, scope, input.BusinessKey, cancellationToken);
        var started = CaseEngine.Start(context, request with { Kept = kept });
        if (started.IsFailure)
        {
            WorkflowMeasurements.RefusedStarts.Add(1);
            store.Discard();
            return Result.Failure<StartedCaseDto>([.. started.Errors]);
        }

        try
        {
            await runner.CommitAsync(started.Value, isNew: true, cancellationToken);
        }
        catch (OpenCaseExistsException) when (retryAdmission)
        {
            // Reload the winner and run the normal duplicate-start ownership and read checks.
            store.Discard();
            return await StartAsync(input, retryAdmission: false, cancellationToken);
        }
        catch (QueueCapacityException)
        {
            store.Discard();
            if (retryAdmission)
            {
                return await StartAsync(input, retryAdmission: false, cancellationToken);
            }
            return WorkflowErrors.Task.CapacityReached;
        }
        catch (ValueTooLongException tooLong)
        {
            store.Discard();
            return WorkflowErrors.Action.InputsInvalid with { Field = tooLong.Field };
        }
        return new StartedCaseDto(Describe(context, started.Value, starter), Created: true);
    }

    private async Task<Definition?> FindStartVersionAsync(string key, string scope, int version, CancellationToken cancellationToken)
    {
        var scoped = await store.FindDefinitionVersionAsync(key, scope, version, cancellationToken);
        if (scoped is { Status: not DefinitionStatus.Draft } || scope == Definition.DefaultScope)
        {
            return scoped is { Status: not DefinitionStatus.Draft } ? scoped : null;
        }

        var fallback = await store.FindDefinitionVersionAsync(key, Definition.DefaultScope, version, cancellationToken);
        return fallback is { Status: not DefinitionStatus.Draft } ? fallback : null;
    }

    public async Task<Result<CaseDto>> GetAsync(Guid id, Guid? reader, CancellationToken cancellationToken)
    {
        // A case the caller may not read is answered like one that does not exist.
        var actor = reader is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return await runner.LoadAsync(id, null, actor, cancellationToken) is { } found && await MayReadAsync(found.Context, found.Work, actor, cancellationToken)
            ? Describe(found.Context, found.Work, actor)
            : WorkflowErrors.Case.NotFound;
    }

    /// <summary>
    /// The cases the reader may read, the newest first; with <paramref name="mine"/> only the ones they started.
    /// The list knows the rules that need no case to be asked: the starter, the tasks, and the groups and the
    /// permission of the definition's <c>access</c>.
    /// </summary>
    public async Task<IReadOnlyList<CaseSummaryDto>> ListAsync(Guid? reader, bool mine, int take, CancellationToken cancellationToken)
    {
        return await ReadCasesAsync(reader, mine, Math.Clamp(take, 1, 200), null, cancellationToken);
    }

    public async Task<Result<CursorPage<CaseSummaryDto>>> PageAsync(Guid? reader, bool mine, string? cursor, int size, CancellationToken cancellationToken)
    {
        var view = mine ? "cases.mine" : "cases";
        if (!WorkCursor.TryRead(cursor, view, size, out var after)) return WorkCursor.Invalid;
        var rows = await ReadCasesAsync(reader, mine, size + 1, after, cancellationToken);
        return WorkCursor.Page(rows, size, view, row => new WorkCursor(row.StartedAtUtc, row.Id));
    }

    private async Task<IReadOnlyList<CaseSummaryDto>> ReadCasesAsync(Guid? reader, bool mine, int take, WorkCursor? after, CancellationToken cancellationToken)
    {
        if (!mine && permissions.Current.Contains(ReadAllPermission))
        {
            return [.. (await store.ListCasesAsync(null, take, cancellationToken, after)).Select(CaseSummaryDto.Of)];
        }

        if (reader is not { } subject)
        {
            return [];
        }

        if (mine)
        {
            return [.. (await store.ListCasesAsync(subject, take, cancellationToken, after)).Select(CaseSummaryDto.Of)];
        }

        var actor = await runner.ActorAsync(subject, cancellationToken);
        var result = new List<CaseSummaryDto>(take);
        const int batch = 64;
        while (result.Count < take)
        {
            var roots = await store.ListCasesAsync(null, batch, cancellationToken, after);
            if (roots.Count > 0) after = new WorkCursor(roots[^1].StartedAt, roots[^1].Id);
            foreach (var root in roots)
            {
                if (await runner.LoadAsync(root.Id, null, actor, cancellationToken) is { } loaded
                    && await MayReadAsync(loaded.Context, loaded.Work, actor, cancellationToken))
                {
                    result.Add(CaseSummaryDto.Of(root));
                    if (result.Count == take)
                    {
                        break;
                    }
                }
            }

            if (roots.Count < batch)
            {
                break;
            }
        }

        return result;
    }

    public async Task<Result<CursorPage<HistoryDto>>> HistoryPageAsync(Guid id, Guid? reader, long cursor, int pageSize, CancellationToken cancellationToken)
    {
        if (cursor < 0 || pageSize is < 1 or > 200)
        {
            return Error.Validation("Workflow.History.Page", "Use a non-negative cursor and a page size between 1 and 200.");
        }

        var result = await HistoryAsync(id, reader, cancellationToken, cursor, pageSize + 1);
        if (result.IsFailure)
        {
            return Result.Failure<CursorPage<HistoryDto>>([.. result.Errors]);
        }

        var rows = result.Value;
        var next = rows.Count > pageSize ? rows[pageSize - 1].Seq.ToString(CultureInfo.InvariantCulture) : null;
        return new CursorPage<HistoryDto>([.. rows.Take(pageSize)], next, null);
    }

    public Task<Result<IReadOnlyList<HistoryDto>>> HistoryAsync(Guid id, Guid? reader, CancellationToken cancellationToken) =>
        HistoryAsync(id, reader, cancellationToken, 0, 200);

    private async Task<Result<IReadOnlyList<HistoryDto>>> HistoryAsync(Guid id, Guid? reader, CancellationToken cancellationToken, long after, int take)
    {
        var actor = reader is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        if (await runner.LoadAsync(id, null, actor, cancellationToken) is not { } found || !await MayReadAsync(found.Context, found.Work, actor, cancellationToken))
        {
            return WorkflowErrors.Case.NotFound;
        }

        var lines = await store.HistoryAsync(id, after, take, cancellationToken);
        return Result.Success<IReadOnlyList<HistoryDto>>([.. lines.Select(HistoryDto.Of)]);
    }

    /// <summary>A case action: a manual transition the step offers on the case itself.</summary>
    public async Task<Result<CaseDto>> ActAsync(Guid id, Guid subject, ActionInput input, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!CaseRunner.TryReadMap(input.InputsJson, out var inputs))
        {
            return WorkflowErrors.Action.InputsInvalid;
        }

        var actor = await runner.ActorAsync(subject, cancellationToken);
        var action = new ManualAction(input.Transition, inputs, input.Comment, input.Reason);
        return Answer(await runner.RunAsync(id, null, actor, (context, work) => CaseEngine.Act(context, work, actor, action), cancellationToken, expected: expected, named: inputs.Values), actor);
    }

    public async Task<Result<CaseDto>> CancelAsync(Guid id, string reason, Guid? by, string? client, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.Cancel(context, work, reason, actor), cancellationToken, expected: expected), actor);
    }

    /// <summary>Stops a root case and its whole tree for a while; nothing is lost.</summary>
    public async Task<Result<CaseDto>> SuspendAsync(Guid id, string? reason, Guid? by, string? client, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.Suspend(context, work, reason, actor), cancellationToken, expected: expected), actor);
    }

    /// <summary>A suspended tree runs again, and what waited meanwhile is applied.</summary>
    public async Task<Result<CaseDto>> ResumeAsync(Guid id, string? reason, Guid? by, string? client, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.Resume(context, work, reason, actor), cancellationToken, expected: expected), actor);
    }

    /// <summary>An operator's repair: the case is put at another step of its own flow.</summary>
    public async Task<Result<CaseDto>> MoveAsync(Guid id, string? to, string? reason, Guid? by, string? client, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(
            await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.MoveTo(context, work, to ?? string.Empty, reason, actor), cancellationToken, expected: expected), actor);
    }

    public async Task<Result<CaseDto>> SetVariablesAsync(Guid id, string? variablesJson, Guid? by, string? client, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        if (!CaseRunner.TryReadMap(variablesJson, out var values))
        {
            return WorkflowErrors.Case.VariablesInvalid;
        }

        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        return Answer(await runner.RunAsync(id, client, actor, (context, work) => CaseEngine.SetVariables(context, work, values, actor), cancellationToken, expected: expected, named: values.Values), actor);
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
            [.. work.Tasks.Where(task => task.IsOpen).Select(task => TaskService.DescribeTask(context, work, task, actor))],
            ActionsOf(onTask: false),
            [.. work.Timers.Where(timer => timer.IsPending).OrderBy(timer => timer.DueAt).Select(timer => new TimerDto(timer.Id, timer.Kind.ToString(), timer.Ref, timer.DueAt))],
            @case.RootCaseId,
            @case.ParentCaseId,
            @case.BranchCode,
            [.. work.Children.Select(child => new ChildCaseDto(child.Case.Id, child.Case.DefinitionKey, child.Case.BranchCode, child.Case.Step, child.Case.Status.ToString()))],
            [.. work.Incidents.Where(incident => incident.IsOpen).Select(IncidentDto.Of)]) { Version = @case.Version, StepVisit = @case.StepVisit, Decisions = Decisions(context, work, actor) };
    }

    internal static IReadOnlyList<ActionDecisionDto> Decisions(EngineContext context, CaseWork work, Actor? actor, WorkTask? task = null) =>
        actor is null ? [] : [.. CaseEngine.Decisions(context, work, actor, task).Select(choice =>
            new ActionDecisionDto(choice.Action.Code, choice.Refusal is null, choice.Refusal))];

    /// <summary>Whether the caller may read the case: by the permission for every case, or by the rule of the case.</summary>
    private async Task<bool> MayReadAsync(EngineContext context, CaseWork work, Actor? actor, CancellationToken cancellationToken) =>
        permissions.Current.Contains(ReadAllPermission) || (actor is not null && (CaseEngine.MayRead(context, work, actor)
            || await store.CompletedWorkInTreeAsync(work.Case.RootCaseId, actor.Id, cancellationToken)));

    /// <summary>True when the person holds the task, or may take it because it is Ready and they are a candidate.</summary>
    internal static bool MayWork(WorkTask task, Actor? actor) =>
        actor is not null && task.IsOpen && (task.Assignee == actor.Id || (task.Assignee is null && IsCandidate(task, actor)));

    internal static bool IsCandidate(WorkTask task, Actor actor)
    {
        var id = actor.Id.ToString("D");
        return task.Candidates.Any(candidate => candidate.Kind switch
        {
            CandidateKind.User => candidate.Value == id,
            CandidateKind.Group => candidate.GroupKeys().Any(actor.Groups.Contains),
            CandidateKind.Permission => actor.Permissions.Contains(candidate.Value),
            _ => false,
        });
    }

    private static Result<CaseDto> Answer(Result<(CaseWork Work, EngineContext Context)> result, Actor? actor) =>
        result.IsSuccess ? Describe(result.Value.Context, result.Value.Work, actor) : Result.Failure<CaseDto>([.. result.Errors]);
}
