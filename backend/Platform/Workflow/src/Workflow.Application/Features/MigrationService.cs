using System.Text.Json;
using BB.Domain;
using BB.Application.Paging;
using Workflow.Application.Models;
using Workflow.Application.Cases;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Administration;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;

namespace Workflow.Application.Features;

/// <summary>Which running cases to move: the ones of a definition that are on one version, to another version of it.</summary>
public sealed record MigrationInput(string DefinitionKey, string? Scope, int FromVersion, int ToVersion, IReadOnlyDictionary<string, string>? StepMap);

public sealed record MigrationRefusalDto(Guid RootCaseId, string Reason, DateTime AtUtc);

/// <summary>A plan, what its check found and how far its move has come. Counts are trees: a case with its branches and called cases.</summary>
public sealed record MigrationDto(
    Guid Id,
    string DefinitionKey,
    string Scope,
    int FromVersion,
    int ToVersion,
    IReadOnlyDictionary<string, string> StepMap,
    string Status,
    int Checked,
    int Movable,
    int Moved,
    int Refused,
    DateTime CreatedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? FinishedAtUtc,
    IReadOnlyList<MigrationRefusalDto> Refusals);

public enum MoveOutcome
{
    Moved,
    Refused,
    Skipped,
}

/// <summary>
/// Moves running cases to another version of their definition. A plan is checked first against the cases as they
/// stand; executing it hands the cases to the migration round, which moves them a batch at a time, each tree in its
/// own unit of work. A tree that cannot move as it stands is refused with the reason and stays on its version.
/// </summary>
public sealed class MigrationService(IWorkflowStore store, CaseRunner runner, DefinitionCache definitions, TimeProvider time)
{
    /// <summary>How many trees the check of a new plan looks at.</summary>
    public const int CheckLimit = 500;

    private const int RefusalsShown = 100;

    public async Task<Result<MigrationDto>> PlanAsync(MigrationInput input, Guid? by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.DefinitionKey) || input.FromVersion < 1 || input.ToVersion < 1 || input.FromVersion == input.ToVersion)
        {
            return WorkflowErrors.Migration.Invalid with { Message = "A plan names a definition key and two different versions of it." };
        }

        var scope = input.Scope ?? Definition.DefaultScope;
        var from = await store.FindDefinitionVersionAsync(input.DefinitionKey, scope, input.FromVersion, cancellationToken);
        var to = await store.FindDefinitionVersionAsync(input.DefinitionKey, scope, input.ToVersion, cancellationToken);
        if (from is null || to is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        if (to.Status != DefinitionStatus.Published)
        {
            return WorkflowErrors.Migration.Invalid with { Field = "toVersion", Message = $"Version {to.Version} is not published: cases move only to a published version." };
        }

        var map = new SortedDictionary<string, string>(
            (input.StepMap ?? new Dictionary<string, string>()).ToDictionary(entry => entry.Key, entry => entry.Value), StringComparer.Ordinal);
        var target = definitions.Compile(to);
        var problems = VersionMove.Check(definitions.Compile(from), target, map);
        if (problems.Count > 0)
        {
            return WorkflowErrors.Migration.Invalid with { Field = "stepMap", Message = string.Join(" ", problems) };
        }

        var plan = new MigrationPlan(Guid.NewGuid(), from.Key, scope, from.Id, from.Version, to.Id, to.Version, JsonSerializer.Serialize(map), Now) { CreatedBy = by };
        var move = new VersionMove(plan.Id, from.Id, new PinnedDefinition(to.Id, to.Version, target), map);

        // The check: every tree as it stands now. Nothing is changed, and what was read is let go tree by tree.
        var refusals = new List<MigrationRefusalDto>();
        foreach (var root in await store.TreesToMoveAsync(from.Id, null, CheckLimit, cancellationToken))
        {
            plan.Checked++;
            var found = await runner.LoadAsync(root, null, null, cancellationToken);
            var reasons = found is { } loaded ? CaseEngine.VersionMoveProblems(loaded.Context, loaded.Work, move) : ["The case was not found."];
            store.Discard();
            if (reasons.Count == 0)
            {
                plan.Movable++;
            }
            else if (refusals.Count < RefusalsShown)
            {
                refusals.Add(new MigrationRefusalDto(root, string.Join(" ", reasons), Now));
            }
        }

        store.Add(plan);
        await store.SaveAsync(cancellationToken);
        return Dto(plan, refusals);
    }

    /// <summary>Hands the cases of a plan to the migration round.</summary>
    public async Task<Result<MigrationDto>> ExecuteAsync(Guid planId, Guid? by, CancellationToken cancellationToken)
    {
        var plan = await store.FindMigrationAsync(planId, cancellationToken);
        switch (plan?.Status)
        {
            case null:
                return WorkflowErrors.Migration.NotFound;
            case MigrationStatus.Running:
                return WorkflowErrors.Migration.AlreadyRunning;
            case MigrationStatus.Completed or MigrationStatus.Cancelled:
                return WorkflowErrors.Migration.Closed;
        }

        plan.Status = MigrationStatus.Running;
        plan.StartedAt = Now;
        plan.StartedBy = by;
        plan.RowVersion++;
        await store.SaveAsync(cancellationToken);
        return Dto(plan, []);
    }

    /// <summary>Stops a plan. The cases it moved stay on the version they were moved to.</summary>
    public async Task<Result<MigrationDto>> CancelAsync(Guid planId, CancellationToken cancellationToken)
    {
        var plan = await store.FindMigrationAsync(planId, cancellationToken);
        if (plan is null)
        {
            return WorkflowErrors.Migration.NotFound;
        }

        if (plan.Status is MigrationStatus.Completed or MigrationStatus.Cancelled)
        {
            return WorkflowErrors.Migration.Closed;
        }

        plan.Status = MigrationStatus.Cancelled;
        plan.FinishedAt = Now;
        plan.RowVersion++;
        await store.SaveAsync(cancellationToken);
        return await GetAsync(planId, cancellationToken);
    }

    public async Task<Result<MigrationDto>> GetAsync(Guid planId, CancellationToken cancellationToken)
    {
        var plan = await store.FindMigrationAsync(planId, cancellationToken);
        if (plan is null)
        {
            return WorkflowErrors.Migration.NotFound;
        }

        var refusals = await store.ListMigrationRefusalsAsync(planId, RefusalsShown, cancellationToken);
        return Dto(plan, [.. refusals.Select(refusal => new MigrationRefusalDto(refusal.RootCaseId, refusal.Reason, refusal.At))]);
    }

    public async Task<IReadOnlyList<MigrationDto>> ListAsync(int take, CancellationToken cancellationToken) =>
        [.. (await store.ListMigrationsAsync(Math.Clamp(take, 1, 200), cancellationToken)).Select(plan => Dto(plan, []))];

    public async Task<Result<CursorPage<MigrationDto>>> PageAsync(string? cursor, int size, CancellationToken cancellationToken)
    {
        const string view = "migrations";
        if (!WorkCursor.TryRead(cursor, view, size, out var after)) return WorkCursor.Invalid;
        var rows = await store.ListMigrationsAsync(size + 1, cancellationToken, after);
        return WorkCursor.Page(rows.Select(p => Dto(p, [])).ToList(), size, view, p => new WorkCursor(p.CreatedAtUtc, p.Id));
    }

    /// <summary>The round moves one tree of a running plan, or writes down why it cannot move.</summary>
    public async Task<MoveOutcome> MoveTreeAsync(Guid planId, Guid rootCaseId, CancellationToken cancellationToken)
    {
        var plan = await store.FindMigrationAsync(planId, cancellationToken);
        if (plan is not { Status: MigrationStatus.Running })
        {
            return MoveOutcome.Skipped;
        }

        string reason;
        if (await store.FindDefinitionAsync(plan.ToDefinitionId, cancellationToken) is { } to)
        {
            var move = new VersionMove(plan.Id, plan.FromDefinitionId, new PinnedDefinition(to.Id, to.Version, definitions.Compile(to)), MapOf(plan));
            var moved = await runner.RunAsync(rootCaseId, null, null, (context, work) => CaseEngine.ChangeVersion(context, work, move, null), cancellationToken);
            if (moved.IsSuccess)
            {
                return MoveOutcome.Moved;
            }

            reason = moved.Errors[0].Message;
        }
        else
        {
            reason = "The version the plan moves to does not exist.";
        }

        store.Add(new MigrationRefusal(planId, rootCaseId, reason.Length > MigrationRefusal.ReasonLength ? reason[..MigrationRefusal.ReasonLength] : reason, Now));
        await store.SaveAsync(cancellationToken);
        return MoveOutcome.Refused;
    }

    /// <summary>The round writes down what a pass did; a pass that found nothing left closes the plan.</summary>
    public async Task RecordPassAsync(Guid planId, int moved, int refused, bool nothingLeft, CancellationToken cancellationToken)
    {
        var plan = await store.FindMigrationAsync(planId, cancellationToken);
        if (plan is not { Status: MigrationStatus.Running })
        {
            return;
        }

        plan.Moved += moved;
        plan.Refused += refused;
        if (nothingLeft)
        {
            plan.Status = MigrationStatus.Completed;
            plan.FinishedAt = Now;
        }

        plan.RowVersion++;
        await store.SaveAsync(cancellationToken);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private static Dictionary<string, string> MapOf(MigrationPlan plan) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(plan.StepMap) ?? [];

    private static MigrationDto Dto(MigrationPlan plan, IReadOnlyList<MigrationRefusalDto> refusals) => new(
        plan.Id, plan.DefinitionKey, plan.Scope, plan.FromVersion, plan.ToVersion, MapOf(plan), plan.Status.ToString(),
        plan.Checked, plan.Movable, plan.Moved, plan.Refused, plan.CreatedAt, plan.StartedAt, plan.FinishedAt, refusals);
}
