using BB.Application.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Workflow.Application.Configuration;
using Workflow.Application.Features;
using Workflow.Application.Ports;

namespace Workflow.Infrastructure.Workers;

/// <summary>
/// The rounds every pod runs, with no leader. A due timer is claimed with a lease, so of several pods one fires it;
/// the row version of its case decides between a timer and a person who act at the same moment.
/// </summary>
internal sealed class WorkerRounds(IServiceScopeFactory scopes, TimeProvider time, WorkflowOptions options, ILogger<WorkerRounds> logger) : IBackgroundRounds
{
    public const string Timers = "timers";
    public const string Messages = "messages";
    public const string Retention = WorkflowJobs.Retention;
    public const string Distribution = "distribution";
    public const string Migrations = WorkflowJobs.Migrations;

    /// <summary>How many closed trees one pass deletes; the next pass takes the next ones.</summary>
    private const int RetentionTrees = 200;

    private readonly string _owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    public IReadOnlyList<BackgroundRound> Rounds { get; } =
    [
        new(Timers, options.Workers.TimerPollSeconds, "Fires the timers that are due: timer transitions, task deadlines, escalation entries, job timeouts and job retries."),
        new(Messages, options.Messages.PendingPassSeconds, "Drops the kept messages that expired, and gives the ones kept for a business key to the case that opened for it."),
        new(Distribution, options.Distribution.PassSeconds, "Gives the waiting tasks of push queues to the people who are free, the most urgent first."),
        new(Migrations, options.Workers.MigrationPassSeconds, "Moves the cases of the running migration plans to their new version, a batch a pass. One pod at a time."),
        new(Retention, 3600, "Deletes what the Retention settings no longer keep: closed cases with all their rows, technical rows, resolved incidents. One pod at a time."),
    ];

    public async Task<int?> RunAsync(string name, CancellationToken cancellationToken) => name switch
    {
        Timers => await FireDueTimersAsync(cancellationToken),
        Messages => await OfferKeptMessagesAsync(cancellationToken),
        Retention => await SweepAsync(cancellationToken),
        Distribution => await DistributeAsync(cancellationToken),
        Migrations => await MigrateAsync(cancellationToken),
        _ => null,
    };

    /// <summary>Fires the timers that are due, each in its own unit of work. Answers how many it fired.</summary>
    public async Task<int> FireDueTimersAsync(CancellationToken cancellationToken)
    {
        var workers = options.Workers;
        var now = time.GetUtcNow().UtcDateTime;
        // One claim for this round only: a round that ran past its lease, of this pod or another, never passes for
        // the round that took the timer after it. Fire, release, postpone and give up are all asked with the claim.
        var claim = $"{_owner}:{Guid.NewGuid():N}";
        var claimed = await InScopeAsync(store => store.ClaimDueTimersAsync(claim, now, now.AddSeconds(workers.LeaseSeconds), workers.TimerBatch, cancellationToken));
        var fired = 0;
        foreach (var (timerId, caseId) in claimed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? failure = null;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<TimerService>().FireAsync(caseId, timerId, claim, cancellationToken);
                if (result.IsSuccess)
                {
                    fired++;
                }
                else
                {
                    failure = string.Join(", ", result.Errors.Select(error => error.Code));
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                // Someone changed the case at the same moment: the timer is free again and the next round tries it.
                await InScopeAsync(async store =>
                {
                    await store.ReleaseTimerAsync(timerId, claim, cancellationToken);
                    return true;
                });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Timer {TimerId} of case {CaseId} failed", timerId, caseId);
                failure = exception.Message;
            }

            if (failure is { } error)
            {
                var outcome = await InScopeAsync(store => store.PostponeTimerAsync(
                    timerId,
                    claim,
                    time.GetUtcNow().UtcDateTime,
                    TimeSpan.FromSeconds(workers.TimerBackoffSeconds),
                    TimeSpan.FromSeconds(workers.TimerMaxBackoffSeconds),
                    workers.MaxTimerAttempts,
                    error,
                    cancellationToken));
                if (outcome == TimerPostponement.LastAttempt)
                {
                    await GiveUpAsync(caseId, timerId, claim, error, cancellationToken);
                }
            }
        }

        return fired;
    }

    // Where the pending pass stands among the trees that hold kept messages: a page each pass, then from the start.
    private int _keptPage;

    // Where the last distribution pass stopped in each queue (definition key, queue code).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string DefinitionKey, string QueueCode), int> _waitingBehind = new();

    /// <summary>
    /// Drops the kept messages that expired, gives the messages kept for a business key to the case that has opened
    /// for it since, and offers the messages a tree keeps to its cases again — a page of trees each pass, every tree
    /// in its turn. Answers how many keys found their case and how many trees took a message.
    /// </summary>
    public async Task<int> OfferKeptMessagesAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var keys = await InScopeAsync(async store =>
        {
            await store.DeleteExpiredMessagesAsync(now, cancellationToken);
            return await store.KeysWithKeptMessagesAsync(options.Workers.TimerBatch, cancellationToken);
        });
        var adopted = 0;
        foreach (var (definitionKey, scope, businessKey) in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var unit = scopes.CreateAsyncScope();
                if (await unit.ServiceProvider.GetRequiredService<TimerService>().AdoptKeptAsync(definitionKey, scope, businessKey, cancellationToken))
                {
                    adopted++;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("The case of {DefinitionKey} {BusinessKey} changed meanwhile; its kept messages wait for the next pass", definitionKey, businessKey);
            }
        }

        var page = options.Workers.TimerBatch;
        var skip = _keptPage;
        var trees = await InScopeAsync(store => store.TreesWithKeptMessagesAsync(now, skip, page, cancellationToken));
        _keptPage = trees.Count < page ? 0 : skip + page;
        foreach (var tree in trees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var unit = scopes.CreateAsyncScope();
                if (await unit.ServiceProvider.GetRequiredService<TimerService>().OfferKeptAsync(tree, cancellationToken))
                {
                    adopted++;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Case {CaseId} changed meanwhile; its kept messages wait for the next pass", tree);
            }
        }

        return adopted;
    }

    /// <summary>
    /// Gives the tasks of push queues that have nobody to the people who are free now. Each task in its own unit of
    /// work: of two pods that try the same task, the row version of its case lets one through. Answers how many
    /// tasks found their person.
    /// </summary>
    public async Task<int> DistributeAsync(CancellationToken cancellationToken)
    {
        var batch = options.Distribution.BatchPerQueue;
        var queues = await InScopeAsync(store => store.QueuesAwaitingAllocationAsync(cancellationToken));
        foreach (var emptied in _waitingBehind.Keys.Except(queues).ToList())
        {
            _waitingBehind.TryRemove(emptied, out _);
        }

        var given = 0;
        foreach (var queue in queues)
        {
            // Every queue has its own share of the pass: one whose tasks find nobody takes no turn from another.
            var behind = _waitingBehind.GetValueOrDefault(queue);
            var waiting = await InScopeAsync(store => store.TasksAwaitingAllocationAsync(queue.DefinitionKey, queue.QueueCode, behind, batch, cancellationToken));
            if (waiting.Count == 0 && behind > 0)
            {
                // The end of the queue: the pass begins at its head again.
                behind = 0;
                waiting = await InScopeAsync(store => store.TasksAwaitingAllocationAsync(queue.DefinitionKey, queue.QueueCode, 0, batch, cancellationToken));
            }

            var left = 0;
            foreach (var (taskId, caseId) in waiting)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await using var unit = scopes.CreateAsyncScope();
                    if (await unit.ServiceProvider.GetRequiredService<TaskService>().AllocateAsync(taskId, cancellationToken))
                    {
                        given++;
                    }
                    else
                    {
                        left++;
                    }
                }
                catch (DbUpdateConcurrencyException)
                {
                    left++;
                    logger.LogDebug("Case {CaseId} changed meanwhile; task {TaskId} waits for the next distribution round", caseId, taskId);
                }
            }

            // What found nobody stays at the head of its queue: the next pass looks behind it, so a task further back
            // that someone can take is reached, and after the end the pass begins at the head again.
            _waitingBehind[queue] = waiting.Count < batch ? 0 : behind + left;
        }

        return given;
    }

    /// <summary>
    /// Moves a batch of case trees for every running migration plan, each tree in its own unit of work. One pod
    /// does it at a time; a tree that changed meanwhile waits for the next pass. Answers how many trees moved.
    /// </summary>
    public async Task<int> MigrateAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IJobLock>().RunAsync(
            WorkflowJobs.Migrations,
            TimeSpan.Zero,
            async token =>
            {
                foreach (var planId in await InScopeAsync(store => store.RunningMigrationsAsync(token)))
                {
                    total += await MovePlanAsync(planId, token);
                }
            },
            cancellationToken);
        return total;
    }

    private async Task<int> MovePlanAsync(Guid planId, CancellationToken cancellationToken)
    {
        var from = await InScopeAsync(async store => (await store.FindMigrationAsync(planId, cancellationToken))?.FromDefinitionId);
        if (from is not { } source)
        {
            return 0;
        }

        var trees = await InScopeAsync(store => store.TreesToMoveAsync(source, planId, options.Workers.MigrationBatch, cancellationToken));
        var (moved, refused) = (0, 0);
        foreach (var root in trees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var unit = scopes.CreateAsyncScope();
                var outcome = await unit.ServiceProvider.GetRequiredService<MigrationService>().MoveTreeAsync(planId, root, cancellationToken);
                moved += outcome == MoveOutcome.Moved ? 1 : 0;
                refused += outcome == MoveOutcome.Refused ? 1 : 0;
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Case tree {RootCaseId} changed meanwhile; plan {PlanId} takes it at the next pass", root, planId);
            }
        }

        await using var last = scopes.CreateAsyncScope();
        await last.ServiceProvider.GetRequiredService<MigrationService>().RecordPassAsync(planId, moved, refused, trees.Count == 0, cancellationToken);
        if (moved + refused > 0)
        {
            logger.LogInformation("Migration plan {PlanId}: {Moved} case trees moved, {Refused} refused", planId, moved, refused);
        }

        return moved;
    }

    /// <summary>
    /// Deletes what is no longer kept. One pod does it at a time, and not again within half an hour; a pass takes a
    /// bounded part, so a large backlog goes over several passes. Answers how many rows of cases, technical rows and
    /// incidents went.
    /// </summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var keep = options.Retention;
        var now = time.GetUtcNow().UtcDateTime;
        var swept = 0;
        await using var scope = scopes.CreateAsyncScope();
        var outcome = await scope.ServiceProvider.GetRequiredService<IJobLock>().RunAsync(
            WorkflowJobs.Retention,
            TimeSpan.FromMinutes(30),
            async token =>
            {
                var result = await scope.ServiceProvider.GetRequiredService<IWorkflowStore>().DeleteExpiredAsync(
                    now.AddDays(-keep.HistoryDays), now.AddDays(-keep.MessagingDays), now.AddDays(-keep.IncidentDays), RetentionTrees, token);
                swept = result.Total;
                if (swept > 0)
                {
                    logger.LogInformation(
                        "Retention deleted {Cases} cases, {Technical} technical rows and {Incidents} incidents", result.Cases, result.TechnicalRows, result.Incidents);
                }
            },
            cancellationToken);
        logger.LogDebug("Retention round: {Outcome}", outcome);
        return swept;
    }

    /// <summary>
    /// A timer that failed too many times stops being tried; an incident on its case says so. The two are one save:
    /// when it does not go through, the timer is still pending, and the round that claims it next gives it up again.
    /// </summary>
    private async Task GiveUpAsync(Guid caseId, Guid timerId, string claim, string error, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<TimerService>().GiveUpAsync(caseId, timerId, claim, error, cancellationToken);
            if (result.IsFailure)
            {
                logger.LogError("Timer {TimerId} of case {CaseId} could not be given up ({Codes}); a later round tries again", timerId, caseId, string.Join(", ", result.Errors.Select(problem => problem.Code)));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Timer {TimerId} of case {CaseId} could not be given up; a later round tries again", timerId, caseId);
        }
    }

    private async Task<T> InScopeAsync<T>(Func<IWorkflowStore, Task<T>> body)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await body(scope.ServiceProvider.GetRequiredService<IWorkflowStore>());
    }
}

/// <summary>
/// Starts the rounds on this pod, each as often as it asks. It is one way to start them and holds no logic of its
/// own: with <c>Workflow:Workers:Enabled</c> false the pod starts none, and a scheduler outside the service starts
/// them through the API instead.
/// </summary>
internal sealed class WorkflowWorker(IBackgroundRounds rounds, WorkflowOptions options, TimeProvider time, ILogger<WorkflowWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Workers.Enabled)
        {
            return;
        }

        using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, rounds.Rounds.Min(round => round.EverySeconds))), time);
        var due = rounds.Rounds.ToDictionary(round => round.Name, _ => time.GetUtcNow());
        try
        {
            while (await ticks.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var round in rounds.Rounds)
                {
                    if (time.GetUtcNow() < due[round.Name])
                    {
                        continue;
                    }

                    due[round.Name] = time.GetUtcNow().AddSeconds(round.EverySeconds);
                    try
                    {
                        await rounds.RunAsync(round.Name, stoppingToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogError(exception, "Round {Round} of the workflow worker failed; the next one runs as planned", round.Name);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The pod is stopping: a lease that is left runs out by itself.
        }
    }
}
