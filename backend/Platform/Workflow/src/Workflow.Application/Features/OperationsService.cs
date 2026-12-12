using BB.Domain;
using BB.Application.Paging;
using Workflow.Application.Cases;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Engine;

namespace Workflow.Application.Features;

/// <summary>
/// What an operator, or a scheduler outside the service, does: see the background rounds and start one, see the
/// incidents and say that the cause of one is gone.
/// </summary>
public sealed class OperationsService(IBackgroundRounds rounds, IWorkflowStore store, CaseRunner runner)
{
    public const int MaxIncidents = 200;

    public Task<OperationsStatusDto> StatusAsync(CancellationToken cancellationToken) => store.OperationsStatusAsync(runner.Now, cancellationToken);

    public IReadOnlyList<RoundDto> Rounds() =>
        [.. rounds.Rounds.Select(round => new RoundDto(round.Name, round.EverySeconds, round.Summary))];

    /// <summary>Runs one round now, on this pod, whoever else runs it at the same moment.</summary>
    public async Task<Result<RoundRunDto>> RunRoundAsync(string name, CancellationToken cancellationToken)
    {
        if (await rounds.RunDetailedAsync(name, cancellationToken) is { } run)
        {
            return new RoundRunDto(name, run.Handled, run.Outcome);
        }

        return WorkflowErrors.Round.NotFound;
    }

    /// <summary>The incidents, the newest first: the open ones, or every one.</summary>
    public async Task<IReadOnlyList<IncidentDto>> IncidentsAsync(Guid? caseId, bool all, int? take, CancellationToken cancellationToken) =>
        [.. (await store.ListIncidentsAsync(caseId, !all, Math.Clamp(take ?? 50, 1, MaxIncidents), cancellationToken)).Select(IncidentDto.Of)];

    public async Task<Result<CursorPage<IncidentDto>>> IncidentsPageAsync(Guid? caseId, bool all, string? cursor, int size, CancellationToken cancellationToken)
    {
        var view = all ? "incidents.all" : "incidents.open";
        if (!WorkCursor.TryRead(cursor, view, size, out var after)) return WorkCursor.Invalid;
        var rows = await store.ListIncidentsAsync(caseId, !all, size + 1, cancellationToken, after);
        return WorkCursor.Page(rows.Select(IncidentDto.Of).ToList(), size, view, i => new WorkCursor(i.LastSeenAtUtc, i.Id));
    }

    /// <summary>An operator says the cause of an incident is gone: the engine tries again what the incident stopped.</summary>
    public async Task<Result> ResolveIncidentAsync(Guid incidentId, Guid? by, CancellationToken cancellationToken)
    {
        if (await store.CaseIdOfIncidentAsync(incidentId, cancellationToken) is not { } caseId)
        {
            return Result.Failure(WorkflowErrors.Incident.NotFound);
        }

        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        var run = await runner.RunAsync(caseId, null, actor, (context, work) => CaseEngine.ResolveIncident(context, work, incidentId, actor), cancellationToken);
        if (run.IsFailure && run.Errors.Any(e => e.Code == WorkflowErrors.Incident.NotFound.Code)
            && await store.WasMoveRepairedAsync(incidentId, cancellationToken)) return Result.Success();
        return run.IsSuccess ? Result.Success() : Result.Failure([.. run.Errors]);
    }
}
