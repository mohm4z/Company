using BB.Domain;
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

    public IReadOnlyList<RoundDto> Rounds() =>
        [.. rounds.Rounds.Select(round => new RoundDto(round.Name, round.EverySeconds, round.Summary))];

    /// <summary>Runs one round now, on this pod, whoever else runs it at the same moment.</summary>
    public async Task<Result<RoundRunDto>> RunRoundAsync(string name, CancellationToken cancellationToken)
    {
        if (await rounds.RunAsync(name, cancellationToken) is { } outcome)
        {
            return new RoundRunDto(name, outcome.Handled, outcome.Result.ToString(), outcome.Left);
        }

        return WorkflowErrors.Round.NotFound;
    }

    /// <summary>What waits now: the same view the measures of the service are fed from, read at this moment.</summary>
    public async Task<BacklogDto> BacklogAsync(CancellationToken cancellationToken) =>
        BacklogDto.Of(await store.BacklogAsync(runner.Now, cancellationToken));

    /// <summary>The incidents, the newest first: the open ones, or every one.</summary>
    public async Task<IReadOnlyList<IncidentDto>> IncidentsAsync(Guid? caseId, bool all, int? take, CancellationToken cancellationToken) =>
        [.. (await store.ListIncidentsAsync(caseId, !all, Math.Clamp(take ?? 50, 1, MaxIncidents), cancellationToken)).Select(IncidentDto.Of)];

    /// <summary>An operator says the cause of an incident is gone: the engine tries again what the incident stopped.</summary>
    public async Task<Result> ResolveIncidentAsync(Guid incidentId, Guid? by, CancellationToken cancellationToken)
    {
        if (await store.CaseIdOfIncidentAsync(incidentId, cancellationToken) is not { } caseId)
        {
            return Result.Failure(WorkflowErrors.Incident.NotFound);
        }

        var actor = by is { } subject ? await runner.ActorAsync(subject, cancellationToken) : null;
        var run = await runner.RunAsync(caseId, null, actor, (context, work) => CaseEngine.ResolveIncident(context, work, incidentId, actor), cancellationToken);
        return run.IsSuccess ? Result.Success() : Result.Failure([.. run.Errors]);
    }
}
